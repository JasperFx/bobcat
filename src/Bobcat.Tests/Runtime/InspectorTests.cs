using Bobcat;
using Bobcat.Engine;
using Bobcat.Runtime;
using Shouldly;
using static Bobcat.Specifications;

namespace Bobcat.Tests.Runtime;

/// <summary>
/// bobcat#992: Kotest's inspectors, <c>Expect.ForAll</c>, <c>ForExactly</c>, <c>ForAtLeast</c> and
/// <c>ForNone</c>. Each reports every element that broke it, not only the first.
/// </summary>
public class InspectorTests
{
    public record Line(string Sku, int Quantity);

    public record Order(string Id, List<Line> Lines);

    private static readonly Order TheOrder = new("O-1",
    [
        new Line("ABC", 2), new Line("DEF", 0), new Line("GHI", 5), new Line("JKL", 0)
    ]);

    private static IReadOnlyList<ValueDifference> differences(object expected)
        => PartialMatching.Differences(TheOrder, expected);

    [Fact]
    public void for_all_holds_when_every_element_satisfies_it()
    {
        differences(Specify<Order>().With(x => x.Lines, Expect.ForAll<Line>(l => l.Sku.Length == 3)))
            .ShouldBeEmpty();
    }

    [Fact]
    public void for_all_names_every_element_that_broke_it()
    {
        var found = differences(Specify<Order>().With(x => x.Lines, Expect.ForAll<Line>(l => l.Quantity > 0)));

        found.Select(x => x.Path).ShouldBe(["Lines", "Lines[1]", "Lines[3]"]);
        found[0].Expected.ShouldBe("every item satisfies l => l.Quantity > 0");
        found[0].Actual.ShouldBe("2 of 4 matched, not all");
        found[1].Actual!.ToString().ShouldContain("DEF");
        found[1].Note.ShouldBe("FAILED: was false");
    }

    [Fact]
    public void an_assertion_inspector_carries_each_elements_own_message()
    {
        var found = differences(Specify<Order>().With(x => x.Lines,
            Expect.ForAll<Line>(l => l.Quantity.ShouldBeGreaterThan(0))));

        found.Count.ShouldBe(3);
        found[0].Expected.ShouldBe("every item satisfies l => l.Quantity.ShouldBeGreaterThan(0)");

        // Shouldly's own first line names the subject it read off the inspector's line; the path names the element
        found.Skip(1).Select(x => x.Note).ShouldBe(
            ["FAILED: should be greater than 0 but was 0", "FAILED: should be greater than 0 but was 0"]);
    }

    [Fact]
    public void for_exactly_says_how_many_matched_and_which_did_not_when_short()
    {
        var found = differences(Specify<Order>().With(x => x.Lines, Expect.ForExactly<Line>(3, l => l.Quantity > 0)));

        found[0].Path.ShouldBe("Lines");
        found[0].Actual.ShouldBe("2 of 4 matched, not exactly 3");
        found.Skip(1).Select(x => x.Path).ShouldBe(["Lines[1]", "Lines[3]"]);
    }

    [Fact]
    public void for_exactly_names_the_elements_that_matched_when_too_many_did()
    {
        var found = differences(Specify<Order>().With(x => x.Lines, Expect.ForExactly<Line>(1, l => l.Quantity > 0)));

        found[0].Actual.ShouldBe("2 of 4 matched, not exactly 1");
        found.Skip(1).Select(x => (x.Path, x.Note))
            .ShouldBe([("Lines[0]", "MATCHED: l => l.Quantity > 0"), ("Lines[2]", "MATCHED: l => l.Quantity > 0")]);
    }

    [Fact]
    public void for_exactly_holds_on_the_count()
    {
        differences(Specify<Order>().With(x => x.Lines, Expect.ForExactly<Line>(2, l => l.Quantity > 0)))
            .ShouldBeEmpty();
    }

    [Fact]
    public void for_at_least_holds_at_or_above_the_count()
    {
        differences(Specify<Order>().With(x => x.Lines, Expect.ForAtLeast<Line>(2, l => l.Quantity > 0))).ShouldBeEmpty();

        var found = differences(Specify<Order>().With(x => x.Lines, Expect.ForAtLeast<Line>(3, l => l.Quantity > 0)));
        found[0].Actual.ShouldBe("2 of 4 matched, not at least 3");
        found.Skip(1).Select(x => x.Path).ShouldBe(["Lines[1]", "Lines[3]"]);
    }

    [Fact]
    public void for_none_names_every_element_that_matched()
    {
        differences(Specify<Order>().With(x => x.Lines, Expect.ForNone<Line>(l => l.Quantity > 10))).ShouldBeEmpty();

        var found = differences(Specify<Order>().With(x => x.Lines, Expect.ForNone<Line>(l => l.Quantity == 0)));
        found.Skip(1).Select(x => (x.Path, x.Note))
            .ShouldBe([("Lines[1]", "MATCHED: l => l.Quantity == 0"), ("Lines[3]", "MATCHED: l => l.Quantity == 0")]);
        found[0].Expected.ShouldBe("no item satisfies l => l.Quantity == 0");
    }

    [Fact]
    public void an_inspector_works_on_a_collection_compared_on_its_own()
    {
        PartialMatching.Matches(TheOrder.Lines, Expect.ForAtLeast<Line>(1, l => l.Sku == "GHI")).ShouldBeTrue();
        PartialMatching.Matches(TheOrder.Lines, Expect.ForAll<Line>(l => l.Quantity > 0)).ShouldBeFalse();
    }

    [Fact]
    public void an_element_of_another_type_fails_the_inspector()
    {
        var found = PartialMatching.Differences(new List<object> { new Line("A", 1), "a string" },
            Expect.ForAll<Line>(l => l.Quantity > 0));

        found.Last().Note.ShouldBe("FAILED: a String, not a Line");
    }

    [Fact]
    public void something_that_is_not_a_collection_says_so()
    {
        var found = PartialMatching.Differences(new Order("O-2", null!),
            Specify<Order>().With(x => x.Lines, Expect.ForAll<Line>(l => l.Quantity > 0)));

        var difference = found.ShouldHaveSingleItem();
        difference.Path.ShouldBe("Lines");
        difference.Note.ShouldBe("Expected a collection");
    }

    [Fact]
    public void an_exception_that_is_not_an_assertion_is_not_swallowed()
    {
        Should.Throw<InvalidOperationException>(() => differences(Specify<Order>().With(x => x.Lines,
            Expect.ForAll<Line>(l => throw new InvalidOperationException("boom")))));
    }

    [Fact]
    public void an_inspector_is_not_something_to_build()
    {
        Should.Throw<SpecCriticalException>(() =>
            Specify<Order>().With(x => x.Lines, Expect.ForAll<Line>(l => l.Quantity > 0)).Build());
    }

    [Fact]
    public void a_negative_count_is_a_spec_defect()
    {
        Should.Throw<SpecCriticalException>(() => Expect.ForAtLeast<Line>(-1, l => true));
    }
}
