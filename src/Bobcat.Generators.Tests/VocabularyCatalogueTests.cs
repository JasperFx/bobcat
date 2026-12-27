using Bobcat.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#552: the vocabulary catalogue the generator bakes into a spec assembly for <c>bobcat vocabulary</c>
/// — the project's own step helpers and the referenced vocabularies', with the calls the compiler counted —
/// and BOBCAT046 for a helper of the project's own that nothing calls. The shared vocabulary is
/// <see cref="CritterStackStandIn"/>, compiled into an assembly of its own, so it is read from metadata.
/// </summary>
public class VocabularyCatalogueTests
{
    private const string Source =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;
        using Bobcat.CritterStack;
        using Xunit;

        namespace Shipping
        {
            public record ShipmentCreated(Guid Id);
            public class Shipment { public Guid Id { get; set; } }

            public class OrderSteps
            {
                [Given("an order for {customer}")]
                public void AnOrderFor(string customer) { }

                [Given("an order for {customer} of {quantity} items")]
                public void AnOrderFor(string customer, int quantity = 1) { }

                [When("the order ships")]
                public Task TheOrderShips() => Task.CompletedTask;

                [Then("{count} of them exist")]
                public void Exist<T>(int count) where T : class { }

                [Check("the order is open")]
                public bool TheOrderIsOpen() => true;

                [Then("nobody asks for this")]
                public void NobodyAsksForThis() { }
            }
        }

        namespace Specs
        {
            using Shipping;

            [BobcatFeature("Shipping")]
            public class shipping : CritterStackSpec
            {
                private readonly OrderSteps _steps = new();

                public shipping() : base((IServiceProvider)null!) { }

                [Fact]
                public async Task an_order_is_shipped()
                {
                    var id = Guid.NewGuid();
                    await GivenEvents<Shipment>(id, new ShipmentCreated(id));
                    _steps.AnOrderFor("Acme");
                    _steps.AnOrderFor("Acme", 3);
                    await _steps.TheOrderShips();
                    _steps.Exist<Shipment>(1);
                }

