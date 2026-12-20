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

#region step-text-forms
/// <summary>bobcat#971: a template that agrees with its arguments, counts them, and leaves out a clause with nothing to say.</summary>
public abstract class ReminderVocabulary
{
    // "ReminderSent is emitted", "ReminderSent, ReminderSent are emitted"
    [StepText("{events} {events:plural(is,are)} emitted")]
    public void ThenEvents(params object[] events) { }

    // "there is an Appointment", "there is a Booking"
    [StepText("there is {TAggregate:a}")]
    public void ThenAggregate<TAggregate>() { }

    // "Reminder is sent" with no destination, "Reminder is sent to rabbitmq://queue/reminders" with one
    [StepText("{message} is sent{destination?: to {destination}}")]
    public void ThenMessageSent(object message, string? destination = null) { }

    // "Reminder is scheduled now", "Reminder is scheduled 3 days later"
    [StepText("{message} is scheduled {delay?:{delay} later|now}")]
    public void ThenMessageScheduled(object message, TimeSpan? delay = null) { }

    // "the handler ran once", "the handler ran 3 times"
    [StepText("the handler ran {count:times}")]
    public void ThenHandled(int count) { }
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
