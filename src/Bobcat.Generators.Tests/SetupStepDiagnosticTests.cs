using Microsoft.CodeAnalysis;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#987: a step in a specification class's own setup runs before the scenario opens, so it is in no
/// specification and a wrong inside it fails nothing. BOBCAT048 at the call.
/// </summary>
public class SetupStepDiagnosticTests
{
    private static IReadOnlyList<Diagnostic> reported(string body)
        => GeneratorHarness.Run(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Bobcat;

            namespace Xunit
            {
                public interface IAsyncLifetime { ValueTask InitializeAsync(); }
                public class FactAttribute : Attribute;
            }

            namespace Specs
            {
                using Xunit;

                public class BobcatScenarioAttribute : Attribute;
                public class BobcatSpecAttribute : FactAttribute;

                public class Steps
                {
                    [Given("a paid order")]
                    public int APaidOrder() => 1;

                    public int NotAStep() => 1;
                }

                {{body}}
            }
            """).WithId("BOBCAT048").ToList();

    [Fact]
    public void a_step_in_the_constructor_is_reported_at_the_call()
    {
        var warning = reported("""
            public class Orders
            {
                public Orders() { new Steps().APaidOrder(); new Steps().NotAStep(); }
                [BobcatSpec] public void a_test() { new Steps().APaidOrder(); }
            }
            """).ShouldHaveSingleItem();

        warning.Severity.ShouldBe(DiagnosticSeverity.Warning);
        warning.GetMessage().ShouldStartWith(
            "The step 'APaidOrder' is called from the constructor, which runs before the specification starts.");
        warning.Location.SourceTree!.GetText().ToString(warning.Location.SourceSpan).ShouldBe("APaidOrder");
    }

    [Theory]
    [InlineData("private readonly int _order = new Steps().APaidOrder();", "a field initializer")]
    [InlineData("public int Order { get; } = new Steps().APaidOrder();", "a property initializer")]
    [InlineData("public ValueTask InitializeAsync() { new Steps().APaidOrder(); return default; }", "InitializeAsync")]
    public void every_setup_that_runs_first_is_reported(string member, string setup)
        => reported($$"""
            [BobcatScenario]
            public class Orders : IAsyncLifetime
            {
                {{member}}
                {{(setup == "InitializeAsync" ? "" : "public ValueTask InitializeAsync() => default;")}}
                [Fact] public void a_test() { }
            }
            """).ShouldHaveSingleItem().GetMessage().ShouldContain($"is called from {setup},");

    [Fact]
    public void a_shared_base_whose_subclass_runs_the_specifications_is_reported()
        => reported("""
            public abstract class PaidOrder<T> { protected PaidOrder() { new Steps().APaidOrder(); } }
            public class Cancelling : PaidOrder<int> { [BobcatSpec] public void a_test() { } }
            """).ShouldHaveSingleItem();

    [Fact]
    public void a_class_inheriting_its_specifications_is_reported()
        => reported("""
            public abstract class Shared { [BobcatSpec] public void a_test() { } }
            public class Orders : Shared { public Orders() { new Steps().APaidOrder(); } }
            """).ShouldHaveSingleItem();

    [Theory]
    // A fixture, and a class whose tests are not specifications
    [InlineData("public class Fixture : IAsyncLifetime { public Fixture() { new Steps().APaidOrder(); } public ValueTask InitializeAsync() { new Steps().APaidOrder(); return default; } }")]
    [InlineData("public class Plain { public Plain() { new Steps().APaidOrder(); } [Fact] public void a_test() { } }")]
    // Runs when something calls it, not during setup
    [InlineData("public class Orders { private readonly Action _later = () => new Steps().APaidOrder(); public Orders() { void later() => new Steps().APaidOrder(); _later = later; } [BobcatSpec] public void a_test() { } }")]
    // Once per class rather than per specification, and an InitializeAsync that is nobody's hook
    [InlineData("public class Orders { static Orders() { new Steps().APaidOrder(); } [BobcatSpec] public void a_test() { } }")]
    [InlineData("public class Orders { public void InitializeAsync() { new Steps().APaidOrder(); } [BobcatSpec] public void a_test() { } }")]
    public void nothing_else_is(string body) => reported(body).ShouldBeEmpty();
}