                [Fact]
                public async Task another_order_is_placed()
                {
                    _steps.AnOrderFor("Initech");
                    _steps.AnOrderFor("Initech");
                    await ThenDocument<Shipment>(Guid.NewGuid());
                }
            }
        }
        """;

    private static readonly Lazy<GeneratorHarness.RunOutcome> shipping =
        new(() => GeneratorHarness.Run(Source, null, [CritterStackStandIn.Reference]));

    /// <summary>The catalogue as a listing would write it: the literal in the generated registration, read by the runtime.</summary>
    private static SpecVocabulary vocabularyOf(GeneratorHarness.RunOutcome outcome)
    {
        var registration = outcome.GeneratedSource("BobcatVocabulary");
        var document = CSharpSyntaxTree.ParseText(registration).GetRoot()
            .DescendantNodes().OfType<LiteralExpressionSyntax>()
            .Single(x => x.IsKind(SyntaxKind.StringLiteralExpression))
            .Token.ValueText;

        return SpecVocabulary.FromJson(document).ShouldNotBeNull();
    }

    private static VocabularyHelper helper(SpecVocabulary vocabulary, string id)
        => vocabulary.Helpers.SingleOrDefault(x => x.Id == id)
           ?? throw new ShouldAssertException($"No helper '{id}'. The catalogue has:{Environment.NewLine}"
                                              + string.Join(Environment.NewLine, vocabulary.Helpers.Select(x => x.Id)));

    [Fact]
    public void bobcats_own_api_is_not_a_vocabulary_the_project_references()
        => vocabularyOf(shipping.Value).Helpers.ShouldNotContain(x => x.Class.StartsWith("Bobcat.AnyHistory"));

    [Fact]
    public void the_registration_compiles_and_writes_only_when_a_listing_asks()
    {
        var outcome = shipping.Value;
        outcome.CompilationErrors.ShouldBeEmpty();

        var registration = outcome.GeneratedSource("BobcatVocabulary");
        registration.ShouldContain("[global::System.Runtime.CompilerServices.ModuleInitializer]");
        registration.ShouldContain("global::Bobcat.Runtime.SpecVocabulary.WriteIfRequested(");

        // Behind a lambda, so a process nobody asked never loads the document
        registration.ShouldContain("static () => \"{");

        vocabularyOf(outcome).Suite.ShouldBe("SpecProject");
    }

    [Fact]
    public void a_helper_the_project_declares_is_listed_with_its_template_keyword_class_and_parameters()
    {
        var found = helper(vocabularyOf(shipping.Value), "Shipping.OrderSteps.AnOrderFor(string)");

        found.Kind.ShouldBe(SpecVocabulary.StepKind);
        found.Source.ShouldBe(SpecVocabulary.ProjectSource);
        found.Assembly.ShouldBe("SpecProject");
        found.Keyword.ShouldBe("Given");
        found.Text.ShouldBe("an order for {customer}");
        found.Class.ShouldBe("Shipping.OrderSteps");
        found.Method.ShouldBe("AnOrderFor");
        found.Signature.ShouldBe("AnOrderFor(string customer)");
        found.Returns.ShouldBeNull();
        found.Parameters.ShouldBe([new VocabularyParameter("customer", "string")]);
        found.Roles.ShouldBeNull();
    }

    [Fact]
    public void overloads_are_separate_helpers_each_with_its_own_calls()
    {
        var vocabulary = vocabularyOf(shipping.Value);

        var one = helper(vocabulary, "Shipping.OrderSteps.AnOrderFor(string)");
        var two = helper(vocabulary, "Shipping.OrderSteps.AnOrderFor(string, int)");

        // Three call sites in two test methods, against one call site in one
        (one.Calls, one.Specs).ShouldBe((3, 2));
        (two.Calls, two.Specs).ShouldBe((1, 1));

        two.Text.ShouldBe("an order for {customer} of {quantity} items");
        two.Signature.ShouldBe("AnOrderFor(string customer, int quantity = 1)");
        two.Parameters[1].ShouldBe(new VocabularyParameter("quantity", "int") { Optional = true });
    }

    [Fact]
    public void a_generic_helper_names_its_type_parameters()
    {
        var found = helper(vocabularyOf(shipping.Value), "Shipping.OrderSteps.Exist<T>(int)");

        found.TypeParameters.ShouldBe(["T"]);
        found.Signature.ShouldBe("Exist<T>(int count)");
        found.Keyword.ShouldBe("Then");
        (found.Calls, found.Specs).ShouldBe((1, 1));
    }

    [Fact]
    public void a_check_reads_as_then()
    {
        var check = helper(vocabularyOf(shipping.Value), "Shipping.OrderSteps.TheOrderIsOpen()");

        check.Keyword.ShouldBe("Then");
        check.Text.ShouldBe("the order is open");
        check.Returns.ShouldBe("bool");
    }

    [Fact]
    public void a_shipped_vocabulary_is_read_from_metadata_with_its_roles()
    {
        var found = helper(vocabularyOf(shipping.Value),
            "Bobcat.CritterStack.CritterStackSpec.GivenEvents<TAggregate>(object, params object[])");

        found.Kind.ShouldBe(SpecVocabulary.VocabularyKind);
        found.Source.ShouldBe(SpecVocabulary.ReferenceSource);
        found.Assembly.ShouldBe("WolverineFx.Bobcat.StandIn");
        found.Keyword.ShouldBe("Given");

        // Its sentence is written when it runs, so the catalogue has its name as words, as a preview does
        found.Text.ShouldBe("events");
        found.Class.ShouldBe("Bobcat.CritterStack.CritterStackSpec");
        found.Signature.ShouldBe("GivenEvents<TAggregate>(object id, params object[] events)");
        found.Returns.ShouldBe("Task");
        found.TypeParameters.ShouldBe(["TAggregate"]);
        found.Parameters.ShouldBe(
        [
            new VocabularyParameter("id", "object"),
            new VocabularyParameter("events", "object[]") { Modifier = "params" }
        ]);
        found.Roles.ShouldBe([new VocabularyRole("Aggregate", "TAggregate"), new VocabularyRole("ArrangedEvent", "events")]);
    }

    [Fact]
    public void a_helper_on_a_base_class_and_its_forwarding_wrapper_are_two_helpers_and_the_call_is_the_wrappers()
    {
        var vocabulary = vocabularyOf(shipping.Value);

        // The spec derives from CritterStackSpec and calls ITS GivenEvents, which forwards to the scenario's
        var wrapper = helper(vocabulary, "Bobcat.CritterStack.CritterStackSpec.GivenEvents<TAggregate>(object, params object[])");
        var wrapped = helper(vocabulary, "Bobcat.CritterStack.CritterStackScenario.GivenEvents<TAggregate>(object, params object[])");

        (wrapper.Calls, wrapper.Specs).ShouldBe((1, 1));

        // The wrapper's own call to it is in the referenced assembly, which this compilation does not read
        (wrapped.Calls, wrapped.Specs).ShouldBe((0, 0));

        helper(vocabulary, "Bobcat.CritterStack.CritterStackSpec.ThenDocument<T>(object)").Calls.ShouldBe(1);
    }

    [Fact]
    public void the_projects_own_helpers_come_first_then_each_class_in_keyword_order()
    {
        var vocabulary = vocabularyOf(shipping.Value);

        var sources = vocabulary.Helpers.Select(x => x.Source).ToList();
        sources.SkipWhile(x => x == SpecVocabulary.ProjectSource).ShouldAllBe(x => x == SpecVocabulary.ReferenceSource);

        vocabulary.Helpers.Where(x => x.Class == "Shipping.OrderSteps").Select(x => x.Keyword)
            .ShouldBe(["Given", "Given", "When", "Then", "Then", "Then"]);
    }

    [Fact]
    public void a_planned_step_names_its_helper_by_the_same_id()
    {
        var plan = shipping.Value.GeneratedSource("BobcatPlannedSteps");

        plan.ShouldContain("""{ Helper = "Shipping.OrderSteps.AnOrderFor(string)" }""");
        plan.ShouldContain("""{ Helper = "Shipping.OrderSteps.AnOrderFor(string, int)" }""");
        plan.ShouldContain("""{ Helper = "Shipping.OrderSteps.Exist<T>(int)" }""");
    }

    [Fact]
    public void an_unused_helper_of_the_projects_own_is_BOBCAT046_at_its_declaration()
    {
        var reported = shipping.Value.WithId("BOBCAT046").ToList();

        reported.Select(x => x.GetMessage()).ShouldBe(
        [
            "Step helper 'TheOrderIsOpen' (Then the order is open) is declared in this project and nothing in it calls it. "
            + "Use it or remove it: an unused helper is still read by everyone choosing a step. "
            + "'bobcat vocabulary --usage' lists every helper with its calls.",
            "Step helper 'NobodyAsksForThis' (Then nobody asks for this) is declared in this project and nothing in it calls it. "
            + "Use it or remove it: an unused helper is still read by everyone choosing a step. "
            + "'bobcat vocabulary --usage' lists every helper with its calls."
        ], ignoreOrder: true);

        reported.ShouldAllBe(x => x.Severity == DiagnosticSeverity.Info);

        var where = reported.Single(x => x.GetMessage().Contains("TheOrderIsOpen")).Location;
        where.SourceTree!.GetText().ToString(where.SourceSpan).ShouldBe("TheOrderIsOpen");
    }

    [Fact]
    public void a_called_helper_is_not_reported_and_a_shared_vocabulary_never_is()
    {
        var messages = shipping.Value.WithId("BOBCAT046").Select(x => x.GetMessage()).ToList();

        messages.ShouldNotContain(x => x.Contains("AnOrderFor") || x.Contains("TheOrderShips") || x.Contains("'Exist'"));

        // CritterStackScenario.GivenEvents has no call in this project, and is someone else's to prune
        messages.ShouldNotContain(x => x.Contains("GivenEvents") || x.Contains("ThenDocument"));
    }

    [Fact]
    public void a_helper_reached_through_another_helper_a_method_group_a_nameof_or_its_name_is_in_use()
    {
        var outcome = GeneratorHarness.Run(
            """
            using System;
            using Bobcat;
            using Xunit;

