using System.Reflection;
using Bobcat.EventModel.Emlang;
using JasperFx.Events.EventModeling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#964: a chapter is a namespace, so a chapter sharing a type's name shadows that type everywhere a bare name
/// would look in its parent namespace first. The chapter <c>Checkout</c>'s <c>.Against&lt;Cart&gt;()</c>, beside the
/// chapter <c>Cart</c>, binds <c>Cart</c> to the namespace <c>Shop.Cart</c> (CS0118). These compile the output, the first
/// import's and a re-import's merge, rather than matching text, as #405's own tests do.
/// </summary>
public sealed class ShadowedTypeNameTests : IDisposable
{
    /// <summary>
    /// The chapter <c>Cart</c> owns the aggregate <c>Cart</c>; <c>Checkout</c> decides against the same stream; the chapter
    /// <c>Add Item</c> shares its command's name and appends to the <c>Cart</c> stream too.
    /// </summary>
    private const string Shop =
        """
        slices:
          Cart:
            steps:
              - c: Shopper/Open Cart
                props: { cartId: c-1 }
              - e: Shopper/Cart Opened
                props: { cartId: c-1 }
              - c: Shopper/Empty Cart
                props: { cartId: c-1 }
              - e: Shopper/Cart Emptied
                props: { cartId: c-1 }
            tests:
              Emptied:
                given: [{ e: Shopper/Cart Opened }]
                when: [{ c: Shopper/Empty Cart }]
                then: [{ e: Shopper/Cart Emptied }]
          Checkout:
            steps:
              - c: Shopper/Submit Cart
                props: { cartId: c-1 }
              - e: Shopper/Cart Submitted
                props: { cartId: c-1 }
            tests:
              Submitted:
                given: [{ e: Shopper/Cart Opened }]
                when: [{ c: Shopper/Submit Cart }]
                then: [{ e: Shopper/Cart Submitted }]
          Add Item:
            steps:
              - c: Shopper/Add Item
                props: { cartId: c-1 }
              - e: Shopper/Cart Item Added
                props: { cartId: c-1 }
            tests:
              Added:
                given: [{ e: Shopper/Cart Opened }]
                when: [{ c: Shopper/Add Item }]
                then: [{ e: Shopper/Cart Item Added }]
        """;

