using System.Reflection;
using JasperFx.Events.EventModeling;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>bobcat#449: each [BobcatFeature] test and the command or slice it exercises, as JasperFx bindings.</summary>
public class SpecificationManifestTests
{
    /// <summary>The fixture, for <see cref="SpecificationManifestBodyTests"/>'s no-roles case.</summary>
    internal const string SpecsForBodies = Specs;

    private const string Specs =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;
        using Xunit;
        using static Bobcat.Specifications;

        namespace Shelter.VolunteeringAndHomeChecks
        {
            public record SubmitVolunteerApplication(Guid Id);
            public record ReviewVolunteerApplication(Guid Id);
            public record ConfirmAppointment(Guid AppointmentId);
            public class VolunteerApplicationsQueue { public Guid Id { get; set; } }
        }

        namespace Shelter.Specs
        {
            using Shelter.VolunteeringAndHomeChecks;

            public abstract class SpecBase
            {
                protected Task WhenReceived(object message) => Task.CompletedTask;
            }

            [BobcatFeature("ReviewVolunteerApplication")]
            public class review_volunteer_application : SpecBase
            {
                [Fact]
                public async Task volunteer_application_reviewed()
                {
                    await WhenReceived(Specify<ReviewVolunteerApplication>().With(x => x.Id, Guid.Empty));
                }

                [Fact]
                public async Task reviewed_from_a_new_record()
                {
                    await WhenReceived(new ReviewVolunteerApplication(Guid.Empty));
                }

                [Fact]
                public async Task reviewed_after_arranging_by_command()
                {
                    await WhenReceived(new SubmitVolunteerApplication(Guid.Empty));
                    await WhenReceived(Specify<ReviewVolunteerApplication>());
                }

                public void not_a_test() { }
            }

            [BobcatFeature("VolunteerApplicationsQueue")]
            [BobcatSlice(SliceType = typeof(VolunteerApplicationsQueue), Domain = "Volunteering")]
            public class volunteer_applications_queue_feature : SpecBase
            {
                [Fact]
                public async Task volunteer_applications_queue() { await Task.CompletedTask; }

                [Fact]
                [BobcatSlice(SliceName = "ConfirmAppointment")]
                public async Task rebound_to_another_slice()
                {
                    await WhenReceived(Specify<ConfirmAppointment>());
                }
            }

