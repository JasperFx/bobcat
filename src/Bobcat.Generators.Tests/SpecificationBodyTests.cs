using JasperFx.Events.EventModeling;
using Shouldly;
using static Bobcat.Generators.Tests.ProjectedEventModelRoleTests;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#861: a projected specification's <b>body</b> — what it gives, does and expects — read off the same
/// role-stamped vocabulary the Event Model fold reads, and carried as JasperFx's <c>SpecificationBody</c>
/// (jasperfx#1300) on the spec manifest's binding and on the generated descriptor's specification, so a console
/// draws the real spec's steps beside its verdict.
/// </summary>
/// <remarks>
/// The vocabulary is a stand-in for WolverineFx.Bobcat's, declared in the test source: the role attributes the
/// fold already read, plus the two bobcat#861 adds for what no role can say — <c>[EventModelAct(ActKind.…)]</c> for
/// the act kinds and <c>[EventModelOutcome(OutcomeKind.…)]</c> for refusals, nothing emitted and boundaries.
/// </remarks>
public class SpecificationBodyTests
{
    internal const string Usings =
        """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Bobcat;
        using JasperFx.Events.EventModeling;
        using Bank;
        using Vocab;
        using Xunit;
        using static Bobcat.Specifications;

        """;

    internal const string Domain =
        """
        namespace Bank
        {
            public enum Tier { Standard, Gold }
            public record OpenAccount(Guid Id, string Owner);
            public record Deposit(Guid Id, decimal Amount);
            public record AccountOpened(Guid Id, string Owner);
            public record FundsDeposited(Guid Id, decimal Amount);
            public record DepositReceipt(Guid Id);
            public record Statement(Guid Id, Tier Tier);
            public record PaymentSettled(Guid Id, decimal Amount);
            public record SeatReserved(Guid Id);
            public record SeatReleased(Guid Id);
            public class Account { public Guid Id { get; set; } public string Owner { get; set; } = ""; }
            public class AccountSummary { public Guid Id { get; set; } public decimal Balance { get; set; } }
            public class ClientEnrolled { public Guid Id { get; set; } }
            public class Client { public Guid Id { get; set; } }
        }

        """;

