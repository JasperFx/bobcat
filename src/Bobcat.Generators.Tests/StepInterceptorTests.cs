using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// Issue #110: a call to a <c>[BobcatStep]</c> helper is intercepted, so the step reports itself
/// while the test that calls it is not edited.
/// </summary>
/// <remarks>
/// Written against the generated source rather than the parser, because the value of this feature
/// is entirely in what it emits: an interceptor that does not match its target is a compile error
/// in the consumer's build, and a step whose text lost its argument is silently useless.
/// </remarks>
public class StepInterceptorTests
{
    private const string Source =
        """
        using System.Threading.Tasks;
        using Bobcat;

        namespace Specs;

        public abstract class ContextBase
        {
            [BobcatStep("the events are published", Keyword = "Given")]
            internal Task PublishSingleThreaded() => Task.CompletedTask;

            [BobcatStep("the events are published on {threads} threads", Keyword = "Given")]
            internal Task PublishMultiThreaded(int threads) => Task.CompletedTask;

            internal Task NotAStep() => Task.CompletedTask;
        }

        [BobcatFeature("Rebuilding")]
        public class rebuilding_specs : ContextBase
        {
            public async Task a_test()
            {
                await PublishSingleThreaded();
                await PublishMultiThreaded(3);
                await NotAStep();
            }
        }
        """;

    private static string Generated() =>
        GeneratorHarness.Run(Source).GeneratedSource("BobcatStepInterceptors");

    [Fact]
    public void every_decorated_call_gets_an_interceptor()
    {
        var code = Generated();

        // Two decorated calls, and the undecorated one contributes nothing. Counting the
        // APPLICATIONS, not the string — the emitted file also declares the attribute itself.
        var applications = code.Split("[global::System.Runtime.CompilerServices.InterceptsLocationAttribute(").Length - 1;
        applications.ShouldBe(2);
        code.ShouldNotContain("NotAStep");
    }

    [Fact]
    public void the_step_text_binds_arguments_from_the_call_site()
    {
        // The whole point of a template: without binding, the step reads "on {threads} threads" and
        // says less than the code it replaced. It binds at RUN time now, even for a literal — the
        // template travels with the value beside it and the recorder renders them together. See
        // every_value_is_bound_at_run_time_so_it_leaves_a_span.
        var code = Generated();

        code.ShouldContain("""the events are published on {threads} threads""");
        code.ShouldContain("""new global::Bobcat.StepArgument[] { new("threads", threads) }""");
    }

    [Fact]
    public void the_receiver_is_the_declaring_type_and_the_interceptor_is_an_extension()
    {
        // Both are requirements of the interceptor feature rather than choices: naming the calling
        // class is a signature mismatch, and a non-extension static method is rejected outright.
        // Getting either wrong fails in the CONSUMER's build, which is why it is pinned here.
        var code = Generated();

        code.ShouldContain("this global::Specs.ContextBase __bobcatReceiver");
        code.ShouldContain("file static class BobcatStepInterceptors");
    }

    [Fact]
    public void an_async_step_ends_when_the_helper_does()
    {
        // Tracked rather than awaited, so the duration is the helper's work and the caller's
        // execution shape is unchanged.
        Generated().ShouldContain("MarkerStepRuntime.Track(__bobcatReceiver.PublishSingleThreaded()");
    }

    [Fact]
    public void the_emitted_namespace_is_the_constant_a_project_opts_into()
    {
        // Interceptors are enabled per namespace, so this string is a public contract: it is the
        // one line a consuming csproj adds, and it must not vary by assembly.
        Generated().ShouldContain("namespace Bobcat.Generated");
    }

    [Fact]
    public void nothing_is_emitted_when_no_step_is_called()
    {
        var outcome = GeneratorHarness.Run(
            """
            namespace Specs;
            public class ordinary { public void a_test() { } }
            """);

        Should.Throw<InvalidOperationException>(() => outcome.GeneratedSource("BobcatStepInterceptors"));
    }

    /// <summary>
    /// Issue #304 — a decorated call reports WHICH marker comment it ran under, decided here at
    /// compile time from the call site's line, because that is the only place the two facts (a
    /// comment that the compiler erases, a call site an interceptor is generated for) are both
    /// exact.
    /// </summary>
    private const string MarkedSource =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;

        namespace Specs;

        // Declared here rather than referenced: the generator matches a test method on the
        // attribute's NAME so it needs no runner reference, and neither should this fixture.
        [AttributeUsage(AttributeTargets.Method)]
        public sealed class FactAttribute : Attribute;

        public abstract class ContextBase
        {
            [BobcatStep("the events are published", Keyword = "Given")]
            internal Task Publish() => Task.CompletedTask;

