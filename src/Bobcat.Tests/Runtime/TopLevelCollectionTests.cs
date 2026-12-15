using Bobcat;
using Bobcat.Engine;
using Bobcat.Runtime;
using Shouldly;
using static Bobcat.Specifications;

namespace Bobcat.Tests.Runtime;

/// <summary>
/// bobcat#960: a collection is the object matched, not a member of one — <c>ThenMatches(rooms,
/// Expect.InAnyOrder(…))</c> over a query that answers a list. The collection forms already worked on a
/// member; at the top level the expectation was read as an object of type <c>ExpectedItems</c>, so no list
/// was ever "the expected type" and a set verification reported it MISSING beside an EXTRA list.
/// </summary>
public class TopLevelCollectionTests
{
    public record Room(string Number, int Beds);

    public record Floor(string Name, List<List<string>> Wings);

    private static readonly List<Room> TheRooms = [new("101", 1), new("102", 2)];

    [Fact]
    public void a_collection_matches_its_items_in_any_order()
    {
        PartialMatching.Matches(TheRooms, Expect.InAnyOrder(new Room("102", 2), new Room("101", 1))).ShouldBeTrue();
    }

    [Fact]
    public void a_collection_matches_its_items_in_order_only_when_they_are_in_order()
    {
        PartialMatching.Matches(TheRooms, Expect.Exactly(new Room("101", 1), new Room("102", 2))).ShouldBeTrue();
        PartialMatching.Matches(TheRooms, Expect.Exactly(new Room("102", 2), new Room("101", 1))).ShouldBeFalse();
    }

    [Fact]
    public void a_collection_with_a_different_item_does_not_match()
    {
        PartialMatching.Matches(TheRooms, Expect.InAnyOrder(new Room("101", 1), new Room("103", 2))).ShouldBeFalse();
        PartialMatching.Matches(TheRooms, Expect.InAnyOrder(new Room("101", 1))).ShouldBeFalse();
    }

    [Fact]
    public void the_items_may_be_partial_objects()
    {
        PartialMatching.Matches(TheRooms, Expect.InAnyOrder(
            Specify<Room>().With(x => x.Number, "102"),
            Specify<Room>().With(x => x.Number, "101"))).ShouldBeTrue();
    }

    [Fact]
    public void a_bare_collection_of_another_kind_makes_the_same_claim()
    {
        // A List<T> and a T[] were already the same claim for a collection member
        PartialMatching.Matches(TheRooms, new[] { new Room("102", 2), new Room("101", 1) }).ShouldBeTrue();
        PartialMatching.Matches(TheRooms, Expect.Value(new[] { new Room("102", 2), new Room("101", 1) })).ShouldBeTrue();
    }

    [Fact]
    public void something_that_is_not_a_collection_is_not_what_a_collection_expectation_is_about()
    {
        PartialMatching.IsExpectedType(new Room("101", 1), Expect.InAnyOrder(new Room("101", 1))).ShouldBeFalse();
        PartialMatching.IsExpectedType("101", Expect.InAnyOrder('1', '0', '1')).ShouldBeFalse();
        PartialMatching.IsExpectedType(TheRooms, Expect.NoItems()).ShouldBeTrue();
    }

    [Fact]
    public void verified_as_the_one_object_a_step_matches_a_collection_holds()
    {
        // What a ThenMatches step does with its subject: a set verification of one
        var run = ObjectSetVerification.Verify([TheRooms],
            [Expect.InAnyOrder(new Room("102", 2), new Room("101", 1))], "rooms", SetMode.AnyOrder);

        run.Succeeded.ShouldBeTrue(string.Join(", ", ObjectSetVerification.Problems(run, "rooms")));
        run.Cells.Single(x => x.Name == "rooms").Expected.ShouldBe("collection");
    }

    [Fact]
    public void verified_as_the_one_object_a_wrong_item_is_named_rather_than_the_whole_collection_missing()
    {
        var run = ObjectSetVerification.Verify([TheRooms],
            [Expect.InAnyOrder(new Room("101", 1), new Room("102", 3))], "rooms", SetMode.AnyOrder);

        run.Succeeded.ShouldBeFalse();
        run.Cells.ShouldNotContain(x => x.Name == "missing-row" || x.Name == "extra-row");

        var values = run.Cells.Single(x => x.Name == ObjectSetVerification.ValuesColumn);
        values.Status.ShouldBe(ResultStatus.failed);
        values.Expected.ShouldContain("Beds: 3");
        values.Actual.ShouldContain("Beds: 2");
    }

    [Fact]
    public void a_collection_of_collections_matches_item_by_item()
    {
        var floor = new Floor("1", [["a", "b"], ["c"]]);

        PartialMatching.Differences(floor, Specify<Floor>().With(x => x.Wings,
            Expect.InAnyOrder(Expect.InAnyOrder("c"), Expect.InAnyOrder("b", "a")))).ShouldBeEmpty();

        PartialMatching.Differences(floor, Specify<Floor>().With(x => x.Wings,
            Expect.InAnyOrder(Expect.InAnyOrder("c"), Expect.InAnyOrder("b", "z")))).ShouldNotBeEmpty();
    }
}
