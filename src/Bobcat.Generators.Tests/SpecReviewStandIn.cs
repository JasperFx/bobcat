using Microsoft.CodeAnalysis;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#967: WolverineFx.Bobcat's vocabulary as a referenced assembly, shaped as the real one is
/// (<c>WolverineSpec : CritterStackSpec</c>), with <c>[StepText]</c> declared on some members and not on
/// others, so the review reads both a declared template and a method with none.
/// </summary>
internal static class SpecReviewStandIn
{
    private const string Source =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;

        namespace Bobcat.CritterStack
        {
            public abstract class CritterStackSpec
            {
                [EventModelRole(SliceRole.Aggregate, nameof(TAggregate))]
                [EventModelRole(SliceRole.ArrangedEvent, nameof(events))]
                [StepText("{TAggregate} {id} has already recorded {events}")]
                public Task GivenEvents<TAggregate>(Guid id, params object[] events) where TAggregate : class => Task.CompletedTask;

                [EventModelRole(SliceRole.Context, nameof(TContext))]
                [EventModelRole(SliceRole.ArrangedEvent, nameof(events))]
                [StepText("{TContext} {id} has already recorded {events}")]
                public Task GivenContext<TContext>(Guid id, params object[] events) where TContext : class => Task.CompletedTask;

                [StepText("{events} are emitted")]
                public void ThenEvents(params object[] events) { }

                [StepText("no events are emitted")]
                public void ThenNoEvents() { }

                // No declared text: rendered from its name and its arguments
                public Task ThenSingleReadModel<T>(object expected) => Task.CompletedTask;

                public void ThenStreamIsStarted<T>(Guid id) { }
            }
        }

        namespace Wolverine.Bobcat
        {
            public abstract class WolverineSpec : global::Bobcat.CritterStack.CritterStackSpec
            {
                [EventModelRole(SliceRole.Command, nameof(command))]
                [StepText("{command} is received")]
                public Task WhenReceived(object command) => Task.CompletedTask;

                [StepText("refused with \"{reason}\"")]
                public void ThenRefusedWith(string reason) { }
            }

            public abstract class WolverineHttpSpec : WolverineSpec
            {
                [EventModelRole(SliceRole.Command, nameof(command))]
                [EventModelTrigger(ActTrigger.Http, HttpMethod = "POST", Route = nameof(route))]
                [StepText("{command} is posted to \"{route}\"")]
                public Task WhenPosted(object command, string route) => Task.CompletedTask;

                [EventModelTrigger(ActTrigger.Http, HttpMethod = "GET", Route = nameof(route))]
                [EventModelRole(SliceRole.ReadModel, nameof(T))]
                [StepText("{T} is read from \"{route}\"")]
                public Task<T> WhenReading<T>(string route, params object[] arguments) => Task.FromResult<T>(default!);

                [StepText("the response matches {expected}")]
                public void ThenMatches<T>(T response, object expected) { }
            }
        }
        """;

    private static readonly Lazy<MetadataReference> reference = new(() =>
        MetadataReference.CreateFromImage(GeneratorHarness.CompileLibrary("WolverineFx.Bobcat.ReviewStandIn", Source)));

    public static MetadataReference Reference => reference.Value;
}
