using System.Runtime.CompilerServices;
using Bobcat.EventModel.Dcb;
using Bobcat.EventModel.Emlang;
using Bobcat.EventModel.Esdm;
using JasperFx.Events.EventModeling;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#935: <c>import-event-model</c> resolves a board's titles through JasperFx's <see cref="EventModelLabelLookup"/>
/// before it infers a name, so a board drawn in the domain's language lands on the types the code already labels
/// with <c>[EventModelLabel]</c>. One real board file per format, the labels read from source the way the import
/// reads the project it writes into, and a board imported over code without labels, which changes nothing.
/// </summary>
public class ImportLabelTests
{
    private static string fixtures([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "Fixtures", "Import");

    private static string board(string file) => Path.Combine(fixtures(), "boards", file);

    private static string vendored(string path) => Path.Combine(fixtures(), "vendored", path);

    private static IReadOnlyList<string> esdmFiles(string directory)
        => Directory.EnumerateFiles(vendored(directory), "*.esdm.yaml").Order(StringComparer.Ordinal).Select(File.ReadAllText).ToList();

    private static string tempDirectory() => Directory.CreateTempSubdirectory("bobcat-labels-").FullName;

    // ---- reading the labels from source ---------------------------------------------------------------

    [Fact]
    public void reads_labels_from_types_members_record_parameters_and_enum_members()
    {
        var labels = ImportLabels.FromSource("""
            namespace Claims;

            [EventModelLabel("Schaden gemeldet")]
            public record ClaimReported(Guid ClaimId, [property: EventModelLabel("Schadennummer")] string ClaimNumber, ClaimStatus Status)
            {
                [EventModelLabel("Gemeldet am")] public DateTimeOffset ReportedAt { get; init; }
            }

            [JasperFx.EventModelLabel(label: "Schaden melden")]
            public class ReportClaim
            {
                [EventModelLabel(Label = "Versicherter")] public string Insured = "";
            }

            public enum ClaimStatus
            {
                [EventModelLabel("Offen")] Open,
                [EventModelLabel("Abgeschlossen")] Closed,
            }
            """);

        labels.HasLabels.ShouldBeTrue();

        var callouts = new List<ImportCallout>();
        labels.Type("Schaden gemeldet", EmlangImport.PascalName, callouts).ShouldBe("ClaimReported");
        labels.Type("Schaden melden", EmlangImport.PascalName, callouts).ShouldBe("ReportClaim");
        labels.Field("ClaimReported", "Schadennummer", EmlangImport.PascalName, callouts).ShouldBe("ClaimNumber");
        labels.Field("ClaimReported", "Gemeldet am", EmlangImport.PascalName, callouts).ShouldBe("ReportedAt");
        labels.Field("ReportClaim", "Versicherter", EmlangImport.PascalName, callouts).ShouldBe("Insured");
        labels.Value("ClaimReported", "Status", "Abgeschlossen", callouts).ShouldBe("Closed");
        callouts.ShouldBeEmpty();
    }

    [Fact]
    public void an_attribute_of_its_own_counts_by_its_label_argument_or_its_single_string()
    {
        // A domain kernel that references no JasperFx declares its own EventModelLabel
        var labels = ImportLabels.FromSource("""
            [EventModelLabel("de", label: "Kurs definiert")] public record CourseDefined;
            [EventModelLabel(1, "Kurs archiviert")] public record CourseArchived;
            [EventModelLabel("de", "Kurs geändert")] public record CourseChanged;
            """);

        var callouts = new List<ImportCallout>();
        labels.Type("Kurs definiert", EmlangImport.PascalName, callouts).ShouldBe("CourseDefined");
        labels.Type("Kurs archiviert", EmlangImport.PascalName, callouts).ShouldBe("CourseArchived");

        // Two string arguments and neither named label: no telling which is the label, so none is read
        labels.Type("Kurs geändert", EmlangImport.PascalName, callouts).ShouldBeNull();
    }

    [Fact]
    public void a_title_two_types_carry_is_called_out_and_inferred()
    {
        var labels = ImportLabels.FromSource("""
            [EventModelLabel("Schaden gemeldet")] public record ClaimReported;
            [EventModelLabel("Schaden gemeldet")] public record DamageReported;
            """);

        var callouts = new List<ImportCallout>();
        labels.Type("Schaden gemeldet", EmlangImport.PascalName, callouts).ShouldBeNull();
        labels.Type("Schaden storniert", EmlangImport.PascalName, callouts).ShouldBeNull();

        callouts.Select(x => (x.Code, x.Type)).ShouldBe([
            (EventModelTitleCallouts.Ambiguous, "SchadenGemeldet"),
            (EventModelTitleCallouts.NoLabel, "SchadenStorniert"),
        ]);
    }

    // ---- one real board per format --------------------------------------------------------------------

    [Fact]
    public void an_emlang_board_lands_on_the_types_the_project_labels()
    {
        var directory = tempDirectory();
        File.WriteAllText(Path.Combine(directory, "Orders.cs"), """
            using JasperFx;

            namespace Shop.Domain;

            [EventModelLabel("Place Order")]
            public record SubmitOrder(Guid OrderId, [property: EventModelLabel("total")] decimal Amount);

            [EventModelLabel("Order Placed")]
            public record OrderSubmitted(Guid OrderId);
            """);

        var result = EventModelImport.Run(EmlangReader.Read(File.ReadAllText(board("shop.yaml"))), directory, new EventModelImportOptions("Shop"));

        var written = writtenFiles(directory);
        var definition = written.Single(x => x.Key.EndsWith("OrderingModel.cs")).Value;
        definition.ShouldContain("model.Command<SubmitOrder>()");
        definition.ShouldContain(".Emits<OrderSubmitted>()");
        definition.ShouldContain(".Field(\"Amount\")");
        definition.ShouldContain("new GivenEventDescriptor(\"OrderSubmitted\")");

        // No stub invented from the titles the code already names
        written.Values.ShouldNotContain(x => x.Contains("record PlaceOrder") || x.Contains("record OrderPlaced"));

        // A title the code does not label is inferred as before, and said
        written.Values.ShouldContain(x => x.Contains("record CancelOrder("));
        result.Callouts.ShouldContain(x => x.Code == EventModelTitleCallouts.NoLabel && x.Type == "CancelOrder");
        result.Report.ShouldContain(x => x.Contains($"[{EventModelTitleCallouts.NoLabel}]"));
    }

    [Fact]
    public void an_eventmodelers_ai_export_lands_on_the_types_the_project_labels()
    {
        var directory = tempDirectory();
        File.WriteAllText(Path.Combine(directory, "Cart.cs"), """
            namespace Cart.Domain;

            [EventModelLabel("Add Item")]
            public record AddProductToCart(Guid AggregateId, string Description, string Image,
                [EventModelLabel("price")] decimal UnitPrice, Guid ItemId, Guid ProductId);

            [EventModelLabel("Item Added")]
            public record ProductAddedToCart(Guid AggregateId, Guid ItemId);
            """);

        var json = File.ReadAllText(vendored(Path.Combine("emspec", "nebulit-demo", "config.json")));
        var result = EventModelImport.Run(EventModelersJsonReader.Read(json), directory, new EventModelImportOptions("Cart"));

        var written = writtenFiles(directory);
        var definitions = string.Join("\n", written.Where(x => x.Key.EndsWith("Model.cs")).Select(x => x.Value));
        definitions.ShouldContain("model.Command<AddProductToCart>()");
        definitions.ShouldContain("model.Shape<AddProductToCart>()");
        definitions.ShouldContain(".Field(\"UnitPrice\")");
        written.Values.ShouldNotContain(x => x.Contains("record AddItem(") || x.Contains("record ItemAdded("));

        // The board the import read carries the code's name for the event card, wherever it attaches
        result.Import.Board!.Chapters.SelectMany(x => x.Steps).ShouldContain(x => x.Kind == EmlangElementKind.Event && x.Label == "ProductAddedToCart");
        result.Import.Board.Chapters.SelectMany(x => x.Steps).ShouldNotContain(x => x.Label == "Item Added");
        written.Values.ShouldNotContain(x => x.Contains("ItemAdded"));
        result.Callouts.ShouldContain(x => x.Code == EventModelTitleCallouts.NoLabel && x.Type == "RemoveItem");
    }

    [Fact]
    public void a_dcb_playground_model_lands_on_the_types_the_code_labels()
    {
        // The identifier CourseDefined matches the label "Course defined" by its letters alone
        var labels = ImportLabels.FromSource("""
            [EventModelLabel("Course defined")]
            public record CourseCreated(string CourseId, [property: EventModelLabel("Capacity")] int Seats);

            [EventModelLabel("Define course")]
            public record CreateCourse(string CourseId, [property: EventModelLabel("Capacity")] int Seats);
            """);

        var json = File.ReadAllText(vendored(Path.Combine("dcb", "examples", "course-simple.dcb.json")));
        var result = DcbPlaygroundReader.ToCurated(json, "Courses", null, labels);

        var define = result.Model.Slices.Single(x => x.Name == "CreateCourse");
        define.Command.ShouldBe("CreateCourse");
        define.Events.ShouldContain("CourseCreated");
        define.Elements["CreateCourse"].DeclaredFields.Keys.ShouldContain("Seats");
        define.Elements["CourseCreated"].DeclaredFields.Keys.ShouldContain("Seats");

        // The scenarios name the code's types and members
        var published = define.Specifications!.Scenarios.Single(x => x.Model!.GivenEvents.Count == 0);
        published.When!.Command.ShouldBe("CreateCourse");
        published.When.With.Keys.ShouldContain("Seats");
        published.Then.Single().Event.ShouldBe("CourseCreated");

        // A projection folding the event folds the code's type
        result.Model.Slices.Single(x => x.Name == "CourseCapacity").ConsumedEvents.ShouldContain("CourseCreated");

        result.Model.Slices.ShouldNotContain(x => x.Name == "DefineCourse");
        result.Callouts.ShouldContain(x => x.Code == EventModelTitleCallouts.NoLabel && x.Type == "CourseArchived");
    }

    [Fact]
    public void an_esdm_model_lands_on_the_types_the_code_labels()
    {
        var labels = ImportLabels.FromSource("""
            [EventModelLabel("acquire")]
            public record AcquireBook(string Title, string Author, [property: EventModelLabel("isbn")] string Isbn13);

            [EventModelLabel("acquired")]
            public record BookAcquired(string Title, string Author, [property: EventModelLabel("isbn")] string Isbn13);

            [EventModelLabel("book")]
            public class CatalogBook
            {
                [EventModelLabel("isbn")] public string Isbn13 { get; set; } = "";
            }
            """);

        var result = EsdmReader.ToCurated(esdmFiles(Path.Combine("esdm", "your-first-model")), null, null, labels);

        var acquire = result.Model.Slices.Single(x => x.Name == "AcquireBook");
        acquire.Aggregates.ShouldBe(["CatalogBook"]);
        acquire.Events.ShouldBe(["BookAcquired"]);
        acquire.Elements["AcquireBook"].DeclaredFields.Keys.ShouldContain("Isbn13");
        acquire.Elements["BookAcquired"].DeclaredFields.Keys.ShouldContain("Isbn13");
        acquire.Elements["CatalogBook"].Identities.ShouldBe(["Isbn13"]);
        result.Model.EventStreams["BookAcquired"].ShouldBe("CatalogBook");

        result.Model.Slices.ShouldNotContain(x => x.Name == "Acquire");
    }

    [Fact]
    public void an_enum_value_on_the_board_is_the_member_labelled_with_it()
    {
        var labels = ImportLabels.FromSource("""
            [EventModelLabel("Schaden abgeschlossen")]
            public record ClaimClosed(Guid ClaimId, ClaimStatus Status);

            public enum ClaimStatus { [EventModelLabel("Offen")] Open, [EventModelLabel("Abgeschlossen")] Closed }
            """);

        var board = EmlangReader.Read("""
            slices:
              Claims:
                steps:
                  - c: Agent/Close Claim
                    props: { claimId: c-1 }
                  - e: Agent/Schaden abgeschlossen
                    props: { claimId: c-1, Status: Abgeschlossen }
                tests:
                  ClosingAClaim:
                    when: [{ c: Agent/Close Claim, props: { claimId: c-1 } }]
                    then: [{ e: Agent/Schaden abgeschlossen, props: { claimId: c-1, Status: Abgeschlossen } }]
            """);

        var result = EmlangImport.ToCurated(board, "Claims", null, null, null, labels);

        var scenario = result.Model.Slices.Single(x => x.Name == "CloseClaim").Specifications!.Scenarios.Single();
        var emitted = scenario.Model!.Outcomes.OfType<Scenarios.EventEmitted>().Single();
        emitted.Event.ShouldBe("ClaimClosed");
        emitted.Values["Status"].ShouldBe("Closed");
    }

    // ---- without labels nothing changes ---------------------------------------------------------------

    private const string unlabelled = """
        namespace Shop.Domain;

        public record PlaceOrder(Guid OrderId, decimal Total);
        public record CourseDefined(string CourseId, int Capacity);
        public record Acquired(string Title, string Author, string Isbn);
        """;

    [Fact]
    public void code_without_labels_changes_nothing_for_any_format()
    {
        var labels = ImportLabels.FromSource(unlabelled);
        labels.HasLabels.ShouldBeFalse();

        var shop = EmlangReader.Read(File.ReadAllText(board("shop.yaml")));
        render(EmlangImport.ToCurated(shop, "Shop", null, null, null, labels)).ShouldBe(render(EmlangImport.ToCurated(shop, "Shop")));

        var cart = EventModelersJsonReader.Read(File.ReadAllText(vendored(Path.Combine("emspec", "nebulit-demo", "config.json"))));
        render(EmlangImport.ToCurated(cart, "Cart", null, null, null, labels)).ShouldBe(render(EmlangImport.ToCurated(cart, "Cart")));

        var dcb = File.ReadAllText(vendored(Path.Combine("dcb", "examples", "course-simple.dcb.json")));
        render(DcbPlaygroundReader.ToCurated(dcb, "Courses", null, labels)).ShouldBe(render(DcbPlaygroundReader.ToCurated(dcb, "Courses")));

        var esdm = esdmFiles(Path.Combine("esdm", "your-first-model"));
        render(EsdmReader.ToCurated(esdm, null, null, labels)).ShouldBe(render(EsdmReader.ToCurated(esdm)));
    }

    [Fact]
    public void an_import_over_unlabelled_code_writes_what_it_always_wrote()
    {
        var shop = EmlangReader.Read(File.ReadAllText(board("shop.yaml")));

        var scanned = tempDirectory();
        File.WriteAllText(Path.Combine(scanned, "Domain.cs"), unlabelled);
        var plain = tempDirectory();
        File.WriteAllText(Path.Combine(plain, "Domain.cs"), unlabelled);

        var withScan = EventModelImport.Run(shop, scanned, new EventModelImportOptions("Shop"));
        var without = EventModelImport.Run(shop, plain, new EventModelImportOptions("Shop") { Labels = ImportLabels.None });

        withScan.Callouts.Select(x => x.Message).ShouldBe(without.Callouts.Select(x => x.Message.Replace(plain, scanned)));
        withScan.Report.ShouldBe(without.Report.Select(x => x.Replace(plain, scanned)));
        writtenFiles(scanned).Select(x => (Path.GetRelativePath(scanned, x.Key), x.Value))
            .ShouldBe(writtenFiles(plain).Select(x => (Path.GetRelativePath(plain, x.Key), x.Value)));
    }

    private static string render(EmlangImportResult result)
    {
        var output = CSharpModelWriter.Write(result.Model, "Labels", null, perChapter: true);
        return string.Join("\n----\n", output.StubFiles.Select(x => $"{x.Path}\n{x.Content}")
            .Concat(output.DefinitionFiles.Select(x => $"{x.Path}\n{x.Content}"))
            .Append(output.Definition)
            .Concat(result.Report)
            .Concat(result.Callouts.Select(x => $"{x.Code} {x.Message}")));
    }

    private static Dictionary<string, string> writtenFiles(string directory)
        => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .ToDictionary(x => x, File.ReadAllText);
}
