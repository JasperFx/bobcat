using Bobcat.Review;
using Shouldly;
using Spectre.Console;

namespace Bobcat.Tests.Review;

/// <summary>bobcat#987: specifications that start from the same Given, drawn as branches under it.</summary>
public class SpecReviewTreeTests
{
    private static SpecReviewStep step(string kind, string text, int depth = 0) => new() { Keyword = kind, Kind = kind, Text = text, Depth = depth };

    private static SpecReviewSpec spec(string scenario, params SpecReviewStep[] steps)
        => new() { Id = "Orders/" + scenario, Feature = "Orders", Scenario = scenario, Steps = [.. steps] };

    private static readonly SpecReviewStep[] paid = [step("Given", "an order with 2 lines"), step("Given", "the order is paid")];

    private static readonly SpecReviewSpec[] orders =
    [
        spec("cancelling refunds", [.. paid, step("When", "the customer cancels"), step("Then", "a refund is issued")]),
        spec("an empty cart", step("When", "the cart is submitted"), step("Then", "it is refused")),
        spec("shipping one line", [.. paid, step("When", "1 line ships"), step("Then", "the order is partially shipped")])
    ];

    private static string render(bool tree, params SpecReviewSpec[] specs)
    {
        var writer = new StringWriter { NewLine = "\n" };
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(writer),

            // Without this Spectre turns ANSI back on when it sees GITHUB_ACTIONS
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false }
        });
        console.Profile.Width = 100;
        console.Profile.Capabilities.Unicode = true;

        SpecReviewText.Render(console, new SpecReviewDocument { Specs = [.. specs] }, null, tree);
        return string.Join("\n", writer.ToString().ReplaceLineEndings("\n").Split('\n').Select(x => x.TrimEnd())).Trim('\n');
    }

    [Fact]
    public void the_shared_given_is_shown_once_with_each_specification_under_it()
        => render(tree: true, orders).ShouldBe("""
            Feature: Orders
              Given an order with 2 lines
              Given the order is paid
              ├── ○ cancelling refunds
              │       When  the customer cancels
              │       Then  a refund is issued
              └── ○ shipping one line
                      When  1 line ships
                      Then  the order is partially shipped
              ○ an empty cart
                  When  the cart is submitted
                  Then  it is refused
            """.ReplaceLineEndings("\n"));

    [Fact]
    public void long_text_descriptions_and_named_examples_keep_their_place_in_the_tree()
    {
        SpecReviewStep[] letter = [step("Given", "a letter\nDear Ada,\nHello")];
        var described = spec("sending", [.. letter, step("When", "it is sent")]);
        described.Description = "Costs a stamp";
        described.Examples = ["(to: Ada)"];
        described.ExampleTables = ["By post"];

        render(tree: true, described, spec("burning", [.. letter, step("When", "it is burnt")])).ShouldBe("""
            Feature: Orders
              Given a letter
                    Dear Ada,
                    Hello
              ├── ○ sending
              │       Costs a stamp
              │       examples: By post
              │         example (to: Ada)
              │       When  it is sent
              └── ○ burning
                      When  it is burnt
            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void without_the_flag_every_specification_states_its_own_given()
        => render(tree: false, orders).ShouldBe("""
            Feature: Orders
              ○ cancelling refunds
                  Given an order with 2 lines
                  Given the order is paid
                  When  the customer cancels
                  Then  a refund is issued
              ○ an empty cart
                  When  the cart is submitted
                  Then  it is refused
              ○ shipping one line
                  Given an order with 2 lines
                  Given the order is paid
                  When  1 line ships
                  Then  the order is partially shipped
            """.ReplaceLineEndings("\n"));

    [Fact]
    public void a_further_given_some_of_them_share_is_a_branch_of_its_own()
    {
        var held = step("Given", "the payment is on hold");
        var tree = SpecReviewTree.Of(
        [
            spec("a", [.. paid, held, step("When", "a")]),
            spec("b", [.. paid, held, step("When", "b")]),
            spec("c", [.. paid, step("When", "c")])
        ]).ShouldHaveSingleItem();

        tree.Shared.Select(x => x.Text).ShouldBe(["an order with 2 lines", "the order is paid"]);
        tree.Branches[0].Shared.ShouldHaveSingleItem().Text.ShouldBe("the payment is on hold");
        tree.Branches[0].Branches.Select(x => x.Spec!.Scenario).ShouldBe(["a", "b"]);
        tree.Branches[1].Spec!.Scenario.ShouldBe("c");
        tree.Branches[1].Steps.ShouldHaveSingleItem().Text.ShouldBe("c");
    }

    [Fact]
    public void a_specification_that_is_nothing_but_the_shared_given_keeps_its_branch()
    {
        var tree = SpecReviewTree.Of([spec("a", paid), spec("b", [.. paid, step("When", "b")])]).ShouldHaveSingleItem();
        tree.Branches[0].Spec!.Scenario.ShouldBe("a");
        tree.Branches[0].Steps.ShouldBeEmpty();
    }

    [Fact]
    public void a_given_is_the_same_only_with_the_same_values_its_grid_and_the_steps_under_it()
    {
        SpecReviewStep grid(string cell) => new() { Kind = "Given", Text = "the prices", Grid = new SpecReviewGrid { Columns = ["price"], Rows = [[cell]] } };
        SpecReviewStep written() => new() { Kind = "Given", Text = "a total of total", Unreadable = ["total"] };

        SpecReviewTree.Of([spec("a", step("Given", "2 lines")), spec("b", step("Given", "3 lines"))]).Count.ShouldBe(2);
        SpecReviewTree.Of([spec("a", grid("1")), spec("b", grid("2"))]).Count.ShouldBe(2);
        SpecReviewTree.Of([spec("a", grid("1")), spec("b", grid("1"))]).Count.ShouldBe(1);
        SpecReviewTree.Of([spec("a", step("Given", "x"), step("Given", "1", 1)), spec("b", step("Given", "x"), step("Given", "2", 1))]).Count.ShouldBe(2);

        // Words that leave an argument out read alike over different ones
        SpecReviewStep unstated(string? value) => new() { Kind = "Given", Text = "these events", Unstated = [new SpecReviewArgument { Name = "events", Value = value }] };
        SpecReviewTree.Of([spec("a", unstated("Proposed, Confirmed")), spec("b", unstated("Proposed, Cancelled"))]).Count.ShouldBe(2);
        SpecReviewTree.Of([spec("a", unstated("Proposed")), spec("b", unstated("Proposed"))]).Count.ShouldBe(1);
        SpecReviewTree.Of([spec("a", unstated(null)), spec("b", unstated(null))]).Count.ShouldBe(2);

        // The same expression in two tests may be two values
        SpecReviewTree.Of([spec("a", written()), spec("b", written())]).Count.ShouldBe(2);
        SpecReviewTree.Of([spec("a", step("When", "x")), spec("b", step("When", "x"))]).Count.ShouldBe(2);
    }
}