            [BobcatStep("the daemon starts", Keyword = "When")]
            internal Task StartDaemon() => Task.CompletedTask;

            [BobcatStep("the aggregates match", Keyword = "Then")]
            internal Task CheckAggregates() => Task.CompletedTask;
        }

        [BobcatFeature("Async daemon")]
        public class daemon_specs : ContextBase
        {
            [Fact]
            public async Task the_projection_catches_up()
            {
                await Publish();

                // Given the events are published
                await Publish();

                // When the projection daemon is running
                await StartDaemon();

                // Then every expected aggregate matches
                await CheckAggregates();
            }

            private async Task a_helper_that_is_not_a_test()
            {
                // Given something that is not this test's narrative
                await Publish();
            }
        }
        """;

    /// <summary>
    /// The third argument of each emitted <c>ScenarioRecorder.Step(...)</c> call, in source order.
    /// Read positionally rather than as "the last argument", because since issue #339 a call may
    /// carry the runtime arguments after the index.
    /// </summary>
    private static string[] declaredIndexArguments(string code)
        => code.Split('\n')
            .Where(line => line.Contains("ScenarioRecorder.Step("))
            .Select(line => line.Substring(line.IndexOf("Step(", StringComparison.Ordinal) + 5)
                .Split(',')[2].Trim().TrimEnd(';', ')').Trim())
            .ToArray();

    [Fact]
    public void a_call_reports_the_marker_comment_it_runs_under()
    {
        // Four calls in source order: one above every comment, then one under each of the three.
        // The first is -1 rather than 0 — a call before the narrative starts is under nothing, and
        // rounding it into the first step would put work under a sentence that had not been
        // written yet.
        var arguments = declaredIndexArguments(GeneratorHarness.Run(MarkedSource).GeneratedSource("BobcatStepInterceptors"));

        arguments.ShouldBe(["-1", "0", "1", "2", "-1"]);
    }

    [Fact]
    public void a_call_from_a_method_that_is_not_a_test_is_under_no_narrative()
    {
        // The last entry above. A comment in a helper method looks exactly like a marker comment,
        // but the steps in scope belong to whichever TEST is running, not to the helper — so the
        // honest answer is "nothing", and the runtime bounds-checks the index anyway.
        declaredIndexArguments(GeneratorHarness.Run(MarkedSource).GeneratedSource("BobcatStepInterceptors"))
            .Last().ShouldBe("-1");
    }

    // --- bobcat#682: a keyworded helper of another keyword ends the comment's region ---

    private const string RegionSource =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;

        namespace Specs;

        [AttributeUsage(AttributeTargets.Method)]
        public sealed class FactAttribute : Attribute;

        public abstract class ContextBase
        {
            [BobcatStep("the events are published", Keyword = "Given")]
            internal Task Publish() => Task.CompletedTask;

            [BobcatStep("the daemon starts", Keyword = "When")]
            internal Task StartDaemon() => Task.CompletedTask;

            [BobcatStep("the aggregates match", Keyword = "Then")]
            internal Task CheckAggregates() => Task.CompletedTask;

            [BobcatStep("the clock ticks")]
            internal Task Tick() => Task.CompletedTask;
        }

        [BobcatFeature("Regions")]
        public class region_specs : ContextBase
        {
            [Fact]
            public async Task a_given_comment_does_not_swallow_the_when_after_it()
            {
                // Given the AppHost is running
                await Publish();
                await Tick();
                await StartDaemon();
                await Tick();
                await CheckAggregates();

                // When the daemon is asked
                // And it is asked again
                await StartDaemon();

                // * a bulleted step claims no keyword
                await CheckAggregates();
            }
        }
        """;

    [Fact]
    public void a_keyworded_helper_of_another_keyword_ends_the_comments_region()
    {
        // The same-keyword helper and the keywordless one stay under the Given; the [When] helper ends the
        // region, so it and everything after it render on their own. An And carries the When before it, and a
        // bulleted comment claims no keyword, so neither region is ended.
        declaredIndexArguments(GeneratorHarness.Run(RegionSource).GeneratedSource("BobcatStepInterceptors"))
            .ShouldBe(["0", "0", "-1", "-1", "-1", "2", "3"]);
    }

    // --- Issue #339: an argument that is not a literal binds from its runtime VALUE ---

    /// <summary>
    /// The store-vocabulary shape, which is where the literal-only substitution failed: a type,
    /// a minted id and a constructed command object, and not one literal among them.
    /// </summary>
    private const string StoreVocabulary =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;

        namespace Specs;

        public record ConfirmAppointment(Guid Id);
        public class Appointment;
        public class AppointmentConfirmed;