    internal const string Vocabulary =
        """
        namespace Vocab
        {
            public abstract class ScenarioBase
            {
                [EventModelRole(SliceRole.Aggregate, nameof(TAggregate))]
                [EventModelRole(SliceRole.ArrangedEvent, nameof(events))]
                public Task GivenEvents<TAggregate>(Guid id, params object[] events) where TAggregate : class => Task.CompletedTask;

                [EventModelRole(SliceRole.Context, nameof(TContext))]
                [EventModelRole(SliceRole.ArrangedEvent, nameof(events))]
                public Task GivenContext<TContext>(Guid id, params object[] events) where TContext : class => Task.CompletedTask;

                [EventModelRole(SliceRole.Context, nameof(context))]
                public Task GivenContext(Type context, Guid id) => Task.CompletedTask;

                [EventModelRole(SliceRole.ArrangedReadModel, nameof(T))]
                public Task GivenReadModel<T>(object document) where T : class => Task.CompletedTask;

                [EventModelRole(SliceRole.Command, nameof(message))]
                public Task WhenReceived(object message) => Task.CompletedTask;

                [EventModelRole(SliceRole.Command, nameof(message))]
                [EventModelAct(ActKind.MessagePublished)]
                public Task WhenPublished(object message) => Task.CompletedTask;

                [EventModelRole(SliceRole.Command, nameof(command))]
                [EventModelTrigger(ActTrigger.Http, Route = nameof(route))]
                public Task WhenPosted(object command, string route) => Task.CompletedTask;

                [EventModelTrigger(ActTrigger.Http, Route = nameof(route), HttpMethod = "DELETE")]
                public Task WhenDeletedAt(string route, params object[] routeValues) => Task.CompletedTask;

                [EventModelRole(SliceRole.ReadModel, nameof(T))]
                [EventModelTrigger(ActTrigger.Http, Route = nameof(route), HttpMethod = "GET")]
                public Task WhenReading<T>(string route) where T : class => Task.CompletedTask;

                [EventModelAct]
                public Task WhenActing(string description, Func<Task> act) => Task.CompletedTask;

                [EventModelAct(ActKind.TimeAdvances, From = nameof(duration))]
                public Task WhenTimePasses(TimeSpan duration) => Task.CompletedTask;

                [EventModelAct(ActKind.ScheduledMessagesExecute)]
                public Task WhenScheduledMessagesAreExecuted() => Task.CompletedTask;

                [EventModelAct(ActKind.ForeignEventReceived, From = nameof(@event))]
                public Task WhenArrivesFromOutside(object @event) => Task.CompletedTask;

                [EventModelRole(SliceRole.Event, nameof(events))]
                public void ThenEvents(params Type[] events) { }

                [EventModelRole(SliceRole.Event, nameof(events))]
                public void ThenEvents(params object[] events) { }

                [EventModelRole(SliceRole.ReadModel, nameof(T))]
                public Task<T> ThenReadModel<T>(object id) where T : class => Task.FromResult<T>(null!);

                [EventModelRole(SliceRole.ReadModel, nameof(expected))]
                public Task ThenReadModel<T>(object id, Specified<T> expected) where T : class => Task.CompletedTask;

                [EventModelRole(SliceRole.Message, nameof(T))]
                public void ThenMessageSent<T>() { }

                [EventModelRole(SliceRole.Message, nameof(expected))]
                public void ThenMessageSent(object expected) { }

                [EventModelRole(SliceRole.Message, nameof(T))]
                [EventModelOutcome(OutcomeKind.MessageScheduled)]
                public void ThenMessageScheduled<T>() { }

                [EventModelOutcome(OutcomeKind.Refusal, nameof(reason), Mentioning = nameof(mentioning))]
                public void ThenRefusedWith(string reason, params object[] mentioning) { }

                [EventModelOutcome(OutcomeKind.ProblemDetailsRefusal, nameof(reason))]
                public void ThenRefusedWithProblem(string reason) { }

                [EventModelOutcome(OutcomeKind.NothingEmitted)]
                public void ThenNoEvents() { }

                [EventModelOutcome(OutcomeKind.BoundaryExpectation, nameof(query))]
                public void ThenTheConsistencyBoundaryIs(string query) { }

                [EventModelOutcome(OutcomeKind.WouldConflict, nameof(TEvent))]
                public void ThenAConcurrentEventWouldConflict<TEvent>() { }

                [EventModelOutcome(OutcomeKind.WouldNotConflict, nameof(@event))]
                public void ThenAConcurrentEventWouldNotConflict(object @event) { }
            }
        }

        """;

    // ---------------------------------------------------------------- givens, the act and its values

