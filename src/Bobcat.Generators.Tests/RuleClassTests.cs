using Microsoft.CodeAnalysis;
using Shouldly;
using static Bobcat.Generators.Tests.ProjectedEventModelRoleTests;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#1026: <c>[BobcatRule("…")]</c> states a rule once for every specification in a class, and the class takes
/// its feature title from the class around it, so several rule classes are one feature. BOBCAT049 is the trap it
/// replaces: tests whose <c>[BobcatFeature]</c> is only on a base class, which run but are listed nowhere.
/// </summary>
public class RuleClassTests
{
    private const string Limit = "A member can have at most three books on loan";
    private const string Reserved = "A reserved book goes only to the member who reserved it";

    private const string SpecAttribute =
        """
        namespace Vocab
        {
            public class BobcatSpecAttribute : FactAttribute
            {
                public BobcatSpecAttribute() { }
                public BobcatSpecAttribute(Type slice) { }
                public string? SliceName { get; set; }
                public string? Rule { get; set; }
                public string? Name { get; set; }
            }

            public class BobcatScenarioAttribute : Attribute { }
        }

        """;

    private const string Loans =
        """
        [BobcatFeature("Library loans")]
        public abstract class LoanSpecs : ScenarioBase
        {
            [BobcatRule("A member can have at most three books on loan")]
            public class LoanLimit : LoanSpecs
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task a_third_book_is_lent() => await WhenReceived(new Deposit(Guid.Empty, 1m));

                [BobcatSpec(typeof(Deposit), Rule = "A reserved book goes only to the member who reserved it")]
                public async Task its_own_rule_wins() => await WhenReceived(new Deposit(Guid.Empty, 2m));
            }

            [BobcatRule("  A reserved book goes only to the member who reserved it  ")]
            public class Reservations : LoanSpecs
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task someone_else_is_refused() => await WhenReceived(new Deposit(Guid.Empty, 3m));
            }
        }
        """;

    [Fact]
    public void rule_classes_are_one_feature_and_each_spec_claims_its_class_rule_unless_it_states_its_own()
    {
        var outcome = run(Loans);
        outcome.CompilationErrors.ShouldBeEmpty();
        outcome.WithId("BOBCAT049").ShouldBeEmpty();

        // The spec manifest and the Rule trait read the DeclaredSteps bindings
        var registration = outcome.GeneratedSource("DeclaredSteps");
        registration.ShouldContain($"""DeclaredSteps.Bind("Library loans/a third book is lent", "LoanSpecs+LoanLimit", "a_third_book_is_lent", null, "Deposit", null, null, "Command", "{Limit}")""");
        registration.ShouldContain($"""DeclaredSteps.Bind("Library loans/its own rule wins", "LoanSpecs+LoanLimit", "its_own_rule_wins", null, "Deposit", null, null, "Command", "{Reserved}")""");
        registration.ShouldContain($"""DeclaredSteps.Bind("Library loans/someone else is refused", "LoanSpecs+Reservations", "someone_else_is_refused", null, "Deposit", null, null, "Command", "{Reserved}")""");

        // The JasperFx specification bindings and the Event Model fold agree
        var assembly = load(outcome);
        var bindings = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ToDictionary(x => x.Identity, x => x.Rule);
        bindings.ShouldBe(new Dictionary<string, string?>
        {
            ["Library loans/a third book is lent"] = Limit,
            ["Library loans/its own rule wins"] = Reserved,
            ["Library loans/someone else is refused"] = Reserved
        }, ignoreOrder: true);

        var described = GeneratedEventModel.For(assembly)!.Slices.SelectMany(x => x.Specifications).ToDictionary(x => x.Identity, x => x.Rule);
        described.ShouldBe(bindings, ignoreOrder: true);
    }