            namespace Specs
            {
                public abstract class CustomerSteps
                {
                    [Given("a customer {name}")]
                    public void ACustomer(string name) { }

                    [Then("as a delegate")]
                    public void AsADelegate() { }

                    [Then("by nameof")]
                    public void ByNameof() { }

                    [Then("by its name in a string")]
                    public void ByItsName() { }
                }

                public class PreferredCustomerSteps : CustomerSteps
                {
                    // A forwarding wrapper: the base helper's only call
                    [Given("a preferred customer {name}")]
                    public void APreferredCustomer(string name) => ACustomer(name);
                }

                [BobcatFeature("Customers")]
                public class customers : PreferredCustomerSteps
                {
                    [Fact]
                    public void a_preferred_customer()
                    {
                        APreferredCustomer("Acme");
                        Action later = AsADelegate;
                        var named = nameof(ByNameof);
                        var row = "ByItsName";
                    }
                }
            }
            """);

        outcome.CompilationErrors.ShouldBeEmpty();
        outcome.WithId("BOBCAT046").ShouldBeEmpty();

        var vocabulary = vocabularyOf(outcome);

        var wrapper = helper(vocabulary, "Specs.PreferredCustomerSteps.APreferredCustomer(string)");
        (wrapper.Calls, wrapper.Specs).ShouldBe((1, 1));

        // Called, but by a helper rather than by a test
        var wrapped = helper(vocabulary, "Specs.CustomerSteps.ACustomer(string)");
        (wrapped.Calls, wrapped.Specs).ShouldBe((1, 0));

        // In use, and none of them a call
        helper(vocabulary, "Specs.CustomerSteps.AsADelegate()").Calls.ShouldBe(0);
        helper(vocabulary, "Specs.CustomerSteps.ByNameof()").Calls.ShouldBe(0);
    }

    [Fact]
    public void an_override_is_the_helper_it_overrides_and_a_call_to_it_counts_there()
    {
        var outcome = GeneratorHarness.Run(
            """
            using Bobcat;
            using Xunit;

