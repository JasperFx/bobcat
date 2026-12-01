using System.Reflection;
using Bobcat.EventModel.Emlang;
using JasperFx.Events.EventModeling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// The import defects the CritterCrush sample met building K9CRUSH chapter by chapter (bobcat#888–#891, and the
/// <c>Shape</c> identity from wolverine#6075). Each board is the repro from its issue, in the sample's names.
/// </summary>
public sealed class CritterCrushImportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bobcat-crittercrush-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // the temp folder is the OS's to clear
        }
    }

    private string app => Path.Combine(_root, "CritterCrush");

    private EventModelImportResult import(string yaml, IReadOnlyList<string>? chapters = null, bool strongTypedIds = false,
        params AggregateOverride[] overrides)
        => EventModelImport.Run(EmlangReader.Read(yaml), app,
            new EventModelImportOptions("CritterCrush", "CritterCrush", overrides, chapters, StrongTypedIds: strongTypedIds));

    private string read(string relative) => File.ReadAllText(Path.Combine(app, relative));

    /// <summary>Compile every file the app directory holds, failing with the errors, then run the definitions.</summary>
    private IReadOnlyList<EventModelSliceDescriptor> buildApp()
    {
        var trees = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Select(x => CSharpSyntaxTree.ParseText(File.ReadAllText(x), path: x));
        var compilation = CSharpCompilation.Create("CritterCrush" + Guid.NewGuid().ToString("N"), trees, CSharpModelWriterTests.references(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        emitted.Success.ShouldBeTrue("the imported code must compile: "
                                     + string.Join(Environment.NewLine, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        return Assembly.Load(stream.ToArray()).GetTypes()
            .Where(t => typeof(EventModelDefinition).IsAssignableFrom(t))
            .SelectMany(t =>
            {
                var builder = new EventModelBuilder();
                ((EventModelDefinition)Activator.CreateInstance(t)!).Configure(builder);
                return builder.Build("CritterCrush").Slices;
            })
            .ToList();
    }

    // ---------------------------------------------------------------- bobcat#888

    private const string Fostering =
        """
        slices:
          BookingAppointments:
            steps:
              - c: Staff/Book Handover
              - e: Staff/Handover Booked
            tests:
              HandoverBooked:
                when: [{ c: Staff/Book Handover }]
                then: [{ e: Staff/Handover Booked }]
          FosteringADog:
            steps:
              - c: Staff/Place Dog In Foster
              - e: Staff/Dog Placed In Foster
            tests:
              DogPlaced:
                when: [{ c: Staff/Place Dog In Foster }]
                then: [{ e: Staff/Dog Placed In Foster }]
        """;

    [Fact]
    public void a_type_another_chapter_declares_is_reached_with_a_using_and_called_out()
    {
        // BookingAppointments was imported first, and a placeholder of the event FosteringADog emits was written by hand there
        import(Fostering, ["BookingAppointments"]);
        File.WriteAllText(Path.Combine(app, "Features", "BookingAppointments", "Placeholders.cs"),
            "namespace CritterCrush.BookingAppointments;\n\npublic record DogPlacedInFoster;\n");

        var result = import(Fostering, ["FosteringADog"]);

        var left = result.Callouts.Single(x => x.Code == ImportCalloutCodes.TypeDeclaredElsewhere);
        left.Type.ShouldBe("DogPlacedInFoster");
        left.File!.ShouldEndWith(Path.Combine("BookingAppointments", "Placeholders.cs"));
        result.Report.ShouldContain(x => x.StartsWith("Left DogPlacedInFoster out of"));

        read("Features/FosteringADog/FosteringADogModel.cs").ShouldContain("using CritterCrush.BookingAppointments;");
        read("Features/FosteringADog/PlaceDogInFoster.cs").ShouldNotContain("record DogPlacedInFoster");

        buildApp().ShouldContain(x => x.Name == "PlaceDogInFoster");
    }

    [Fact]
    public void the_json_names_a_left_out_type_by_code()
    {
        import(Fostering, ["BookingAppointments"]);
        File.WriteAllText(Path.Combine(app, "Features", "BookingAppointments", "Placeholders.cs"),
            "namespace CritterCrush.BookingAppointments;\n\npublic record DogPlacedInFoster;\n");

        var result = import(Fostering, ["FosteringADog"]);

        ImportJson.Write("CritterCrush", result.Callouts, result.Report).ShouldContain("\"code\": \"type-declared-elsewhere\"");
    }

    [Fact]
    public void a_type_declared_in_the_same_namespace_needs_no_using()
    {
        import(Fostering, ["BookingAppointments"]);
        File.WriteAllText(Path.Combine(app, "Features", "Shared.cs"), "namespace CritterCrush;\n\npublic record DogPlacedInFoster;\n");

        import(Fostering, ["FosteringADog"]);

        // The root namespace is in every definition's usings already; nothing is added twice
        read("Features/FosteringADog/FosteringADogModel.cs").Split('\n').Count(x => x.Trim() == "using CritterCrush;").ShouldBe(1);
        buildApp();
    }

    [Fact]
    public void a_using_is_added_once_and_only_where_the_type_is_named()
    {
        const string content = "using System;\n\nnamespace Ns.B;\n\npublic record Holder(E Value, F Other);\n";
        var elsewhere = new Dictionary<string, string> { ["E"] = "Ns.A", ["F"] = "Ns.A", ["G"] = "Ns.C" };

        var added = ImportMerge.WithUsingsFor(content, elsewhere);

        added.ShouldBe("using System;\nusing Ns.A;\n\nnamespace Ns.B;\n\npublic record Holder(E Value, F Other);\n");
        ImportMerge.WithUsingsFor(added, elsewhere).ShouldBe(added);
    }

    // ---------------------------------------------------------------- bobcat#889

    private const string EditThing =
        """
        slices:
          Listings:
            steps:
              - c: Staff/Edit Thing
              - e: Staff/Thing Edited
            tests:
              ThingEdited:
                when: [ { c: Staff/Edit Thing } ]
                then: [ { e: Staff/Thing Edited } ]
        """;

    [Fact]
    public void aggregate_overrides_the_stream_start_a_given_less_example_infers()
    {
        var result = import(EditThing, strongTypedIds: true, overrides: AggregateOverride.Parse("EditThing=Thing"));

        var slice = result.Import.Model.Slices.Single(x => x.Name == "EditThing");
        slice.StartsStream.ShouldBeNull();
        slice.Aggregates.ShouldBe(["Thing"]);

        var definition = read("Features/Listings/ListingsModel.cs");
        definition.ShouldNotContain("StartsStream<Thing>");
        read("Features/Listings/EditThing.cs").ShouldContain("EditThing(ThingId Id");

        var callout = result.Callouts.Single(x => x.Slice == "EditThing");
        callout.Code.ShouldBe(ImportCalloutCodes.StreamStartOverridden);
        callout.Aggregates.ShouldBe(["Thing"]);
        callout.Examples.ShouldBe(["thing edited"]);
        callout.Override.ShouldBe("--starts-stream EditThing=Thing");

        var built = buildApp().Single(x => x.Name == "EditThing");
        built.AggregateTypes.Select(x => x.Name).ShouldBe(["Thing"]);
    }

    [Fact]
    public void starts_stream_still_answers_a_stream_start_and_needs_no_callout()
    {
        var result = import(EditThing, overrides: AggregateOverride.ParseStartsStream("EditThing=Thing"));

        result.Import.Model.Slices.Single(x => x.Name == "EditThing").StartsStream.ShouldBe("Thing");
        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.StreamStartOverridden);
    }

    // ---------------------------------------------------------------- bobcat#890

    private const string SignUp =
        """
        slices:
          TheCuriousNewDogOwner:
            steps:
              - t: Member/Sign Up
              - c: Member/Initiate Sign-Up
              - e: Member/Sign-Up Initiated
              - v: Member/Sign-Up Status
            tests:
              SignUpInitiated:
                when: [{ c: Member/Initiate Sign-Up }]
                then: [{ e: Member/Sign-Up Initiated }]
          TheWouldBeAdopter:
            steps:
              - t: Member/Sign Up
              - c: Member/Initiate Sign-Up
              - e: Member/Sign-Up Initiated
              - v: Member/Sign-Up Status
              - t: Member/Application Form
              - c: Member/Submit Application
              - e: Member/Application Submitted
            tests:
              AdopterSignsUp:
                when: [{ c: Member/Initiate Sign-Up }]
                then: [{ e: Member/Sign-Up Initiated }]
              ApplicationSubmitted:
                given: [{ e: Member/Sign-Up Initiated }]
                when: [{ c: Member/Submit Application }]
                then: [{ e: Member/Application Submitted }]
        """;

    [Fact]
    public void a_slice_a_chapter_repeats_from_one_left_out_stays_that_chapters_and_is_called_out()
    {
        var result = EmlangImport.ToCurated(EmlangReader.Read(SignUp), "CritterCrush", "CritterCrush", [], ["TheWouldBeAdopter"]);

        result.Model.Slices.Select(x => x.Name).ShouldBe(["SubmitApplication"]);

        var command = result.Callouts.Single(x => x.Code == ImportCalloutCodes.SliceFromUnimportedChapter && x.Slice == "InitiateSignUp");
        command.Chapters.ShouldBe(["TheCuriousNewDogOwner"]);
        command.Events.ShouldBe(["SignUpInitiated"]);
        command.Examples.ShouldBe(["adopter signs up"]);
        command.Message.ShouldContain("'TheWouldBeAdopter'");

        result.Callouts.ShouldContain(x => x.Code == ImportCalloutCodes.SliceFromUnimportedChapter && x.Slice == "SignUpStatus");
        result.Report.ShouldContain(x => x.Contains("test 'AdopterSignsUp' is an example of slice 'InitiateSignUp'"));
    }

    [Fact]
    public void a_whole_import_still_folds_the_repeat_into_the_first_chapters_slice()
    {
        var result = EmlangImport.ToCurated(EmlangReader.Read(SignUp), "CritterCrush", "CritterCrush");

        result.Model.Slices.Single(x => x.Name == "InitiateSignUp").Chapter.ShouldBe("TheCuriousNewDogOwner");
        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.SliceFromUnimportedChapter);
    }

    [Fact]
    public void importing_the_first_chapter_keeps_its_slice()
    {
        var result = EmlangImport.ToCurated(EmlangReader.Read(SignUp), "CritterCrush", "CritterCrush", [], ["TheCuriousNewDogOwner"]);

        result.Model.Slices.Select(x => x.Name).ShouldBe(["InitiateSignUp", "SignUpStatus"]);
        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.SliceFromUnimportedChapter);
    }

    [Fact]
    public void the_chapter_alone_writes_no_declaration_or_stub_for_the_repeated_slice()
    {
        import(SignUp, ["TheWouldBeAdopter"]);

        var definition = read("Features/TheWouldBeAdopter/TheWouldBeAdopterModel.cs");
        definition.ShouldNotContain("InitiateSignUp");
        File.Exists(Path.Combine(app, "Features", "TheWouldBeAdopter", "InitiateSignUp.cs")).ShouldBeFalse();
        buildApp().Select(x => x.Name).ShouldBe(["SubmitApplication"]);
    }

    // ---------------------------------------------------------------- bobcat#891

    private const string LimitReached =
        """
        slices:
          TheWouldBeAdopter:
            steps:
            - c: Member/Submit Application
            - e: Member/Application Submitted
            - t: Member/Application Limit Reached
            - e: Member/Application Limit Reached
            - c: Member/Resubmit Same Application
            - e: Member/Application Resubmitted
            tests:
              ApplicationLimitReached:
                when: [ { c: Member/Submit Application } ]
                then: [ { e: Member/Application Limit Reached } ]
        """;

    [Fact]
    public void an_event_after_a_screen_is_attached_to_the_command_whose_example_produces_it()
    {
        var result = import(LimitReached);

        var submit = result.Import.Model.Slices.Single(x => x.Name == "SubmitApplication");
        submit.Events.ShouldBe(["ApplicationSubmitted", "ApplicationLimitReached"]);
        result.Import.Model.Slices.Single(x => x.Name == "ResubmitSameApplication").Events.ShouldBe(["ApplicationResubmitted"]);

        var callout = result.Callouts.Single(x => x.Code == ImportCalloutCodes.EventAttachedFromExample);
        callout.Slice.ShouldBe("SubmitApplication");
        callout.Events.ShouldBe(["ApplicationLimitReached"]);
        callout.Examples.ShouldBe(["application limit reached"]);

        read("Features/TheWouldBeAdopter/TheWouldBeAdopterModel.cs").ShouldContain(".Emits<ApplicationLimitReached>()");
        read("Features/TheWouldBeAdopter/SubmitApplication.cs").ShouldContain("record ApplicationLimitReached");
        buildApp().Single(x => x.Name == "SubmitApplication").EmittedEvents.Select(x => x.Name).ShouldContain("ApplicationLimitReached");
    }

    [Fact]
    public void an_event_after_a_screen_that_no_example_produces_is_an_orphan_with_a_code()
    {
        var board = LimitReached[..LimitReached.IndexOf("    tests:", StringComparison.Ordinal)];
        board.ShouldNotContain("ApplicationLimitReached:");
        var result = import(board);

        var orphan = result.Callouts.Single(x => x.Code == ImportCalloutCodes.OrphanEvent);
        orphan.Slice.ShouldBe("");
        orphan.Events.ShouldBe(["ApplicationLimitReached"]);
        orphan.Chapters.ShouldBe(["TheWouldBeAdopter"]);
        orphan.Message.ShouldContain("follows screen 'Application Limit Reached' and no command");
    }

    [Fact]
    public void an_event_before_any_command_is_attached_by_its_example_and_otherwise_coded()
    {
        const string withdrawal =
            """
            slices:
              CheckingApplicationStatus:
                steps:
                - c: Member/Withdraw Application
                - e: Member/Application Withdrawn
                - t: Member/Can't Withdraw
                - e: "Member/Withdrawal Blocked: Already Approved"
                tests:
                  Blocked:
                    given: [ { e: Member/Application Approved } ]
                    when: [ { c: Member/Withdraw Application } ]
                    then: [ { e: "Member/Withdrawal Blocked: Already Approved" } ]
            """;

        var attached = EmlangImport.ToCurated(EmlangReader.Read(withdrawal), "CritterCrush", "CritterCrush");
        attached.Model.Slices.Single().Events.ShouldBe(["ApplicationWithdrawn", "WithdrawalBlockedAlreadyApproved"]);
        attached.Callouts.ShouldContain(x => x.Code == ImportCalloutCodes.EventAttachedFromExample);

        const string brainstorm =
            """
            slices:
              Brainstorm:
                - e: Item added
            """;

        var orphan = EmlangImport.ToCurated(EmlangReader.Read(brainstorm), "CritterCrush", "CritterCrush");
        orphan.Callouts.Single(x => x.Code == ImportCalloutCodes.OrphanEvent).Message.ShouldContain("precedes any command");
    }

    // ---------------------------------------------------------------- wolverine#6075

    [Fact]
    public void a_commands_board_aggregate_id_is_its_identity_in_the_shape()
    {
        const string placing =
            """
            slices:
              FosteringADog:
                steps:
                - c: Shelter/Apply To Foster
                - e: Shelter/Foster Application Submitted
                - c: Shelter/Approve Foster Caregiver
                - e: Shelter/Foster Caregiver Approved
                - c: Shelter/Place Dog In Foster
                  props: { dogListingId: uuid, fosterApplicationId: uuid }
                - e: Shelter/Dog Placed In Foster
                tests:
                  Applied:
                    when: [ { c: Shelter/Apply To Foster } ]
                    then: [ { e: Shelter/Foster Application Submitted } ]
                  Approved:
                    given: [ { e: Shelter/Foster Application Submitted } ]
                    when: [ { c: Shelter/Approve Foster Caregiver } ]
                    then: [ { e: Shelter/Foster Caregiver Approved } ]
                  Placed:
                    given: [ { e: Shelter/Foster Caregiver Approved } ]
                    when: [ { c: Shelter/Place Dog In Foster } ]
                    then: [ { e: Shelter/Dog Placed In Foster } ]
            """;

        import(placing, strongTypedIds: true,
            overrides:
            [
                AggregateOverride.ParseStartsStream("ApplyToFoster=FosterApplication"),
                AggregateOverride.Parse("ApproveFosterCaregiver=FosterApplication"),
                AggregateOverride.Parse("PlaceDogInFoster=FosterApplication"),
            ]);

        read("Features/FosteringADog/PlaceDogInFoster.cs").ShouldContain("FosterApplicationId FosterApplicationId");
        var definition = read("Features/FosteringADog/FosteringADogModel.cs");
        definition.ShouldContain("""
                                 model.Shape<PlaceDogInFoster>()
                                             .Field("DogListingId").OfType<Guid>()
                                             .Field("FosterApplicationId").OfType<FosterApplicationId>().Identity();
                                 """);

        var shape = buildApp().Single(x => x.Name == "PlaceDogInFoster");
        shape.ShouldNotBeNull();
    }

    // ---------------------------------------------------------------- bobcat#894

    private EventModelImportResult importAs(string yaml, string commandName)
        => EventModelImport.Run(EmlangReader.Read(yaml), app,
            new EventModelImportOptions("CritterCrush", "CritterCrush", StrongTypedIds: true) { CommandName = commandName });

    [Fact]
    public void the_headers_name_the_command_the_caller_names()
    {
        importAs(Fostering, "critterstack import-event-model");

        var written = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        written.Count.ShouldBeGreaterThan(3);
        written.ShouldAllBe(x => x.Contains("by `critterstack import-event-model"));
        written.ShouldNotContain(x => x.Contains("bobcat import-event-model"));

        read("Features/FosteringADog/FosteringADogModel.cs")
            .ShouldStartWith("// Imported from an eventmodelers.ai board by `critterstack import-event-model`.");
        read("Features/FosteringADog/PlaceDogInFoster.cs").ShouldStartWith("// Imported from an event model by `critterstack import-event-model`.");
        read("Identities.cs").ShouldStartWith("// Imported from an event model by `critterstack import-event-model --strong-typed-ids`.");
    }

    [Fact]
    public void the_headers_name_bobcat_when_the_caller_names_nothing()
    {
        new EventModelImportOptions("CritterCrush").CommandName.ShouldBe("bobcat import-event-model");
        import(Fostering);

        read("Features/FosteringADog/FosteringADogModel.cs")
            .ShouldStartWith("// Imported from an eventmodelers.ai board by `bobcat import-event-model`.");
    }

    [Fact]
    public void a_reimport_recognises_a_definition_another_command_wrote()
    {
        importAs(Fostering, "critterstack import-event-model");

        // The board drops the BookingAppointments chapter; its definition is still the import's own, so its slice is reported
        var fosteringOnly = Fostering[..Fostering.IndexOf("  BookingAppointments:", StringComparison.Ordinal)]
                            + Fostering[Fostering.IndexOf("  FosteringADog:", StringComparison.Ordinal)..];
        var result = importAs(fosteringOnly, "bobcat import-event-model");

        result.Callouts.Where(x => x.Code == ImportCalloutCodes.SliceRemovedOnBoard).Select(x => x.Slice).ShouldBe(["BookHandover"]);
    }
}