        public abstract class StoreContext
        {
            [BobcatStep("{aggregate} \"{id}\" has already recorded these events", Keyword = "Given")]
            internal Task GivenEvents(Type aggregate, Guid id) => Task.CompletedTask;

            [BobcatStep("{command} is posted to \"{route}\"", Keyword = "When")]
            internal Task WhenPosted(object command, string route) => Task.CompletedTask;

            [BobcatStep("{event} is emitted", Keyword = "Then")]
            internal Task ThenEmitted(Type @event) => Task.CompletedTask;

            [BobcatStep("the response is {status}", Keyword = "Then")]
            internal Task ThenResponseIs(int status) => Task.CompletedTask;
        }

        [BobcatFeature("Booking appointments")]
        public class booking_specs : StoreContext
        {
            public async Task a_test()
            {
                var id = Guid.NewGuid();

                await GivenEvents(typeof(Appointment), id);
                await WhenPosted(new ConfirmAppointment(id), "/api/scheduling/confirmappointment");
                await ThenEmitted(typeof(AppointmentConfirmed));
                await ThenResponseIs(400);
            }
        }
        """;

    [Fact]
    public void a_placeholder_no_literal_can_fill_is_handed_to_the_recorder_as_a_value()
    {
        var code = GeneratorHarness.Run(StoreVocabulary).GeneratedSource("BobcatStepInterceptors");

        // The template survives as written — substitution has moved to execution time, where the
        // value exists — and the ARGUMENTS now travel with it.
        // Raw string literals: the expected text contains the same \" escapes the generated
        // file does, and doubling them here would only hide what is being asserted.
        //
        // The two ordinals are the declared-comment index and the PLANNED index, both -1 here:
        // `a_test` carries no runner attribute, so it is not a test method, so it has neither a
        // narrative to sit under nor a plan to be part of.
        code.ShouldContain(
            """Step("Given", "{aggregate} \"{id}\" has already recorded these events", -1, -1, new global::Bobcat.StepArgument[] { new("aggregate", aggregate), new("id", id) })""");

        code.ShouldContain(
            """Step("Then", "{event} is emitted", -1, -1, new global::Bobcat.StepArgument[] { new("event", @event) })""");
    }

    [Fact]
    public void every_value_is_bound_at_run_time_so_it_leaves_a_span()
    {
        var code = GeneratorHarness.Run(StoreVocabulary).GeneratedSource("BobcatStepInterceptors");

        // A literal used to be substituted at compile time, which was cheaper and left the call
        // allocating nothing. It is deferred now, and the reason is rendering: a value substituted
        // into the text leaves no SPAN behind, and a span is how a renderer knows where in the
        // sentence a value sits — which is where a comparison's verdict is drawn.
        //
        // With the shortcut in place, whether a cell rendered inside its sentence or on a line
        // underneath came down to whether the caller wrote a positional literal or a named argument.
        // That is not a distinction any reader could be expected to see, and it was visible in the
        // samples: `SumAndProduct(5, 6, sum: 11, ...)` rendered inline while
        // `TheValueShouldBe(6)` did not.
        code.ShouldContain(
            """Step("Then", "the response is {status}", -1, -1, new global::Bobcat.StepArgument[] { new("status", status) });""");
    }

    [Fact]
    public void a_step_mixing_a_literal_and_a_constructed_value_defers_both()
    {
        // Once the measured half-bound case: the route bound at compile time because it is a
        // literal, and `{command}` did not because the argument is `new ConfirmAppointment(id)`.
        // Both are deferred now, so both leave a span and the sentence can carry a verdict on
        // either — and the rendered text is unchanged, because the recorder substitutes the same
        // strings in one pass.
        var code = GeneratorHarness.Run(StoreVocabulary).GeneratedSource("BobcatStepInterceptors");

        code.ShouldContain("""{command} is posted to""");
        code.ShouldContain("""new("command", command)""");
        code.ShouldContain("""new("route", route)""");
    }

    [Fact]
    public void a_placeholder_naming_no_parameter_is_reported_rather_than_left_on_the_canvas()
    {
        // Since #339 a surviving placeholder can only mean the name is wrong — the one case
        // nothing can ever fill. It used to look identical to the 73 that were simply deferred.
        var outcome = GeneratorHarness.Run(
            """
            using System.Threading.Tasks;
            using Bobcat;

            namespace Specs;

            public abstract class ContextBase
            {
                [BobcatStep("the events are published on {thread} threads", Keyword = "Given")]
                internal Task PublishMultiThreaded(int threads) => Task.CompletedTask;
            }

