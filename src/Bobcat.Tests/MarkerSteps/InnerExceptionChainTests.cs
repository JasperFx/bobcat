using System.Text.Json;
using Bobcat;
using Bobcat.Engine;
using Bobcat.Monitoring;
using Bobcat.Rendering;
using Shouldly;

namespace Bobcat.Tests.MarkerSteps;

/// <summary>
/// bobcat#962. A step that fails with an exception wrapping another carries the inner-exception chain: in its rendered
/// error, in the results file and on the wire.
/// </summary>
/// <remarks>
/// Found by the Wolverine 7.2 release rehearsal: Marten's <c>ApplyEventException</c> ("Failure to apply event #1")
/// wraps the <c>NotImplementedException: TODO: CartItems.Apply(ItemAdded)</c> a scaffolded view throws, and the inner
/// one — the line that says what to write — reached neither the step nor the results JSON.
/// </remarks>
public class InnerExceptionChainTests : IDisposable
{
    private const string Feature = "Inner exception chain";

    private readonly RecordingSink _sink = new();

    public void Dispose()
    {
        DeclaredSteps.Remove($"{Feature}/Scenario");
        PlannedSteps.Remove($"{Feature}/Scenario");
    }

    private static Exception wrapped()
        => new InvalidOperationException("Failure to apply event #1",
            new NotImplementedException("TODO: CartItems.Apply(ItemAdded)"));

    [Fact]
    public void an_error_renders_with_its_inner_exceptions()
    {
        var failure = SpecFailureRenderers.Render(SpecFailureContext.From(wrapped()));

        failure.Kind.ShouldBe(SpecFailureKind.Error);
        failure.Message.ShouldBe(
            $"Failure to apply event #1{Environment.NewLine} ---> NotImplementedException: TODO: CartItems.Apply(ItemAdded)");
    }

    [Fact]
    public void every_level_of_the_chain_is_named()
    {
        var exception = new InvalidOperationException("outer",
            new ApplicationException("middle", new NotImplementedException("innermost")));

        var message = InnerExceptions.Append(exception.Message, exception);

        message.ShouldContain(" ---> ApplicationException: middle");
        message.ShouldContain(" ---> NotImplementedException: innermost");
        message.IndexOf("middle", StringComparison.Ordinal).ShouldBeLessThan(message.IndexOf("innermost", StringComparison.Ordinal));
    }

    [Fact]
    public void every_inner_exception_of_an_aggregate_is_named()
    {
        var exception = new AggregateException("several failed",
            new TimeoutException("the first"), new NotImplementedException("the second"));

        var message = InnerExceptions.Append("several failed", exception);

        message.ShouldContain(" ---> TimeoutException: the first");
        message.ShouldContain(" ---> NotImplementedException: the second");
    }

    [Fact]
    public void an_inner_message_the_outer_one_already_quotes_is_said_once()
    {
        // A wrapper that copies its inner message into its own, as an HTTP 500's body carries the server's exception
        var exception = new InvalidOperationException("POST /api/add-item answered 500: TODO: AddItem",
            new NotImplementedException("TODO: AddItem"));

        InnerExceptions.Append(exception.Message, exception).ShouldBe("POST /api/add-item answered 500: TODO: AddItem");
    }

    [Fact]
    public void an_exception_with_no_inner_one_is_unchanged()
    {
        SpecFailureRenderers.Render(SpecFailureContext.From(new InvalidOperationException("the naming service is down")))
            .Message.ShouldBe("the naming service is down");
    }

    [Fact]
    public void an_assertion_failure_names_no_inner_exceptions()
    {
        // A wrong is a wrong: its message already says everything, and nothing about it was thrown
        var failure = SpecFailureRenderers.Render(new SpecFailureContext("SomeHouseLibraryAssertionException",
            "expected 7 but was 6", Exception: new Exception("expected 7 but was 6", new Exception("noise"))));

        failure.Message.ShouldBe("expected 7 but was 6");
    }

    [Fact]
    public void the_step_and_the_results_file_carry_the_inner_exception()
    {
        SpecRender render;
        using (var recording = ScenarioRecorder.Begin(Feature, "Scenario", null, Guid.NewGuid()))
        {
            var step = ScenarioRecorder.Step("Then", "the CartItems view matches");
            ((IStepHandle)step).Fail(wrapped());
            step.Dispose();

            render = SpecRender.FromRecording(recording);
        }

        var rendered = render.Steps.Single();
        rendered.ExceptionType.ShouldBe("InvalidOperationException");
        rendered.ErrorMessage.ShouldNotBeNull().ShouldContain("NotImplementedException: TODO: CartItems.Apply(ItemAdded)");

        using var json = JsonDocument.Parse(JsonRenderer.RenderScenario(render));
        var error = findStepError(json.RootElement);
        error.ShouldNotBeNull().ShouldContain(" ---> NotImplementedException: TODO: CartItems.Apply(ItemAdded)");
    }

    [Fact]
    public void the_wire_carries_the_inner_exception()
    {
        using (ScenarioRecorder.Begin(Feature, "Scenario", _sink, Guid.NewGuid()))
        {
            var step = ScenarioRecorder.Step("Then", "the CartItems view matches");
            ((IStepHandle)step).Fail(wrapped());
            step.Dispose();
        }

        var finished = _sink.Events.OfType<StepFinished>().ShouldHaveSingleItem();
        finished.ErrorMessage.ShouldNotBeNull().ShouldContain(" ---> NotImplementedException: TODO: CartItems.Apply(ItemAdded)");
        finished.ExceptionType.ShouldBe("InvalidOperationException");
    }

    /// <remarks>Local, like its siblings in the other wire tests: a shared fake is one more thing a test has to agree with.</remarks>
    private sealed class RecordingSink : IMonitorEventSink
    {
        private readonly List<MonitorEvent> _events = new();

        public void Post(MonitorEvent @event)
        {
            lock (_events) _events.Add(@event);
        }

        public IReadOnlyList<MonitorEvent> Events
        {
            get { lock (_events) return _events.ToArray(); }
        }
    }

    // The first step's "error" anywhere in the scenario's JSON, whatever wraps it
    private static string? findStepError(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                {
                    foreach (var step in steps.EnumerateArray())
                    {
                        if (step.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                            return error.GetString();
                    }
                }

                foreach (var property in element.EnumerateObject())
                {
                    if (findStepError(property.Value) is { } found) return found;
                }

                return null;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (findStepError(item) is { } found) return found;
                }

                return null;

            default:
                return null;
        }
    }
}