    [Fact]
    public void a_command_spec_gives_events_on_its_stream_receives_the_command_and_expects_events_and_messages()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceType = typeof(Deposit))]
                public async Task a_deposit_is_credited()
                {
                    var id = Guid.NewGuid();
                    await GivenEvents<Account>(id, new AccountOpened(id, "Ann"));
                    await WhenReceived(new Deposit(id, 10m));
                    ThenEvents(new FundsDeposited(id, 10m));
                    ThenMessageSent<DepositReceipt>();
                }
            }
            """);

        body.Status.ShouldBe(SpecificationStatus.Normal);
        var given = body.GivenEvents.ShouldHaveSingleItem();
        given.Event.ShouldBe("AccountOpened");
        given.Stream.ShouldBe("Account");
        // Only the constant reached the body: the id is a variable, so it is left out rather than guessed
        given.Values.ShouldBe(new Dictionary<string, string> { ["Owner"] = "Ann" });

        var act = body.Act.ShouldNotBeNull();
        act.Kind.ShouldBe(SpecificationActKind.MessageReceived);
        act.Subject.ShouldBe("Deposit");
        act.Values.ShouldBe(new Dictionary<string, string> { ["Amount"] = "10" });

        body.Outcomes.Count.ShouldBe(2);
        body.Outcomes[0].Kind.ShouldBe(SpecificationOutcomeKind.EventEmitted);
        body.Outcomes[0].Subject.ShouldBe("FundsDeposited");
        body.Outcomes[0].Values["Amount"].ShouldBe("10");
        body.Outcomes[1].Kind.ShouldBe(SpecificationOutcomeKind.MessageCaused);
        body.Outcomes[1].Subject.ShouldBe("DepositReceipt");
        body.Outcomes[1].Scheduled.ShouldBeFalse();
    }

    [Fact]
    public void the_manifest_binding_and_the_generated_descriptor_carry_the_same_body()
    {
        var outcome = GeneratorHarness.Run(Usings + Domain + Vocabulary +
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task a_deposit_is_credited()
                {
                    await GivenEvents<Account>(Guid.Empty, new AccountOpened(Guid.Empty, "Ann"));
                    await WhenReceived(new Deposit(Guid.Empty, 10m));
                    ThenEvents(typeof(FundsDeposited));
                }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();
        var assembly = load(outcome);

        var binding = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ShouldHaveSingleItem();
        var declared = GeneratedEventModel.For(assembly)!.Slices.ShouldHaveSingleItem().Specifications.ShouldHaveSingleItem();

        binding.Body.ShouldNotBeNull();
        declared.Body.ShouldNotBeNull();
        lines(binding.Body).ShouldBe(lines(declared.Body));
        lines(binding.Body).ShouldBe(["given AccountOpened { Owner: Ann } on Account", "when Deposit { Amount: 10 } received", "then FundsDeposited"]);
    }

    [Fact]
    public void specify_with_and_an_object_initializer_give_the_values_an_object_creation_does()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task a_summary_is_kept()
                {
                    await GivenReadModel<Account>(new Account { Owner = "Ann" });
                    await WhenReceived(Specify<Deposit>().With(x => x.Amount, 10m).With("Id", "a-1"));
                    await ThenReadModel<AccountSummary>(Guid.Empty, Specify<AccountSummary>().With(x => x.Balance, 10m));
                }
            }
            """);

        var context = body.Context.ShouldHaveSingleItem();
        context.ReadModel.ShouldBe("Account");
        context.Values.ShouldBe(new Dictionary<string, string> { ["Owner"] = "Ann" });

        body.Act!.Values.ShouldBe(new Dictionary<string, string> { ["Amount"] = "10", ["Id"] = "a-1" });

        var readModel = body.Outcomes.ShouldHaveSingleItem();
        readModel.Kind.ShouldBe(SpecificationOutcomeKind.ReadModel);
        readModel.Subject.ShouldBe("AccountSummary");
        readModel.Shape.ShouldBe(SpecificationReadModelShape.Partial);
        readModel.Match.ShouldBe(SpecificationMatchMode.Subset);
        readModel.Values.ShouldBe(new Dictionary<string, string> { ["Balance"] = "10" });
    }

    [Fact]
    public void a_read_model_asserted_without_values_is_the_single_document_and_an_enum_reads_by_name()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceName = "AccountSummary")]
                public async Task the_summary_shows()
                {
                    await GivenEvents<Account>(Guid.Empty, new AccountOpened(Guid.Empty, "Ann"), new Statement(Guid.Empty, Tier.Gold));
                    await ThenReadModel<AccountSummary>(Guid.Empty);
                }
            }
            """);

        body.GivenEvents.Count.ShouldBe(2);
        body.GivenEvents[1].Values.ShouldBe(new Dictionary<string, string> { ["Tier"] = "Gold" });
        body.Act.ShouldBeNull("a view spec has no act");
        body.Outcomes.ShouldHaveSingleItem().Shape.ShouldBe(SpecificationReadModelShape.Single);
    }

    [Fact]
    public void a_lookup_stream_is_context_and_an_arranging_command_is_not_on_the_body()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task an_account_is_opened_for_an_enrolled_client()
                {
                    await GivenContext<Client>(Guid.Empty, new ClientEnrolled());
                    await GivenContext(typeof(Client), Guid.Empty);
                    await WhenReceived(new OpenAccount(Guid.Empty, "Ann"));
                    await WhenReceived(new Deposit(Guid.Empty, 5m));
                    ThenEvents(typeof(FundsDeposited));
                }
            }
            """);

        // The arranged event sits on the context's stream; a context arranged with no events is a lookup
        body.GivenEvents.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.Event.ShouldBe("ClientEnrolled"),
            x => x.Stream.ShouldBe("Client"));
        body.Context.ShouldHaveSingleItem().ReadModel.ShouldBe("Client");

        // The LAST command is the act (bobcat#464); OpenAccount arranged state and has no slot on the body
        body.Act!.Subject.ShouldBe("Deposit");
        lines(body).ShouldNotContain(x => x.Contains("OpenAccount"));
    }

    // ---------------------------------------------------------------- every act kind

    [Fact]
    public void an_http_act_is_an_http_request_with_its_verb_route_and_body()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task a_deposit_is_posted()
                {
                    await WhenPosted(new Deposit(Guid.Empty, 10m), "/accounts/deposit");
                    ThenEvents(typeof(FundsDeposited));
                }
            }
            """);

        var act = body.Act.ShouldNotBeNull();
        act.Kind.ShouldBe(SpecificationActKind.HttpRequest);
        act.Method.ShouldBe("POST");
        act.Route.ShouldBe("/accounts/deposit");
        act.Subject.ShouldBe("Deposit");
        act.Values.ShouldBe(new Dictionary<string, string> { ["Amount"] = "10" });
    }

    [Fact]
    public void a_body_less_http_write_is_an_http_request_naming_no_subject()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceName = "DELETE /accounts/{id}")]
                public async Task an_account_is_closed()
                {
                    await WhenDeletedAt("/accounts/{id}", Guid.Empty);
                    ThenNoEvents();
                }
            }
            """);

        var act = body.Act.ShouldNotBeNull();
        act.Kind.ShouldBe(SpecificationActKind.HttpRequest);
        act.Method.ShouldBe("DELETE");
        act.Route.ShouldBe("/accounts/{id}");
        act.Subject.ShouldBeNull();
        body.Outcomes.ShouldHaveSingleItem().Kind.ShouldBe(SpecificationOutcomeKind.NothingEmitted);
    }

    [Fact]
    public void an_anonymous_http_body_names_no_subject_but_keeps_its_constants()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceName = "Deposits")]
                public async Task a_deposit_is_posted_anonymously()
                {
                    await WhenPosted(new { Amount = 10m, Memo = "rent" }, "/accounts/deposit");
                    ThenEvents(typeof(FundsDeposited));
                }
            }
            """);

        var act = body.Act.ShouldNotBeNull();
        act.Kind.ShouldBe(SpecificationActKind.HttpRequest);
        act.Subject.ShouldBeNull();
        act.Values.ShouldBe(new Dictionary<string, string> { ["Amount"] = "10", ["Memo"] = "rent" });
    }

    [Fact]
    public void a_read_act_is_a_read_model_queried()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceName = "GET /summaries")]
                public async Task the_summaries_are_read()
                {
                    await WhenReceived(new OpenAccount(Guid.Empty, "Ann"));
                    await WhenReading<AccountSummary>("/summaries");
                }
            }
            """);

        var act = body.Act.ShouldNotBeNull();
        act.Kind.ShouldBe(SpecificationActKind.ReadModelQueried);
        act.Subject.ShouldBe("AccountSummary");
    }

    [Fact]
    public void the_declared_act_kinds_are_published_time_advances_scheduled_messages_and_a_foreign_event()
    {
        var bodies = bodiesOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceName = "Deposits")]
                public async Task published() => await WhenPublished(new Deposit(Guid.Empty, 10m));

                [Fact, BobcatSlice(SliceName = "Deposits")]
                public async Task time_passes()
                {
                    await WhenTimePasses(TimeSpan.FromDays(3));
                    ThenMessageScheduled<DepositReceipt>();
                }

                [Fact, BobcatSlice(SliceName = "Deposits")]
                public async Task scheduled_messages_run()
                {
                    await WhenScheduledMessagesAreExecuted();
                    ThenMessageSent(new DepositReceipt(Guid.Empty));
                }

                [Fact, BobcatSlice(SliceName = "Settlements")]
                public async Task a_settlement_arrives()
                {
                    await WhenArrivesFromOutside(new PaymentSettled(Guid.Empty, 25m));
                    ThenEvents(typeof(FundsDeposited));
                }
            }
            """);

        var published = bodies["Accounts/published"].Act.ShouldNotBeNull();
        published.Kind.ShouldBe(SpecificationActKind.MessagePublished);
        published.Subject.ShouldBe("Deposit");
        published.Values["Amount"].ShouldBe("10");

        var time = bodies["Accounts/time passes"];
        time.Act!.Kind.ShouldBe(SpecificationActKind.TimeAdvances);
        // A span is never a constant, so the step reads as the test wrote it
        time.Act.By.ShouldBe("TimeSpan.FromDays(3)");
        time.Outcomes.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.MessageCaused),
            x => x.Subject.ShouldBe("DepositReceipt"),
            x => x.Scheduled.ShouldBeTrue());

        var scheduled = bodies["Accounts/scheduled messages run"];
        scheduled.Act!.Kind.ShouldBe(SpecificationActKind.ScheduledMessagesExecute);
        scheduled.Act.Subject.ShouldBeNull();
        scheduled.Outcomes.ShouldHaveSingleItem().Scheduled.ShouldBeFalse();

        var foreign = bodies["Accounts/a settlement arrives"].Act.ShouldNotBeNull();
        foreign.Kind.ShouldBe(SpecificationActKind.ForeignEventReceived);
        foreign.Subject.ShouldBe("PaymentSettled");
        foreign.Values["Amount"].ShouldBe("25");
    }

    [Fact]
    public void an_act_stating_nothing_of_its_kind_leaves_the_act_unsaid()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceName = "Sweep")]
                public async Task the_sweep_runs()
                {
                    await WhenActing("the sweep runs", () => Task.CompletedTask);
                    ThenEvents(typeof(FundsDeposited));
                }
            }
            """);

        // A wrong act is believed where a missing one is noticed
        body.Act.ShouldBeNull();
        body.Outcomes.ShouldHaveSingleItem().Subject.ShouldBe("FundsDeposited");
    }

    // ---------------------------------------------------------------- the outcome kinds no role names

    [Fact]
    public void a_refusal_carries_its_reason_kind_and_the_constants_it_mentions()
    {
        var bodies = bodiesOf(
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task an_overdraft_is_refused()
                {
                    var id = Guid.NewGuid();
                    await WhenReceived(new Deposit(id, -5m));
                    ThenRefusedWith("Amount must be positive", -5m, id);
                }

                [Fact]
                public async Task an_overdraft_is_refused_over_http()
                {
                    await WhenPosted(new Deposit(Guid.Empty, -5m), "/accounts/deposit");
                    ThenRefusedWithProblem("Amount must be positive");
                }
            }
            """);

        var refusal = bodies["Accounts/an overdraft is refused"].Outcomes.ShouldHaveSingleItem();
        refusal.Kind.ShouldBe(SpecificationOutcomeKind.Refusal);
        refusal.Reason.ShouldBe("Amount must be positive");
        refusal.RefusalKind.ShouldBe(SpecificationRefusalKind.Refused);
        // The variable among the mentioned values is left out
        refusal.Mentioned.ShouldBe(["-5"]);
        bodies["Accounts/an overdraft is refused"].Refuses.ShouldBeTrue();

        bodies["Accounts/an overdraft is refused over http"].Outcomes.ShouldHaveSingleItem()
            .RefusalKind.ShouldBe(SpecificationRefusalKind.ProblemDetails);
    }

    [Fact]
    public void a_boundary_expectation_folds_the_events_that_would_and_would_not_conflict()
    {
        var body = bodyOf(
            """
            [BobcatFeature("Seating")]
            public class seating : ScenarioBase
            {
                [Fact]
                public async Task a_seat_is_reserved()
                {
                    await WhenReceived(new Deposit(Guid.Empty, 1m));
                    ThenTheConsistencyBoundaryIs("seat s-1");
                    ThenAConcurrentEventWouldConflict<SeatReserved>();
                    ThenAConcurrentEventWouldNotConflict(new SeatReleased(Guid.Empty));
                }
            }
            """);

        var boundary = body.Outcomes.ShouldHaveSingleItem();
        boundary.Kind.ShouldBe(SpecificationOutcomeKind.BoundaryExpectation);
        boundary.Query.ShouldBe("seat s-1");
        boundary.Conflicting.ShouldBe(["SeatReserved"]);
        boundary.NotConflicting.ShouldBe(["SeatReleased"]);
    }

    // ---------------------------------------------------------------- status and absence

    [Fact]
    public void a_pending_spec_has_a_pending_body_on_its_binding()
    {
        var outcome = GeneratorHarness.Run(Usings + Domain + Vocabulary + SpecAttribute +
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [BobcatSpec(typeof(Deposit), Pending = true)]
                public void a_deposit_is_credited() { }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();

        var binding = JasperFx.Events.EventModeling.SpecificationManifest.In(load(outcome)).ShouldHaveSingleItem();
        binding.Body.ShouldNotBeNull().Status.ShouldBe(SpecificationStatus.Pending);
        binding.Body.IsEmpty.ShouldBeTrue("pending is the only thing the body says");
    }

    [Fact]
    public void a_spec_stating_nothing_a_body_could_carry_has_no_body()
    {
        var outcome = GeneratorHarness.Run(Usings + Domain + Vocabulary +
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatSlice(SliceName = "Deposits")]
                public void nothing_stated() { }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();

        JasperFx.Events.EventModeling.SpecificationManifest.In(load(outcome)).ShouldHaveSingleItem().Body.ShouldBeNull();
    }

    [Fact]
    public void the_outcome_attribute_makes_a_method_vocabulary_for_the_preview()
    {
        var outcome = GeneratorHarness.Run(Usings + Domain + Vocabulary +
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task refused()
                {
                    await WhenReceived(new Deposit(Guid.Empty, -5m));
                    ThenRefusedWith("Amount must be positive");
                }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();

        // bobcat#625: a method stating something to the Event Model is a vocabulary call the preview shows
        outcome.GeneratedSource("DeclaredSteps").ShouldContain("refused with");
    }

    // ---------------------------------------------------------------- the rung the body lands on

    [Fact]
    public void the_specified_body_from_the_manifest_replaces_a_declared_one_on_merge()
    {
        var outcome = GeneratorHarness.Run(Usings + Domain + Vocabulary +
            """
            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task a_deposit_is_credited()
                {
                    await GivenEvents<Account>(Guid.Empty, new AccountOpened(Guid.Empty, "Ann"));
                    await WhenReceived(new Deposit(Guid.Empty, 10m));
                    ThenEvents(typeof(FundsDeposited));
                }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();
        var manifest = JasperFx.Events.EventModeling.SpecificationManifest.In(load(outcome));

        // The Declared rung: what an import wrote from the board, naming the same identity with a sketchier body
        var declared = new EventModelDescriptor("Bank", new[]
        {
            new EventModelSliceDescriptor("Deposit", null, null, new JasperFx.Descriptors.TypeDescriptor("Deposit", "Bank.Deposit", "SpecProject"), null,
                Array.Empty<JasperFx.Descriptors.TypeDescriptor>(), Array.Empty<JasperFx.Descriptors.TypeDescriptor>(), Array.Empty<JasperFx.Descriptors.TypeDescriptor>())
            {
                Pattern = SlicePattern.Command,
                Specifications = new[]
                {
                    new SpecificationDescriptor("Accounts/a deposit is credited")
                    {
                        Body = new SpecificationBody { Act = SpecificationActDescriptor.MessageReceived("Deposit") }
                    }
                }
            }
        });

        // jasperfx#995 / #1300: the manifest joins by command type on the Specified rung, and its body wins the list
        var linked = EventModelSpecifications.Link(declared, manifest);
        var specification = linked.Slices.Single().Specifications.ShouldHaveSingleItem();
        specification.Body.ShouldNotBeNull();
        lines(specification.Body).ShouldBe(["given AccountOpened { Owner: Ann } on Account", "when Deposit { Amount: 10 } received", "then FundsDeposited"]);
    }

    // ---------------------------------------------------------------- helpers

    private static SpecificationBody bodyOf(string specs)
        => bodiesOf(specs).Values.ShouldHaveSingleItem();

    private static IReadOnlyDictionary<string, SpecificationBody> bodiesOf(string specs)
    {
        var outcome = GeneratorHarness.Run(Usings + Domain + Vocabulary + specs);
        outcome.CompilationErrors.ShouldBeEmpty();
        var assembly = load(outcome);

        var bindings = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ToDictionary(x => x.Identity, x => x.Body!);
        bindings.Values.ShouldAllBe(x => x != null);

        // The generated descriptor says the same of every specification it carries
        var described = GeneratedEventModel.For(assembly)!.Slices.SelectMany(x => x.Specifications).ToDictionary(x => x.Identity, x => x.Body);
        foreach (var (identity, body) in described) lines(body!).ShouldBe(lines(bindings[identity]), $"the descriptor's body for {identity} differs from the manifest's");

        return bindings;
    }

    /// <summary>The body as given/when/then lines, through JasperFx's own one-line forms.</summary>
    internal static string[] lines(SpecificationBody body)
        => body.GivenEvents.Select(x => "given " + x)
            .Concat(body.Context.Select(x => "given " + x))
            .Concat(body.Act is null ? [] : ["when " + body.Act])
            .Concat(body.Outcomes.Select(x => "then " + x))
            .ToArray();

    // Bobcat.Xunit's attribute, as far as these compilations need: the generator matches it by name
    private const string SpecAttribute =
        """
        namespace Vocab
        {
            public class BobcatSpecAttribute : FactAttribute
            {
                public BobcatSpecAttribute() { }
                public BobcatSpecAttribute(Type slice) { }
                public string? SliceName { get; set; }
                public bool Pending { get; set; }
            }
        }

        """;
}
