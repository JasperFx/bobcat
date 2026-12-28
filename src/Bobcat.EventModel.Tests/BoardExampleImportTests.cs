using System.Reflection;
using Bobcat.EventModel.Emlang;
using JasperFx.Events.EventModeling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// An eventmodelers.ai export imported the way the command does it, for what its examples and its file layout say:
/// declared fields against sketched ones (bobcat#1021), empty example values (#1022), an empty then (#1023), a new
/// example on a re-import (#1024), and a board file for each chapter (#1025).
/// </summary>
public sealed class BoardExampleImportTests : IDisposable
{
    private readonly string _app = Directory.CreateTempSubdirectory("bobcat-board-examples-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_app, recursive: true);
        }
        catch (IOException)
        {
            // the temp folder is the OS's to clear
        }
    }

    // ---- boards ---------------------------------------------------------------------------------

    private static string board(params string[] slices) => $$"""{ "slices": [ {{string.Join(",\n", slices)}} ] }""";

    private static string slice(string title, string command, string commandFields, string @event, string eventFields, string chapter = "Shifts", params string[] specs)
        => $$"""
           {
             "title": "{{title}}", "chapter": "{{chapter}}", "sliceType": "STATE_CHANGE", "aggregates": ["Shift"],
             "commands": [ { "id": "c-{{command}}", "title": "{{command}}", "type": "COMMAND", "fields": [ {{commandFields}} ] } ],
             "events": [ { "id": "e-{{@event}}", "title": "{{@event}}", "type": "EVENT", "fields": [ {{eventFields}} ] } ],
             "specifications": [ {{string.Join(",\n", specs)}} ]
           }
           """;

    private static string spec(string title, string given, string when, string then) => $$"""{ "title": "{{title}}", "given": [ {{given}} ], "when": [ {{when}} ], {{then}} }""";

    private static string on(string kind, string title, string fields = "") => $$"""{ "title": "{{title}}", "type": "SPEC_{{kind}}", "fields": [ {{fields}} ] }""";

    private const string CabId = """{ "name": "cabId", "type": "UUID", "idAttribute": true }""";
    private const string CabExample = """{ "name": "cabId", "example": "01a2dfb6-5c00-7000-8000-0000000000a1" }""";

    private static string start(params string[] specs) => slice("Start Shift", "Start Shift", CabId, "Shift Started", CabId, specs: specs);

    private static readonly string Started = spec("start a shift", "", on("COMMAND", "Start Shift", CabExample), $"\"then\": [ {on("EVENT", "Shift Started", CabExample)} ]");

    private EventModelImportResult import(string json, params string[] chapters)
        => EventModelImport.Run(EventModelersJsonReader.Read(json), _app, new EventModelImportOptions("Cabs") { Chapters = chapters });

    private string source() => string.Join("\n", Directory.EnumerateFiles(_app, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(File.ReadAllText));

    /// <summary>What was written, compiled and run, with the statements of one slice folded as JasperFx folds them.</summary>
    private EventModelSliceDescriptor model(string sliceName)
    {
        var trees = Directory.EnumerateFiles(_app, "*.cs", SearchOption.AllDirectories).Select(x => CSharpSyntaxTree.ParseText(File.ReadAllText(x), path: x));
        var compilation = CSharpCompilation.Create("Boards" + Guid.NewGuid().ToString("N"), trees, CSharpModelWriterTests.references(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        emitted.Success.ShouldBeTrue(string.Join(Environment.NewLine, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        var descriptors = Assembly.Load(stream.ToArray()).GetTypes().Where(typeof(EventModelDefinition).IsAssignableFrom)
            .Select(x =>
            {
                var builder = new EventModelBuilder();
                ((EventModelDefinition)Activator.CreateInstance(x)!).Configure(builder);
                return builder.Build("Cabs");
            }).ToList();

        return EventModelDescriptor.Merge("Cabs", descriptors).Slices.Single(x => x.Name == sliceName);
    }

    // ---- bobcat#1021 ----------------------------------------------------------------------------

    private static readonly string EndShift = slice("End Shift", "End Shift", CabId, "Shift Ended",
        CabId + """, { "name": "takings", "type": "Decimal", "optional": true }, { "name": "driver", "type": "String", "pii": true }""");

    // Its example gives the fields in another order than the declaration, and a whole number for the decimal
    private static readonly string StartAfterAnEnd = start(spec("start again",
        on("EVENT", "Shift Ended", """{ "name": "takings", "example": "250" }, { "name": "driver", "example": "Ann" }, """ + CabExample),
        on("COMMAND", "Start Shift", CabExample), $"\"then\": [ {on("EVENT", "Shift Started", CabExample)} ]"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void a_declared_field_wins_over_an_example_whichever_slice_comes_first(bool declaredFirst)
    {
        import(declaredFirst ? board(EndShift, StartAfterAnEnd) : board(StartAfterAnEnd, EndShift));

        var code = source();
        code.ShouldContain("public record ShiftEnded(Guid CabId, decimal? Takings, [Pii] string Driver);", customMessage: code);
        code.ShouldContain(".Field(\"CabId\").OfType<Guid>().Identity()");
    }

    // ---- bobcat#1022 ----------------------------------------------------------------------------

    private const string RideFields = """{ "name": "rideId", "type": "UUID", "idAttribute": true }, { "name": "address", "type": "String" }, { "name": "fare", "type": "Decimal" }""";

    private static string refusedRide(string fields)
        => slice("Request Ride", "Request Ride", RideFields, "Ride Requested", RideFields, "Rides",
            $$"""{ "title": "a ride with no address is refused", "given": [], "when": [ {{on("COMMAND", "Request Ride", fields)}} ], "then": [], "expectError": true }""");

    [Fact]
    public void an_empty_text_example_on_a_filled_in_step_is_kept_and_called_out()
    {
        var result = import(board(refusedRide("""{ "name": "rideId", "example": "r-1" }, { "name": "address", "example": "" }, { "name": "fare", "example": "" }""")));

        // The fare is a decimal, so its empty example is not a value: nobody filled it in
        source().ShouldContain("[\"rideId\"] = \"r-1\", [\"address\"] = \"\" }");

        var callout = result.Callouts.Single(x => x.Code == ImportCalloutCodes.EmptyExampleValue);
        callout.Slice.ShouldBe("RequestRide");
        callout.Examples.ShouldBe(["a ride with no address is refused"]);
        callout.Message.ShouldContain("gives Request Ride.address an empty value");
        result.Report.ShouldContain(callout.Message);
    }

    [Fact]
    public void a_step_whose_every_example_is_empty_was_not_filled_in()
    {
        var result = import(board(refusedRide("""{ "name": "rideId", "example": "" }, { "name": "address", "example": "" }""")));

        source().ShouldContain("Act = SpecificationActDescriptor.MessageReceived(\"RequestRide\"),");
        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.EmptyExampleValue);
        result.Report.ShouldContain("1 example step(s) give only empty values, read as not filled in and left out: Request Ride in 'a ride with no address is refused'.");
    }

    [Fact]
    public void an_empty_example_says_nothing_about_a_fields_type()
    {
        // No element declares "zone", so the examples are all the import knows of it
        string ride(string title, string zone) => spec(title, "", on("COMMAND", "Request Ride", $$"""{ "name": "rideId", "example": "r-1" }, { "name": "zone", "example": "{{zone}}" }"""),
            $"\"then\": [ {on("EVENT", "Ride Requested")} ]");
        import(board(slice("Request Ride", "Request Ride", RideFields, "Ride Requested", RideFields, "Rides", ride("no zone", ""), ride("a zone", "7"))));

        source().ShouldContain("int Zone)");
    }

    // ---- bobcat#1023 ----------------------------------------------------------------------------

    private static string second(string then) => spec("a second start records nothing", on("EVENT", "Shift Started", CabExample), on("COMMAND", "Start Shift", CabExample), then);

    [Fact]
    public void an_empty_then_emits_nothing_and_asks()
    {
        var result = import(board(start(Started, second("\"then\": []"))));

        var specs = model("StartShift").Specifications;
        specs.Single(x => x.Identity.EndsWith("a second start records nothing")).Body!.Outcomes.Single().Kind.ShouldBe(SpecificationOutcomeKind.NothingEmitted);
        specs.Single(x => x.Identity.EndsWith("start a shift")).Body!.Outcomes.Single().Kind.ShouldBe(SpecificationOutcomeKind.EventEmitted);

        var callout = result.Callouts.Single(x => x.Code == ImportCalloutCodes.NothingEmittedAssumed);
        callout.Examples.ShouldBe(["a second start records nothing"]);
        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.ExampleWithoutOutcome);
    }

    [Fact]
    public void an_expected_error_with_an_empty_then_is_still_a_refusal()
    {
        var result = import(board(start(Started, second("\"then\": [], \"expectError\": true"))));

        source().ShouldContain("SpecificationOutcomeDescriptor.Refusal(");
        source().ShouldNotContain("NothingEmitted");
        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.NothingEmittedAssumed);
    }

    [Fact]
    public void an_example_with_no_then_at_all_is_called_out_and_claims_nothing()
    {
        var result = import(board(start(Started, second("\"contextNote\": \"unfinished\""))));

        source().ShouldNotContain("NothingEmitted");
        result.Callouts.Single(x => x.Code == ImportCalloutCodes.ExampleWithoutOutcome).Examples.ShouldBe(["a second start records nothing"]);
    }

    // ---- bobcat#1024 ----------------------------------------------------------------------------

    [Fact]
    public void a_new_example_of_an_existing_slice_is_added_with_its_body_and_only_once()
    {
        import(board(start(Started)));
        var before = Directory.EnumerateFiles(_app, "*Model.cs", SearchOption.AllDirectories).Single();
        var written = File.ReadAllText(before);

        var result = import(board(start(Started, second("\"then\": []"))));

        var specs = model("StartShift").Specifications;
        specs.Select(x => x.Identity).ShouldBe(["StartShift/start a shift", "StartShift/a second start records nothing"]);
        specs[1].Body!.GivenEvents.Single().Event.ShouldBe("ShiftStarted");

        // The declaration is as it was; the example is a statement reopening the slice after it
        var closing = written.LastIndexOf("    }", StringComparison.Ordinal);
        File.ReadAllText(before).ShouldStartWith(written[..closing]);
        var callout = result.Callouts.Single(x => x.Code == ImportCalloutCodes.MergedSliceRoles);
        callout.Slice.ShouldBe("StartShift");
        callout.Roles.ShouldBe(["LinksToSpecification(StartShift/a second start records nothing)"]);

        var merged = source();
        import(board(start(Started, second("\"then\": []"))));
        source().ShouldBe(merged, "importing twice changes nothing the second time");
    }

    [Fact]
    public void a_specification_the_board_does_not_have_is_not_reported_as_removed()
    {
        import(board(start(Started, second("\"then\": []"))));

        import(board(start(Started))).Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.SliceRoleRemovedOnBoard);
    }

    // ---- bobcat#1025 ----------------------------------------------------------------------------

    private static readonly string Ride = slice("Request Ride", "Request Ride", RideFields, "Ride Requested", RideFields, "Rides");

    [Fact]
    public void a_board_file_for_each_chapter_is_one_line_with_nothing_to_delete()
    {
        import(board(start(Started), EndShift));

        var result = import(board(Ride));

        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.SliceRemovedOnBoard);
        var callout = result.Callouts.Single(x => x.Code == ImportCalloutCodes.ChapterNotOnBoard);
        callout.Chapters.ShouldBe(["Shifts"]);
        callout.File.ShouldNotBeNull().ShouldEndWith("ShiftsModel.cs");
        callout.Fix.ShouldBeNull();
        callout.Message.ShouldContain("declares 2 slices (StartShift, EndShift) of chapter 'Shifts'");
        callout.Message.ShouldContain("if the chapter is kept in another board file, there is nothing to do");
    }

    [Fact]
    public void a_slice_gone_from_a_chapter_the_board_still_has_is_reported_as_before()
    {
        import(board(start(Started), EndShift));

        var result = import(board(start(Started)));

        var removed = result.Callouts.Single(x => x.Code == ImportCalloutCodes.SliceRemovedOnBoard);
        removed.Slice.ShouldBe("EndShift");
        removed.Fix.ShouldNotBeNull().ShouldStartWith("Delete the statement declaring slice EndShift");
        result.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.ChapterNotOnBoard);
    }

    [Fact]
    public void one_board_imported_a_chapter_at_a_time_says_neither()
    {
        var both = board(start(Started), Ride);
        import(both, "Shifts");

        import(both, "Rides").Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.ChapterNotOnBoard || x.Code == ImportCalloutCodes.SliceRemovedOnBoard);
    }
}