            namespace Specs
            {
                public class Steps
                {
                    [When("the clock strikes {hour}")]
                    public virtual void TheClockStrikes(int hour) { }
                }

                public class LoudSteps : Steps
                {
                    public override void TheClockStrikes(int hour) { }
                }

                [BobcatFeature("Clocks")]
                public class clocks
                {
                    [Fact]
                    public void noon() => new LoudSteps().TheClockStrikes(12);
                }
            }
            """);

        outcome.CompilationErrors.ShouldBeEmpty();
        outcome.WithId("BOBCAT046").ShouldBeEmpty();

        var vocabulary = vocabularyOf(outcome);
        vocabulary.Helpers.Where(x => x.Method == "TheClockStrikes").Select(x => x.Id)
            .ShouldBe(["Specs.Steps.TheClockStrikes(int)"]);
        helper(vocabulary, "Specs.Steps.TheClockStrikes(int)").Calls.ShouldBe(1);
    }

    [Fact]
    public void a_vocabulary_library_with_no_tests_reports_nothing_and_bakes_no_catalogue()
    {
        var outcome = GeneratorHarness.Run(
            """
            using Bobcat;

            namespace Vocabulary
            {
                public class Steps
                {
                    [Given("something shared")]
                    public void SomethingShared() { }
                }
            }
            """);

        outcome.WithId("BOBCAT046").ShouldBeEmpty();
        outcome.Result.Results.SelectMany(x => x.GeneratedSources).ShouldNotContain(x => x.HintName.Contains("BobcatVocabulary"));
    }

    [Fact]
    public void a_test_method_an_abstract_helper_an_interface_implementation_and_a_runners_hook_are_never_reported()
    {
        var outcome = GeneratorHarness.Run(
            """
            using System;
            using Bobcat;
            using Xunit;