            [BobcatFeature("Rebuilding")]
            public class rebuilding_specs : ContextBase
            {
                public async Task a_test() => await PublishMultiThreaded(3);
            }
            """);

        var diagnostic = outcome.WithId("BOBCAT027").ShouldHaveSingleItem();
        diagnostic.Severity.ShouldBe(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning);
        diagnostic.GetMessage().ShouldContain("{thread}");
        diagnostic.GetMessage().ShouldContain("it takes threads");
    }

    [Fact]
    public void a_template_whose_placeholders_all_bind_reports_nothing()
    {
        GeneratorHarness.Run(StoreVocabulary).WithId("BOBCAT027").ShouldBeEmpty();
        GeneratorHarness.Run(Source).WithId("BOBCAT027").ShouldBeEmpty();
    }

    [Fact]
    public void an_unmarked_test_class_still_emits_interceptors_with_no_attribution()
    {
        // The original Source has no [Fact] and no comments: every call reports -1, and the step
        // still records itself. Attribution is additive to a feature that works without it.
        declaredIndexArguments(Generated()).ShouldAllBe(x => x == "-1");
    }

    [Fact]
    public void a_void_helper_is_invoked_rather_than_returned()
    {
        // `return receiver.M();` is CS0127 on a void helper — in the CONSUMER's build, in a file
        // they cannot open. It survived to 0.19.0 because every check here read the generated TEXT
        // and no project in the repository compiled an interceptor until #304's end-to-end test.
        const string source =
            """
            using Bobcat;

            namespace Specs;

            public class steps
            {
                [BobcatStep("the cache is cleared")]
                internal void ClearCache() { }

                public void a_test() => ClearCache();
            }
            """;

        var code = GeneratorHarness.Run(source).GeneratedSource("BobcatStepInterceptors");

        code.ShouldContain("                __bobcatReceiver.ClearCache();");
        code.ShouldNotContain("return __bobcatReceiver.ClearCache();");
    }

    [Theory]
    [InlineData("[Then(\"the saga hears that {step} failed\")]", "Task", "Task.CompletedTask")]
    [InlineData("[Then(\"the saga hears that {step} failed\")]", "void", "{ }")]
    [InlineData("[Check(\"the saga heard that {step} failed\")]", "bool", "true")]
    [InlineData("[BobcatStep(\"the saga hears that {step} failed\")]", "Task<bool>", "Task.FromResult(true)")]
    public void a_parameter_may_have_any_name_the_interceptor_also_uses(string attribute, string returns, string body)
    {
        // bobcat#842: the interceptor declared its own `step` local beside the forwarded parameters, so a step
        // method with a parameter called `step` was CS0136 in the consumer's generated file. Its receiver and
        // its catch variable were the same trap for a parameter called `receiver` or `e`.
        var implementation = body.StartsWith('{') ? body : $"=> {body};";
        var source =
            $$"""
              using System;
              using System.Threading.Tasks;
              using Bobcat;

              namespace Specs;

              public class saga_steps
              {
                  {{attribute}}
                  public {{returns}} ThenTheSagaHeard(Guid orderId, string step, string receiver = "r", string e = "e") {{implementation}}

                  public async Task a_test()
                  {
                      {{(returns.StartsWith("Task") ? "await " : "")}}ThenTheSagaHeard(Guid.NewGuid(), "payment");
                  }
              }
              """;

        var outcome = GeneratorHarness.Run(source);

        outcome.GeneratedSource("BobcatStepInterceptors").ShouldContain("__bobcatStep");
        outcome.CompilationErrors.ShouldBeEmpty();
    }

    [Fact]
    public void a_generic_step_is_called_with_its_type_arguments()
    {
        // TAggregate appears in no parameter, so a call without explicit type arguments cannot infer
        // it: CS0411 in the consumer's generated file.
        const string source =
            """
            using System;
            using System.Threading.Tasks;
            using Bobcat;

            namespace Specs;

            public class Account;

            public class steps
            {
                [Given("{key} has already recorded {events}")]
                public Task GivenEventsFor<TAggregate>(string key, params object[] events) => Task.CompletedTask;

                [Then("{key} has {expected}")]
                public Task ThenValue<TAggregate, TValue>(string key, Func<TAggregate, TValue> read, TValue expected) => Task.CompletedTask;

                public async Task a_test()
                {
                    await GivenEventsFor<Account>("a", new object());
                    await ThenValue<Account, int>("a", x => 1, 1);
                }
            }
            """;

        var outcome = GeneratorHarness.Run(source);

        outcome.CompilationErrors.ShouldBeEmpty();
        var code = outcome.GeneratedSource("BobcatStepInterceptors");
        code.ShouldContain("__bobcatReceiver.GivenEventsFor<global::Specs.Account>(key, events)");
        code.ShouldContain("__bobcatReceiver.ThenValue<global::Specs.Account, int>(key, read, expected)");
    }
}