    [Fact]
    public void a_rule_class_takes_a_base_class_title_when_it_is_not_nested_and_its_own_feature_wins()
    {
        var outcome = run(
            """
            [BobcatFeature("Library loans")]
            public abstract class LoanSteps : ScenarioBase { }

            [BobcatRule("A member can have at most three books on loan")]
            public class LoanLimit : LoanSteps
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task a_third_book_is_lent() => await WhenReceived(new Deposit(Guid.Empty, 1m));
            }

            [BobcatFeature("Renewals"), BobcatRule("A book can be renewed twice")]
            public class Renewing : LoanSteps
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task a_third_renewal_is_refused() => await WhenReceived(new Deposit(Guid.Empty, 1m));
            }

            [BobcatRule("A rule with no feature around it")]
            public class Overdue : ScenarioBase
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task a_late_book_is_fined() => await WhenReceived(new Deposit(Guid.Empty, 1m));
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();

        var registration = outcome.GeneratedSource("DeclaredSteps");
        registration.ShouldContain("""DeclaredSteps.Bind("Library loans/a third book is lent", "LoanLimit", """);
        registration.ShouldContain("""DeclaredSteps.Bind("Renewals/a third renewal is refused", "Renewing", """);
        registration.ShouldContain("""DeclaredSteps.Bind("Overdue/a late book is fined", "Overdue", """);
        registration.ShouldContain("\"A book can be renewed twice\")");
    }

    [Fact]
    public void the_rule_attribute_wins_over_a_class_level_slice_rule()
    {
        var outcome = run(
            """
            [BobcatFeature("Library loans")]
            public abstract class LoanSpecs : ScenarioBase
            {
                [BobcatRule("A member can have at most three books on loan"), BobcatSlice(Rule = "Something else")]
                public class LoanLimit : LoanSpecs
                {
                    [BobcatSpec(typeof(Deposit))]
                    public async Task a_third_book_is_lent() => await WhenReceived(new Deposit(Guid.Empty, 1m));
                }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();

        JasperFx.Events.EventModeling.SpecificationManifest.In(load(outcome)).ShouldHaveSingleItem().Rule.ShouldBe(Limit);
    }

    [Fact]
    public void tests_whose_feature_is_only_on_a_base_class_are_BOBCAT049_naming_the_fix()
    {
        var outcome = run(
            """
            [BobcatFeature("Library loans")]
            public abstract class LoanSpecs : ScenarioBase
            {
                public class LoanLimit : LoanSpecs
                {
                    [BobcatSpec(typeof(Deposit))]
                    public async Task a_third_book_is_lent() => await WhenReceived(new Deposit(Guid.Empty, 1m));
                }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();

        var warning = outcome.WithId("BOBCAT049").ShouldHaveSingleItem();
        warning.Severity.ShouldBe(DiagnosticSeverity.Warning);
        warning.Location.SourceTree!.GetText().ToString(warning.Location.SourceSpan).ShouldBe("LoanLimit");
        warning.GetMessage().ShouldBe(
            "'LoanLimit' has tests of its own and inherits [BobcatFeature] from 'LoanSpecs', but the attribute isn't " +
            "inherited. Its specifications run, but they are missing from bobcat preview, the spec manifest and the Event " +
            "Model. Add [BobcatRule(\"...\")] to 'LoanLimit' if its tests illustrate one rule of the feature \"Library " +
            "loans\", or [BobcatFeature(\"Library loans\")] to make them part of that feature without one.");

        // The trap itself: nothing lists the test
        outcome.Result.Results.SelectMany(x => x.GeneratedSources)
            .ShouldAllBe(x => !x.SourceText.ToString().Contains("a_third_book_is_lent"));
    }

    [Fact]
    public void a_bodyless_subclass_of_a_feature_base_an_abstract_one_and_a_marked_one_are_not_BOBCAT049()
    {
        var outcome = run(
            """
            [BobcatFeature("Transport compliance")]
            public abstract class Compliance : ScenarioBase
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task a_message_arrives() => await WhenReceived(new Deposit(Guid.Empty, 1m));
            }

            // Inherits its tests and is bound under its own name (bobcat#600)
            public class RabbitCompliance : Compliance { }

            // Its tests run only under its subclasses
            public abstract class MoreCompliance : Compliance
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task another_arrives() => await WhenReceived(new Deposit(Guid.Empty, 2m));
            }

            [BobcatFeature("Kafka compliance")]
            public class KafkaCompliance : MoreCompliance
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task a_partition_is_kept() => await WhenReceived(new Deposit(Guid.Empty, 3m));
            }

            // A plain test that records nothing is no specification
            public class Unrelated : Compliance
            {
                [Fact] public void plain() { }
            }
            """);
        outcome.CompilationErrors.ShouldBeEmpty();

        outcome.WithId("BOBCAT049").ShouldBeEmpty();
    }

    private static GeneratorHarness.RunOutcome run(string specs)
        => GeneratorHarness.Run(SpecificationBodyTests.Usings + SpecificationBodyTests.Domain
                                + SpecificationBodyTests.Vocabulary + SpecAttribute + specs);
}