            namespace Specs
            {
                // A runner's hook attribute, as TUnit's [Before(Test)] or NUnit's [SetUp] would be
                public class BeforeEachTestAttribute : Attribute;

                public class Hooks
                {
                    [BeforeEachTest]
                    [Given("a seeded database")]
                    public void ASeededDatabase() { }
                }

                public interface IOrderSteps
                {
                    void TheOrderIsPaid();
                }

                public abstract class Steps : IOrderSteps
                {
                    [Given("an abstract arrangement")]
                    public abstract void AnAbstractArrangement();

                    [Then("the order is paid")]
                    public void TheOrderIsPaid() { }
                }

                [BobcatFeature("Orders")]
                public class orders
                {
                    [Fact]
                    [Then("this test is its own step")]
                    public void a_test_that_is_also_a_step() { }
                }
            }
            """);

        outcome.WithId("BOBCAT046").ShouldBeEmpty();
    }

    [Fact]
    public void a_projects_own_event_model_helper_takes_the_keyword_its_attributes_imply()
    {
        var outcome = GeneratorHarness.Run(
            """
            using System.Threading.Tasks;
            using Bobcat;
            using Xunit;

            namespace Specs
            {
                public record AddBook(string Title);

                public abstract class HttpSpec
                {
                    [EventModelRole(SliceRole.Command, nameof(command))]
                    [EventModelTrigger(ActTrigger.Http, Route = nameof(url), HttpMethod = "POST")]
                    protected Task Post(object command, string url) => Task.CompletedTask;

                    [EventModelOutcome(OutcomeKind.Refusal)]
                    protected void Refused() { }
                }

                [BobcatFeature("Books")]
                public class books : HttpSpec
                {
                    [Fact]
                    public async Task a_book_is_added()
                    {
                        await Post(new AddBook("Dune"), "/books");
                        Refused();
                    }
                }
            }
            """);

        outcome.CompilationErrors.ShouldBeEmpty();
        var vocabulary = vocabularyOf(outcome);

        var post = helper(vocabulary, "Specs.HttpSpec.Post(object, string)");
        post.Kind.ShouldBe(SpecVocabulary.VocabularyKind);
        post.Keyword.ShouldBe("When");
        post.Text.ShouldBe("post");
        post.Trigger.ShouldBe("Http POST");
        post.Roles.ShouldBe([new VocabularyRole("Command", "command")]);
        (post.Calls, post.Specs).ShouldBe((1, 1));

        var refused = helper(vocabulary, "Specs.HttpSpec.Refused()");
        refused.Keyword.ShouldBe("Then");
        refused.Outcome.ShouldBe("Refusal");
    }

    [Fact]
    public void a_projects_own_step_text_method_is_a_helper()
    {
        // bobcat#973: [StepText] plans nothing, but the method it marks is still vocabulary a spec calls
        var outcome = GeneratorHarness.Run(
            """
            using System.Threading.Tasks;
            using Bobcat;
            using Xunit;

            namespace Specs
            {
                public abstract class SendingSpec
                {
                    [StepText("{attempts} send attempts were made")]
                    protected Task ThenSendAttempts(int attempts) => Task.CompletedTask;
                }

                [BobcatFeature("Sending")]
                public class sending : SendingSpec
                {
                    [Fact]
                    public async Task a_failed_send_is_retried() => await ThenSendAttempts(3);
                }
            }
            """);

        outcome.CompilationErrors.ShouldBeEmpty();

        var attempts = helper(vocabularyOf(outcome), "Specs.SendingSpec.ThenSendAttempts(int)");
        attempts.Kind.ShouldBe(SpecVocabulary.VocabularyKind);
        attempts.Keyword.ShouldBe("Then");
        (attempts.Calls, attempts.Specs).ShouldBe((1, 1));
    }
}