            // No [BobcatFeature]: not a Bobcat specification, so not in the manifest
            public class plain_tests : SpecBase
            {
                [Fact]
                public async Task ignored() => await WhenReceived(new ConfirmAppointment(Guid.Empty));
            }
        }
        """;

    private static Assembly specAssembly()
    {
        var outcome = GeneratorHarness.Run(Specs);
        outcome.CompilationErrors.ShouldBeEmpty();

        using var stream = new MemoryStream();
        var emitted = outcome.Compilation.Emit(stream);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));

        return Assembly.Load(stream.ToArray());
    }

    private static IReadOnlyList<SpecificationBindingDescriptor> bindings() => JasperFx.Events.EventModeling.SpecificationManifest.In(specAssembly());

    [Fact]
    public void the_manifest_is_marked_with_jasperfxs_attribute()
    {
        // bobcat#528: JasperFx's attribute, so describe-event-model --specs reads it without Bobcat
        var assembly = specAssembly();

        assembly.GetCustomAttribute<JasperFx.Events.EventModeling.SpecificationManifestAttribute>().ShouldNotBeNull();
        assembly.GetCustomAttributesData().ShouldNotContain(x => x.AttributeType.FullName == "Bobcat.SpecificationManifestAttribute");
        JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).Count.ShouldBe(5);
    }

    [Fact]
    public void a_test_binds_by_the_command_its_when_step_sends()
    {
        var all = bindings();

        var specified = all.Single(x => x.Identity == "ReviewVolunteerApplication/volunteer application reviewed");
        specified.CommandType!.FullName.ShouldBe("Shelter.VolunteeringAndHomeChecks.ReviewVolunteerApplication");
        specified.SliceName.ShouldBeNull();

        // new T(...) names the command as well as Specify<T>() does
        all.Single(x => x.Identity == "ReviewVolunteerApplication/reviewed from a new record")
            .CommandType!.Name.ShouldBe("ReviewVolunteerApplication");
    }

    [Fact]
    public void the_last_when_step_is_the_act_and_earlier_ones_are_arrangement()
    {
        // bobcat#464: the spec arranges by sending SubmitVolunteerApplication first; the act it is about,
        // and so the slice it binds to, is the last When
        bindings().Single(x => x.Identity == "ReviewVolunteerApplication/reviewed after arranging by command")
            .CommandType!.Name.ShouldBe("ReviewVolunteerApplication");
    }

    [Fact]
    public void bobcat_slice_names_the_slice_and_a_methods_attribute_replaces_its_classes()
    {
        var all = bindings();

        var view = all.Single(x => x.Identity == "VolunteerApplicationsQueue/volunteer applications queue");
        view.SliceName.ShouldBe("VolunteerApplicationsQueue");
        view.Domain.ShouldBe("Volunteering");
        view.CommandType.ShouldBeNull();

        var rebound = all.Single(x => x.Identity == "VolunteerApplicationsQueue/rebound to another slice");
        rebound.SliceName.ShouldBe("ConfirmAppointment");
        rebound.Domain.ShouldBeNull();
        rebound.CommandType!.Name.ShouldBe("ConfirmAppointment");
    }

    [Fact]
    public void only_bobcat_feature_tests_are_listed()
    {
        var all = bindings();

        all.Count.ShouldBe(5);
        all.ShouldNotContain(x => x.Identity.Contains("ignored"));
        all.ShouldNotContain(x => x.Identity.Contains("not a test"));
    }
}

/// <summary>
/// bobcat#862: each binding carries the example its steps state as a <c>SpecificationBody</c> — the Specified rung of
/// what an import's <c>LinksToSpecification(identity, body)</c> declares — lowered from the role-stamped vocabulary
/// calls the generator already walks, with literal values where the test gives them, and left null where the act
/// cannot be lowered.
/// </summary>
public class SpecificationManifestBodyTests
{
    private const string Specs =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;
        using Xunit;
        using static Bobcat.Specifications;

        namespace Bank
        {
            public record OpenAccount(Guid Id, string Owner);
            public record Deposit(Guid Id, decimal Amount);
            public record Withdraw(Guid Id, decimal Amount);
            public record AccountOpened(Guid Id, string Owner);
            public record FundsDeposited(Guid Id, decimal Amount);
            public record AccountClosed(Guid Id);
            public record ClientEnrolled(Guid Id, string Name);
            public record DepositReceipt(Guid Id);
            public record StatementDue(Guid Id);
            public class Account { public Guid Id { get; set; } }
            public class AccountSummary { public Guid Id { get; set; } public decimal Balance { get; set; } }
            public class Client { public Guid Id { get; set; } }
        }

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

                [EventModelRole(SliceRole.ArrangedReadModel, nameof(T))]
                public Task GivenReadModel<T>(object document) where T : class => Task.CompletedTask;

                public ScenarioBase ForTenant(string tenantId) => this;
                public void GivenTheTimeIs(DateTimeOffset now) { }

                [EventModelRole(SliceRole.Command, nameof(message))]
                public Task WhenReceived(object message) => Task.CompletedTask;

                [EventModelRole(SliceRole.Command, nameof(message))]
                public Task WhenPublished(object message) => Task.CompletedTask;

                [EventModelRole(SliceRole.Command, nameof(command))]
                [EventModelTrigger(ActTrigger.Http, Route = nameof(route))]
                public Task WhenPosted(object command, string route) => Task.CompletedTask;

                [EventModelTrigger(ActTrigger.Http, Route = nameof(route), HttpMethod = "DELETE")]
                public Task WhenDeletedAt(string route, params object[] routeValues) => Task.CompletedTask;

                [EventModelRole(SliceRole.ReadModel, nameof(T))]
                [EventModelTrigger(ActTrigger.Http, Route = nameof(route), HttpMethod = "GET")]
                public Task<T?> WhenReading<T>(string route) where T : class => Task.FromResult<T?>(null);

                public Task WhenTimePasses(TimeSpan duration) => Task.CompletedTask;
                public Task WhenScheduledMessagesAreExecuted() => Task.CompletedTask;

                [EventModelAct]
                public Task WhenActing(string description, Func<IServiceProvider, Task> act) => Task.CompletedTask;

                [EventModelRole(SliceRole.Event, nameof(events))]
                public void ThenEvents(params object[] events) { }

                [EventModelRole(SliceRole.Event, nameof(events))]
                public void ThenEvents(params Type[] events) { }

                [EventModelRole(SliceRole.Aggregate, nameof(TAggregate))]
                [EventModelRole(SliceRole.Event, nameof(events))]
                public void ThenEventsOn<TAggregate>(Guid id, params object[] events) where TAggregate : class { }

                [EventModelRole(SliceRole.ReadModel, nameof(T))]
                public Task<T> ThenReadModel<T>(object id, object? expected = null) where T : class => Task.FromResult<T>(null!);

                [EventModelRole(SliceRole.Message, nameof(T))]
                public void ThenMessageSent<T>() { }

                [EventModelRole(SliceRole.Message, nameof(expected))]
                public void ThenMessageScheduled(object expected) { }

                public void ThenRefusedWith(string reason, params object[] mentioning) { }
                public void ThenNoEvents() { }
                public void ThenTheConsistencyBoundaryIs(string query) { }
                public void ThenAConcurrentEventWouldConflict<TEvent>(params object[] tags) { }
                public void ThenAConcurrentEventWouldNotConflict(object @event) { }
            }
        }

        namespace Specs
        {
            using Bank;
            using Vocab;

            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [Fact]
                public async Task a_deposit_is_credited()
                {
                    var id = Guid.NewGuid();
                    ForTenant("acme");
                    await GivenEvents<Account>(id, new AccountOpened(id, "Ann"));
                    await WhenPosted(Specify<Deposit>().With(x => x.Amount, 10m), "/accounts/deposit");
                    ThenEvents(new FundsDeposited(id, 10m));
                    ThenMessageSent<DepositReceipt>();
                }

                [Fact]
                public async Task a_withdrawal_is_refused_when_overdrawn()
                {
                    var id = Guid.NewGuid();
                    await GivenEvents<Account>(id, new AccountOpened(id, "Ann"), new FundsDeposited(id, 10m));
                    await WhenReceived(new Withdraw(id, 50m));
                    ThenRefusedWith("insufficient funds", 50m);
                    ThenNoEvents();
                }

                [Fact]
                public async Task the_statement_is_due_after_a_month()
                {
                    var id = Guid.NewGuid();
                    await GivenEvents<Account>(id, new AccountOpened(id, "Ann"));
                    await WhenReceived(new Deposit(id, 10m));
                    await WhenTimePasses(TimeSpan.FromDays(30));
                    ThenMessageScheduled(new StatementDue(id));
                }

                [Fact]
                public async Task the_scheduled_deposit_is_credited()
                {
                    var id = Guid.NewGuid();
                    await WhenReceived(new Deposit(id, 10m));
                    await WhenScheduledMessagesAreExecuted();
                    ThenEvents(typeof(FundsDeposited));
                }

                [Fact]
                public async Task an_account_is_opened_for_an_enrolled_client()
                {
                    var client = Guid.NewGuid();
                    var id = Guid.NewGuid();
                    await GivenContext<Client>(client, new ClientEnrolled(client, "Ann"));
                    GivenTheTimeIs(DateTimeOffset.Parse("2026-01-01T09:00:00Z"));
                    await WhenPublished(new OpenAccount(id, "Ann"));
                    ThenEventsOn<Account>(id, new AccountOpened(id, "Ann"));
                    ThenTheConsistencyBoundaryIs("clients");
                    ThenAConcurrentEventWouldConflict<ClientEnrolled>();
                    ThenAConcurrentEventWouldNotConflict(new AccountOpened(id, "Bob"));
                }

                [Fact]
                public async Task the_balance_is_summarised()
                {
                    var id = Guid.NewGuid();
                    await GivenReadModel<AccountSummary>(new AccountSummary { Id = id, Balance = 5m });
                    await WhenReceived(new Deposit(id, 10m));
                    await ThenReadModel<AccountSummary>(id, new { Balance = 15m });
                }

                [Fact, BobcatSlice(SliceName = "CloseAccount")]
                public async Task the_account_is_closed_over_http()
                {
                    var id = Guid.NewGuid();
                    await WhenDeletedAt("/accounts/{id}", id);
                    ThenEvents(typeof(AccountClosed));
                }

                [Fact, BobcatSlice(SliceName = "CloseAccount")]
                public async Task an_act_the_body_cannot_state()
                {
                    var id = Guid.NewGuid();
                    await GivenEvents<Account>(id, new AccountOpened(id, "Ann"));
                    await WhenActing("the nightly job runs", _ => Task.CompletedTask);
                    ThenEvents(typeof(AccountClosed));
                }
            }

            [BobcatFeature("Summaries")]
            [BobcatSlice(SliceName = "AccountSummary")]
            public class summaries : ScenarioBase
            {
                [Fact]
                public async Task the_summary_shows_the_balance()
                {
                    var id = Guid.NewGuid();
                    await GivenEvents<Account>(id, new AccountOpened(id, "Ann"), new FundsDeposited(id, 10m));
                    await ThenReadModel<AccountSummary>(id);
                }

                [Fact]
                public async Task the_summary_is_read_over_http()
                {
                    var id = Guid.NewGuid();
                    await GivenEvents<Account>(id, new AccountOpened(id, "Ann"));
                    await WhenReading<AccountSummary>("/accounts/summary");
                }

                [Fact]
                public async Task nothing_is_stated()
                {
                    await Task.CompletedTask;
                }
            }
        }
        """;

