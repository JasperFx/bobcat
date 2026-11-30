using Bobcat.EventModel.Emlang;
using JasperFx.Events.EventModeling;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#870: the import writes <c>.Inferred()</c> (JasperFx 3.19, jasperfx#1308) after each hint it guessed, so a
/// guess stays a guess on the compiled model after the import's own output is gone. A hint the board states or the
/// command line gives (<c>--aggregate</c>, <c>--starts-stream</c>) is a decision and gets no marker. The re-import's
/// handling of the markers is in <see cref="ImportMergeTests"/>.
/// </summary>
public class InferredHintImportTests
{
    private static CSharpModelWriter.Output write(ImportedEventModel model, bool perChapter = true)
        => CSharpModelWriter.Write(model, "Shelter", null, perChapter);

    private static ImportedEventModel shelter(params AggregateOverride[] overrides)
        => EmlangImport.ToCurated(EmlangReader.Read(AggregateInferenceTests.Shelter), "Shelter", "Shelter", overrides).Model;

    [Fact]
    public void each_guessed_stream_start_and_aggregate_is_marked_and_the_compiled_model_says_so()
    {
        var model = shelter();
        var output = write(model);
        var definitions = string.Join("\n", output.DefinitionFiles.Select(x => x.Content));

        definitions.ShouldContain(".StartsStream<Appointment>().Inferred()");
        definitions.ShouldContain(".Against<HomeCheck>().Inferred()");
        // The reason stays a comment: the marker carries none
        definitions.ShouldContain("// ⚠ inferred: starts the Appointment stream");

        CSharpModelWriterTests.compile(output).ShouldBeEmpty();
        var built = CSharpModelWriterTests.buildAll(output).SelectMany(x => x.Model.Slices).ToDictionary(x => x.Name);
        var mapped = ImportedModelMapper.ToDescriptor(model, output.Layout, output.Shapes).Slices.ToDictionary(x => x.Name);

        // The --url push carries exactly what the generated definition builds
        built.Keys.ShouldBe(mapped.Keys, ignoreOrder: true);
        foreach (var (name, slice) in built)
        {
            hints(slice).ShouldBe(hints(mapped[name]), ignoreOrder: true, name);
        }

        built.Values.ShouldContain(x => x.InferredHints.Any(h => h.Role == EventModelRole.StartsStream && h.Value == "Appointment"));
        built.Values.ShouldContain(x => x.InferredHints.Any(h => h.Role == EventModelRole.AggregateTypes));
        built.Values.SelectMany(x => x.InferredHintHotspots).ShouldAllBe(x => x.Origin == HotspotOrigin.InferredHint);
    }

    [Fact]
    public void a_hint_given_on_the_command_line_is_a_decision_and_carries_no_marker()
    {
        var guessed = shelter().Slices.Single(x => x.Name == "RequestHomeCheck");
        guessed.Inferred.ShouldNotBeEmpty();

        var model = shelter(AggregateOverride.Parse("RequestHomeCheck=HomeCheck"), AggregateOverride.ParseStartsStream("ProposeHomeCheckAppointment=Appointment"));
        var output = write(model);
        var volunteering = output.DefinitionFiles.Single(x => x.Path.EndsWith("VolunteeringModel.cs")).Content;

        statementOf(volunteering, "RequestHomeCheck").ShouldContain(".Against<HomeCheck>()");
        statementOf(volunteering, "RequestHomeCheck").ShouldNotContain(".Inferred()");
        var booking = output.DefinitionFiles.Single(x => x.Path.EndsWith("BookingModel.cs")).Content;
        statementOf(booking, "ProposeHomeCheckAppointment").ShouldContain(".StartsStream<Appointment>()");
        statementOf(booking, "ProposeHomeCheckAppointment").ShouldNotContain(".Inferred()");

        var mapped = ImportedModelMapper.ToDescriptor(model, output.Layout, output.Shapes).Slices;
        mapped.Single(x => x.Name == "RequestHomeCheck").InferredHints.ShouldBeEmpty();
        mapped.Single(x => x.Name == "ProposeHomeCheckAppointment").InferredHints.ShouldBeEmpty();
    }

