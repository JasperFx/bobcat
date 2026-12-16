using System.Reflection;
using Shouldly;

namespace Bobcat.Tests.Review;

#region step-text-vocabulary
/// <summary>
/// A vocabulary that records its own sentence as it runs, the way WolverineFx.Bobcat's does, declaring how
/// each call reads when a specification is reviewed without running it.
/// </summary>
public abstract class OrderVocabulary
{
    [StepText("{TAggregate} {id} has already recorded {events}")]
    public Task GivenEvents<TAggregate>(Guid id, params object[] events)
    {
        using var step = ScenarioRecorder.Step("Given", $"{typeof(TAggregate).Name} {id} has already recorded …");
        return Task.CompletedTask;
    }

    [StepText("{command} is posted to \"{route}\"")]
    public Task WhenPosted(object command, string route) => Task.CompletedTask;

    // A method whose name opens with no keyword says which one it is
    [StepText("the order is refused because \"{reason}\"", Keyword = "Then")]
    public void Refused(string reason) { }
}
#endregion

public class StepTextSampleTests
{
    [Fact]
    public void the_attribute_carries_its_template_and_keyword()
    {
        var refused = typeof(OrderVocabulary).GetMethod(nameof(OrderVocabulary.Refused))!.GetCustomAttribute<StepTextAttribute>()!;
        refused.Template.ShouldBe("the order is refused because \"{reason}\"");
        refused.Keyword.ShouldBe("Then");

        typeof(OrderVocabulary).GetMethod(nameof(OrderVocabulary.WhenPosted))!.GetCustomAttribute<StepTextAttribute>()!.Keyword.ShouldBeNull();
    }
}