    private static readonly Lazy<IReadOnlyList<SpecificationBindingDescriptor>> all = new(() =>
    {
        var outcome = GeneratorHarness.Run(Specs);
        outcome.CompilationErrors.ShouldBeEmpty();

        using var stream = new MemoryStream();
        var emitted = outcome.Compilation.Emit(stream);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));

        return JasperFx.Events.EventModeling.SpecificationManifest.In(Assembly.Load(stream.ToArray()));
    });

    private static SpecificationBody body(string identity) => all.Value.Single(x => x.Identity == identity).Body.ShouldNotBeNull();

    [Fact]
    public void givens_the_act_and_the_outcomes_are_lowered_with_the_values_the_steps_give()
    {
        var body = SpecificationManifestBodyTests.body("Accounts/a deposit is credited");

        body.Tenant.ShouldBe("acme");
        body.GivenEvents.Single().ShouldSatisfyAllConditions(
            x => x.Event.ShouldBe("AccountOpened"),
            x => x.Stream.ShouldBe("Account"),
            // new AccountOpened(id, "Ann"): the literal by its parameter name, the variable left out
            x => x.Values.ShouldBe(new Dictionary<string, string> { ["Owner"] = "Ann" }));

        body.Act.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationActKind.HttpRequest),
            x => x.Method.ShouldBe("POST"),
            x => x.Route.ShouldBe("/accounts/deposit"),
            x => x.Subject.ShouldBe("Deposit"),
            // Specify<Deposit>().With(x => x.Amount, 10m)
            x => x.Values.ShouldBe(new Dictionary<string, string> { ["Amount"] = "10" }));

        body.Outcomes.Count.ShouldBe(2);
        body.Outcomes[0].ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.EventEmitted),
            x => x.Subject.ShouldBe("FundsDeposited"),
            x => x.Values.ShouldBe(new Dictionary<string, string> { ["Amount"] = "10" }),
            x => x.Stream.ShouldBeNull());
        body.Outcomes[1].ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.MessageCaused),
            x => x.Subject.ShouldBe("DepositReceipt"),
            x => x.Scheduled.ShouldBeFalse());
    }

    [Fact]
    public void a_refusal_and_nothing_emitted_are_outcomes()
    {
        var body = SpecificationManifestBodyTests.body("Accounts/a withdrawal is refused when overdrawn");

        body.GivenEvents.Select(x => x.Event).ShouldBe(["AccountOpened", "FundsDeposited"]);
        body.Act.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationActKind.MessageReceived),
            x => x.Subject.ShouldBe("Withdraw"),
            x => x.Values.ShouldBe(new Dictionary<string, string> { ["Amount"] = "50" }));
        body.Outcomes[0].ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.Refusal),
            x => x.Reason.ShouldBe("insufficient funds"),
            x => x.RefusalKind.ShouldBe(SpecificationRefusalKind.Refused),
            x => x.Mentioned.ShouldBe(["50"]));
        body.Outcomes[1].Kind.ShouldBe(SpecificationOutcomeKind.NothingEmitted);
        body.Refuses.ShouldBeTrue();
    }

    [Fact]
    public void time_passing_is_the_act_when_it_comes_last_and_a_scheduled_message_is_caused()
    {
        var body = SpecificationManifestBodyTests.body("Accounts/the statement is due after a month");

        // The Deposit received before it arranged state; the body's act is the one the test makes last
        body.Act.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationActKind.TimeAdvances),
            x => x.By.ShouldBe("TimeSpan.FromDays(30)"));
        body.Outcomes.Single().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.MessageCaused),
            x => x.Subject.ShouldBe("StatementDue"),
            x => x.Scheduled.ShouldBeTrue());

        // The slice still binds to the command the test sends
        all.Value.Single(x => x.Identity == "Accounts/the statement is due after a month").CommandType!.Name.ShouldBe("Deposit");
    }

    [Fact]
    public void the_scheduled_run_is_an_act()
    {
        var body = SpecificationManifestBodyTests.body("Accounts/the scheduled deposit is credited");

        body.Act.ShouldNotBeNull().Kind.ShouldBe(SpecificationActKind.ScheduledMessagesExecute);
        body.Outcomes.Single().ShouldSatisfyAllConditions(x => x.Kind.ShouldBe(SpecificationOutcomeKind.EventEmitted), x => x.Subject.ShouldBe("FundsDeposited"));
    }

    [Fact]
    public void a_context_stream_the_clock_a_published_message_and_a_boundary()
    {
        var body = SpecificationManifestBodyTests.body("Accounts/an account is opened for an enrolled client");

        body.Context.Single().ReadModel.ShouldBe("Client");
        body.GivenEvents.Single().ShouldSatisfyAllConditions(x => x.Event.ShouldBe("ClientEnrolled"), x => x.Stream.ShouldBe("Client"));
        body.Clock.ShouldBe("DateTimeOffset.Parse(\"2026-01-01T09:00:00Z\")");
        body.Act.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationActKind.MessagePublished),
            x => x.Subject.ShouldBe("OpenAccount"),
            x => x.Values.ShouldBe(new Dictionary<string, string> { ["Owner"] = "Ann" }));

        body.Outcomes.Count.ShouldBe(2);
        body.Outcomes[0].ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.EventEmitted),
            x => x.Subject.ShouldBe("AccountOpened"),
            x => x.Stream.ShouldBe("Account"));
        body.Outcomes[1].ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.BoundaryExpectation),
            x => x.Query.ShouldBe("\"clients\""),
            x => x.Conflicting.ShouldBe(["ClientEnrolled"]),
            x => x.NotConflicting.ShouldBe(["AccountOpened"]));
    }

    [Fact]
    public void an_arranged_read_model_is_context_and_an_asserted_one_an_outcome()
    {
        var body = SpecificationManifestBodyTests.body("Accounts/the balance is summarised");

        body.Context.Single().ShouldSatisfyAllConditions(
            x => x.ReadModel.ShouldBe("AccountSummary"),
            x => x.Values.ShouldBe(new Dictionary<string, string> { ["Balance"] = "5" }));
        body.Outcomes.Single().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.ReadModel),
            x => x.Subject.ShouldBe("AccountSummary"),
            x => x.Shape.ShouldBe(SpecificationReadModelShape.Partial),
            x => x.Match.ShouldBe(SpecificationMatchMode.Subset),
            x => x.Values.ShouldBe(new Dictionary<string, string> { ["Balance"] = "15" }));

        // Without an expected document the read model is asserted whole
        SpecificationManifestBodyTests.body("Summaries/the summary shows the balance").Outcomes.Single().ShouldSatisfyAllConditions(
            x => x.Shape.ShouldBe(SpecificationReadModelShape.Single),
            x => x.Values.ShouldBeEmpty());
    }

    [Fact]
    public void a_body_less_http_act_and_a_read_act()
    {
        SpecificationManifestBodyTests.body("Accounts/the account is closed over http").Act.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationActKind.HttpRequest),
            x => x.Method.ShouldBe("DELETE"),
            x => x.Route.ShouldBe("/accounts/{id}"),
            x => x.Subject.ShouldBeNull());

        SpecificationManifestBodyTests.body("Summaries/the summary is read over http").Act.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationActKind.ReadModelQueried),
            x => x.Subject.ShouldBe("AccountSummary"));
    }

    [Fact]
    public void a_view_specification_has_no_act()
    {
        SpecificationManifestBodyTests.body("Summaries/the summary shows the balance").Act.ShouldBeNull();
    }

    [Fact]
    public void an_act_the_body_cannot_state_leaves_the_body_null()
    {
        // WhenActing runs a delegate: an act, but not one the body has a kind for, so nothing is guessed
        all.Value.Single(x => x.Identity == "Accounts/an act the body cannot state").Body.ShouldBeNull();
    }

    [Fact]
    public void a_test_stating_nothing_has_no_body()
    {
        all.Value.Single(x => x.Identity == "Summaries/nothing is stated").Body.ShouldBeNull();
    }

    [Fact]
    public void a_vocabulary_declaring_no_roles_gives_no_body()
    {
        // The manifest's older fixture infers its command by name from a bare WhenReceived(object); it has no steps the body can read
        var outcome = GeneratorHarness.Run(SpecificationManifestTests.SpecsForBodies);
        outcome.CompilationErrors.ShouldBeEmpty();

        using var stream = new MemoryStream();
        outcome.Compilation.Emit(stream).Success.ShouldBeTrue();
        JasperFx.Events.EventModeling.SpecificationManifest.In(Assembly.Load(stream.ToArray())).ShouldAllBe(x => x.Body == null);
    }
}