    [Fact]
    public void a_hint_the_board_states_carries_no_marker()
    {
        var model = new ImportedEventModel
        {
            Model = "Shop",
            Slices =
            [
                new CuratedSlice { Name = "PlaceOrder", Pattern = "Command", Command = "PlaceOrder", StartsStream = "Order", Events = ["OrderPlaced"] },
                new CuratedSlice { Name = "CancelOrder", Pattern = "Command", Command = "CancelOrder", Aggregates = ["Order"], Events = ["OrderCancelled"] },
            ]
        };

        var output = write(model, perChapter: false);

        output.Definition.ShouldContain(".StartsStream<Order>()");
        output.Definition.ShouldContain(".Against<Order>()");
        output.Definition.ShouldNotContain(".Inferred()");
        CSharpModelWriterTests.compile(output).ShouldBeEmpty();
        CSharpModelWriterTests.build(output).Slices.ShouldAllBe(x => x.InferredHints.Count == 0);
    }

    [Fact]
    public void a_chapter_default_is_marked_only_when_every_slice_taking_it_was_a_guess()
    {
        CuratedSlice command(string name, bool inferred) => new()
        {
            Name = name, Pattern = "Command", Command = name, Chapter = "Ordering", Aggregates = ["Order"], Events = [name + "Done"],
            Inferred = inferred ? new Dictionary<string, string> { ["Order"] = "a guess" } : new Dictionary<string, string>()
        };

        // Three against Order: two guessed, one stated. A marked default would mark the stated one too, so the default
        // is unmarked and each guess says its own marked Against
        var mixed = new ImportedEventModel { Model = "Shop", Slices = [command("Pay", true), command("Ship", true), command("Refund", false)] };
        var output = write(mixed);
        var ordering = output.DefinitionFiles.Single().Content;

        ordering.ShouldContain("model.ForAggregate<Order>();");
        statementOf(ordering, "Pay").ShouldContain(".Against<Order>().Inferred()");
        statementOf(ordering, "Ship").ShouldContain(".Against<Order>().Inferred()");
        statementOf(ordering, "Refund").ShouldNotContain(".Against");

        CSharpModelWriterTests.compile(output).ShouldBeEmpty();
        var built = CSharpModelWriterTests.buildAll(output).SelectMany(x => x.Model.Slices).ToDictionary(x => x.Name);
        built["Pay"].IsInferred(EventModelRole.AggregateTypes).ShouldBeTrue();
        built["Refund"].InferredHints.ShouldBeEmpty();
        built["Refund"].AggregateTypes.Select(x => x.Name).ShouldBe(["Order"]);

        // All three guessed: one marked default, and no slice repeats it
        var guessed = new ImportedEventModel { Model = "Shop", Slices = [command("Pay", true), command("Ship", true), command("Refund", true)] };
        var all = write(guessed).DefinitionFiles.Single().Content;
        all.ShouldContain("model.ForAggregate<Order>().Inferred();");
        all.ShouldNotContain(".Against<Order>()");
        CSharpModelWriterTests.buildAll(write(guessed)).SelectMany(x => x.Model.Slices)
            .ShouldAllBe(x => x.InferredHints.Single().Role == EventModelRole.AggregateTypes);
    }

    private static IEnumerable<string> hints(EventModelSliceDescriptor slice)
        => slice.InferredHints.Select(x => $"{x.Role}:{x.Value}");

    /// <summary>The statement declaring <paramref name="slice"/> in a generated definition.</summary>
    private static string statementOf(string definition, string slice)
    {
        var start = new[] { $"model.Command<{slice}>()", $"(\"{slice}\")" }
            .Select(x => definition.IndexOf(x, StringComparison.Ordinal)).Where(x => x >= 0).DefaultIfEmpty(-1).First();
        start.ShouldBeGreaterThanOrEqualTo(0, $"{slice} is declared");
        return definition[start..definition.IndexOf(';', start)];
    }
}
