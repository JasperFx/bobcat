using Bobcat;
using Bobcat.Engine;
using Shouldly;

namespace Bobcat.Projected.Acceptance.Tests;

#region static-step-helpers

public sealed record Store(string Name, int Orders)
{
    public override string ToString() => Name;
}

internal static class StoreSteps
{
    [Given("a store named {name} with {orders} orders")]
    public static Store AStore(string name, int orders) => new(name, orders);

    [Check("{store} holds {count} orders")]
    public static bool Holds(this Store store, int count) => store.Orders == count;
}

#endregion

/// <summary>
/// Static, extension and <c>out</c> step helpers in a real compilation: that this file builds at all is
/// half the test, because each of them used to fail it in the generated interceptors.
/// </summary>
[BobcatFeature("Static step helpers")]
public class StaticStepHelperTests
{
    [When("an order is placed by {customer}")]
    internal static void OrderPlaced(string customer, out int id) => id = 7;

    [Fact]
    public void each_one_records_its_step()
    {
        var id = 0;
        var (recording, _) = Projected.Run("static helpers", () =>
        {
            var store = StoreSteps.AStore("main", 3);
            OrderPlaced("Ann", out id);
            store.Holds(3);
            StoreSteps.Holds(store, 3);
        });

        id.ShouldBe(7);
        recording.Steps.Select(x => $"{x.Keyword} {x.Text}").ShouldBe([
            "Given a store named main with 3 orders",
            "When an order is placed by Ann",
            "Then main holds 3 orders",
            "And main holds 3 orders"
        ]);
    }

    [Fact]
    public void a_wrong_answer_lands_on_the_step()
    {
        using var recording = ScenarioRecorder.Begin("Projected Acceptance", "a wrong answer", null, Guid.NewGuid());
        new Store("main", 3).Holds(4);

        recording.Steps.ShouldHaveSingleItem().Status.ShouldBe(ResultStatus.failed);
    }
}
