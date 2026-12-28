using Bobcat.Xunit.Samples.Grammars;
using Shouldly;

namespace Bobcat.Xunit.Samples.Specs;

/// <summary>
/// bobcat#992: Shouldly's <c>ShouldSatisfyAllConditions</c>, projected as one step with a sub-step per condition.
/// Every condition runs, and each one that disagrees is red under its own line.
/// </summary>
[BobcatFeature("Satisfying all conditions"), BobcatScenario]
public class ConditionSpecs
{
    private readonly OrderGrammar _orders = new();

    // #region satisfy-all-conditions
    [Fact]
    public void the_order_satisfies_all_of_its_conditions()
    {
        var order = _orders.TheOrder;

        order.ShouldSatisfyAllConditions(
            () => order.Total.ShouldBe(30.004m),
            () => order.ShipTo.City.ShouldBe("Austin"),
            () => order.Lines.Count.ShouldBe(2));

        // The Action<T> overload: each condition is handed the order, and reads with its name
        order.ShouldSatisfyAllConditions(
            o => o.Id.ShouldBe("O-1"),
            o => o.Headers.ShouldContainKey("auth"));
    }
    // #endregion satisfy-all-conditions

    // #region satisfy-all-conditions-disagree
    [Fact]
    public void every_condition_runs_and_each_failure_is_its_own_line()
    {
        var order = _orders.TheOrder;

        order.ShouldSatisfyAllConditions(
            () => order.Total.ShouldBe(25m),
            () => order.ShipTo.City.ShouldBe("Austin"),
            () => order.Lines.Count.ShouldBe(3));
    }
    // #endregion satisfy-all-conditions-disagree
}