    /// <summary>Two chapters whose names no type shares.</summary>
    private const string Ordering =
        """
        slices:
          Ordering:
            steps:
              - c: Member/Place Order
                props: { orderId: order-123 }
              - e: Member/Order Placed
                props: { orderId: order-123 }
              - c: Member/Cancel Order
                props: { orderId: order-123 }
              - e: Member/Order Cancelled
                props: { orderId: order-123 }
          Shipping:
            steps:
              - c: Member/Ship Order
                props: { orderId: order-123 }
              - e: Member/Order Shipped
                props: { orderId: order-123 }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("bobcat-shadowed-").FullName;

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

    private string app => Path.Combine(_root, "Shop");

    private static ImportedEventModel model(string yaml) => EmlangImport.ToCurated(EmlangReader.Read(yaml), "Shop").Model;

    private static CSharpModelWriter.Output write(string yaml, bool perChapter, bool strongTypedIds = false)
    {
        var imported = model(yaml);
        var ids = strongTypedIds ? StrongTypedIds.For(imported, CSharpModelWriter.StubNames(imported)) : StrongTypedIds.None;
        return CSharpModelWriter.Write(imported, "Shop", null, perChapter, ids);
    }

    private static string definitionOf(CSharpModelWriter.Output output, string chapter)
        => output.DefinitionFiles.Single(x => x.Path == $"Features/{chapter}/{chapter}Model.cs").Content;

    private static IEnumerable<string> everyFile(CSharpModelWriter.Output output)
        => output.StubFiles.Concat(output.DefinitionFiles).Select(x => x.Content).Append(output.Definition);

    /// <summary>The Shop board with the slice Abandon Cart added to the chapter Checkout, against the same stream.</summary>
    private static string withAbandon()
    {
        const string after = "      - e: Shopper/Cart Submitted\n        props: { cartId: c-1 }\n";
        var yaml = Shop.Replace("\r", "");
        yaml.ShouldContain(after);
        return yaml.Replace(after, after
                                   + "      - c: Shopper/Abandon Cart\n        props: { cartId: c-1 }\n"
                                   + "      - e: Shopper/Cart Abandoned\n        props: { cartId: c-1 }\n");
    }

    /// <summary>The board up to, not including, <paramref name="marker"/>'s line.</summary>
    private static string upTo(string yaml, string marker)
    {
        yaml = yaml.Replace("\r", "");
        var at = yaml.IndexOf(marker, StringComparison.Ordinal);
        at.ShouldBeGreaterThan(0);
        return yaml[..at];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_chapter_sharing_its_aggregates_name_and_a_sibling_on_the_same_stream_compile(bool strongTypedIds)
    {
        var output = write(Shop, perChapter: true, strongTypedIds);

        CSharpModelWriterTests.compile(output).ShouldBeEmpty();

        // The sibling chapter names the aggregate past the namespace that shadows it
        var checkout = definitionOf(output, "Checkout");
        checkout.ShouldContain(".Against<global::Shop.Cart.Cart>()");
        checkout.ShouldNotContain("<Cart>");

        // The chapter Cart's own definition is in the aggregate's namespace, which finds the type first
        var cart = definitionOf(output, "Cart");
        cart.ShouldContain("model.ForAggregate<Cart>()");
        cart.ShouldNotContain("global::");

        // And the compiled definitions mean what the board said: Checkout decides against the Cart aggregate
        var slices = CSharpModelWriterTests.buildAll(output).SelectMany(x => x.Model.Slices).ToList();
        slices.Single(x => x.Name == "SubmitCart").AggregateTypes!.Select(x => x.Name).ShouldBe(["Cart"]);
    }

    [Fact]
    public void a_chapter_sharing_its_commands_name_compiles_one_definition_per_chapter()
    {
        var output = write(Shop, perChapter: true);

        CSharpModelWriterTests.compile(output).ShouldBeEmpty();

        // The command is in its chapter's own namespace, so its own definition names it bare; the aggregate Cart is
        // shadowed there by the sibling chapter Cart, so that is qualified
        var addItem = definitionOf(output, "AddItem");
        addItem.ShouldContain("model.Command<AddItem>()");
        addItem.ShouldContain("global::Shop.Cart.Cart");
    }

    [Fact]
    public void a_chapter_sharing_its_commands_name_compiles_as_a_single_definition()
    {
        var output = write(Shop, perChapter: false);

        CSharpModelWriterTests.compile(output).ShouldBeEmpty();

        // The one definition is in the root namespace, where both chapters' namespaces shadow their types
        output.Definition.ShouldContain("model.Command<global::Shop.AddItem.AddItem>()");
        output.Definition.ShouldContain(".OnStream<global::Shop.Cart.Cart>()");

        var slices = CSharpModelWriterTests.buildAll(output).SelectMany(x => x.Model.Slices).ToList();
        slices.Single(x => x.Name == "AddItem").CommandType!.Name.ShouldBe("AddItem");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void nothing_is_qualified_when_nothing_collides(bool perChapter, bool strongTypedIds)
    {
        var output = write(Ordering, perChapter, strongTypedIds);

        CSharpModelWriterTests.compile(output).ShouldBeEmpty();
        foreach (var content in everyFile(output)) content.ShouldNotContain("global::");
    }

    [Fact]
    public void qualifying_twice_changes_nothing()
    {
        // Wolverine's write-specs qualifies the files it is handed again; a name already qualified is left alone
        var output = write(Shop, perChapter: true);
        var files = output.StubFiles.Concat(output.DefinitionFiles).ToList();
        var shadowed = ShadowedTypeNames.For(CSharpModelWriter.Layout(model(Shop), "Shop"), "Shop", [], files);

        foreach (var file in files) shadowed.Qualify(file.Content).ShouldBe(file.Content);
    }

    [Fact]
    public void a_re_import_merges_a_slice_against_the_shadowed_aggregate_that_compiles()
    {
        import(Shop, perChapter: true);
        var path = Path.Combine(app, "Features", "Checkout", "CheckoutModel.cs");
        var before = File.ReadAllText(path);

        var writer = import(withAbandon(), perChapter: true);
        writer.Files.ShouldContain(x => x.Path == path && x.Mode == "merge");

        var after = File.ReadAllText(path);
        after.ShouldNotBe(before);

        // The merged statement names the aggregate qualified, like the first import's
        var added = after[after.IndexOf("model.Command<AbandonCart>()", StringComparison.Ordinal)..];
        added.ShouldContain(".Against<global::Shop.Cart.Cart>()");
        added.ShouldNotContain("<Cart>");

        compileApp().Single(x => x.Name == "AbandonCart").AggregateTypes!.Select(x => x.Name).ShouldBe(["Cart"]);

        // And a further run changes nothing
        var snapshot = snapshotOf();
        import(withAbandon(), perChapter: true);
        snapshotOf().ShouldBe(snapshot);
    }

    [Fact]
    public void a_re_import_merges_a_chapter_sharing_its_commands_name_into_a_single_definition_that_compiles()
    {
        // The first board has no chapter Add Item; the re-import adds it, and its command lands in the root definition
        import(upTo(Shop, "  Add Item:"), perChapter: false);
        var path = Path.Combine(app, "Shop.cs");
        File.ReadAllText(path).ShouldNotContain("AddItem");

        import(Shop, perChapter: false);

        var merged = File.ReadAllText(path);
        merged.ShouldContain("model.Command<global::Shop.AddItem.AddItem>()");

        compileApp().Single(x => x.Name == "AddItem").CommandType!.Name.ShouldBe("AddItem");
    }

    [Fact]
    public void a_re_import_qualifies_nothing_when_nothing_collides()
    {
        import(upTo(Ordering, "      - c: Member/Cancel Order"), perChapter: true);

        var writer = import(Ordering, perChapter: true);
        writer.Files.ShouldContain(x => x.Mode == "merge");

        foreach (var content in snapshotOf().Values) content.ShouldNotContain("global::");
        compileApp().ShouldContain(x => x.Name == "CancelOrder");
    }

    private ImportFileWriter import(string yaml, bool perChapter)
    {
        var imported = model(yaml);
        var output = CSharpModelWriter.Write(imported, "Shop", null, perChapter);

        var writer = new ImportFileWriter(force: false);
        writer.WriteStubs(app, output.StubFiles);
        writer.WriteDefinitions(app, perChapter ? output.DefinitionFiles : [new GeneratedFile("Shop.cs", output.Definition)], imported);
        return writer;
    }

    private Dictionary<string, string> snapshotOf()
        => Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories).ToDictionary(x => x, File.ReadAllText);

    /// <summary>Compile every stub and definition the app directory holds, then run the definitions.</summary>
    private IReadOnlyList<EventModelSliceDescriptor> compileApp()
    {
        var trees = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Select(x => CSharpSyntaxTree.ParseText(File.ReadAllText(x), path: x));
        var compilation = CSharpCompilation.Create("Merged" + Guid.NewGuid().ToString("N"), trees, CSharpModelWriterTests.references(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        emitted.Success.ShouldBeTrue("the merged code must compile: "
                                     + string.Join(Environment.NewLine, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        return Assembly.Load(stream.ToArray()).GetTypes()
            .Where(t => typeof(EventModelDefinition).IsAssignableFrom(t))
            .SelectMany(t =>
            {
                var builder = new EventModelBuilder();
                ((EventModelDefinition)Activator.CreateInstance(t)!).Configure(builder);
                return builder.Build("Shop").Slices;
            })
            .ToList();
    }
}
