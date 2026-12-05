using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#923: every type an interceptor writes is <c>global::</c>-qualified, generic arguments included. The
/// generated file lives in Bobcat's own namespace, so a consumer type in <c>CritterStack.*</c> written unqualified
/// binds to <c>Bobcat.CritterStack</c> (where <c>RecordBuilding</c> lives) and the consumer's build fails with
/// CS0234 inside a file they cannot edit. Found by critterstack's rename from <c>Stoat.*</c>.
/// </summary>
public class QualifiedInterceptorTypeTests
{
    private const string Domain =
        """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Bobcat;

        namespace CritterStack.Coordination.Plans
        {
            public record PlanCommandResult(string Outcome);

            public class Envelope<T>
            {
                public class Body { }
            }
        }

        """;

    private static (string Code, IReadOnlyList<Microsoft.CodeAnalysis.Diagnostic> Errors) generate(string specs)
    {
        var outcome = GeneratorHarness.Run(Domain + specs);
        var code = outcome.GeneratedSource("BobcatStepInterceptors");
        return (code, outcome.CompilationErrors);
    }

    [Fact]
    public void a_generic_return_type_over_a_type_in_a_namespace_named_like_bobcats_compiles()
    {
        var (code, errors) = generate("""
            namespace CritterStack.ProjectedSpecs
            {
                using CritterStack.Coordination.Plans;

                public sealed class FactAttribute : System.Attribute;

                [BobcatFeature("Plans")]
                public class plan_specs
                {
                    [BobcatStep("{command} is sent", Keyword = "When")]
                    public Task<PlanCommandResult> WhenSent(object command) => Task.FromResult(new PlanCommandResult("ok"));

                    [Fact]
                    public async Task a_command_is_answered()
                    {
                        var result = await WhenSent("start");
                    }
                }
            }
            """);

        // CS0234 here before the fix: 'Coordination' does not exist in the namespace 'Bobcat.CritterStack'
        errors.ShouldBeEmpty(code);
        code.ShouldContain("internal static global::System.Threading.Tasks.Task<global::CritterStack.Coordination.Plans.PlanCommandResult> __BobcatStep0(");
    }

    [Fact]
    public void parameters_nested_types_arrays_and_a_generic_declaring_type_are_qualified_all_the_way_down()
    {
        var (code, errors) = generate("""
            namespace CritterStack.ProjectedSpecs
            {
                using CritterStack.Coordination.Plans;

                public sealed class FactAttribute : System.Attribute;

                public abstract class PlanSpecs<T> where T : PlanCommandResult
                {
                    [BobcatStep("the {results} are kept", Keyword = "Given")]
                    public List<PlanCommandResult> Kept(PlanCommandResult[] results, Envelope<PlanCommandResult>.Body body)
                        => new(results);

                    [BobcatStep("{result} is checked", Keyword = "Then")]
                    public Dictionary<string, PlanCommandResult[]> Checked(T result) => new();
                }

                [BobcatFeature("Plans")]
                public class plan_specs : PlanSpecs<PlanCommandResult>
                {
                    [Fact]
                    public void results_are_kept()
                    {
                        Kept(new[] { new PlanCommandResult("ok") }, new Envelope<PlanCommandResult>.Body());
                        Checked(new PlanCommandResult("ok"));
                    }
                }
            }
            """);

        errors.ShouldBeEmpty(code);
        code.ShouldContain("global::System.Collections.Generic.List<global::CritterStack.Coordination.Plans.PlanCommandResult>");
        code.ShouldContain("global::CritterStack.Coordination.Plans.PlanCommandResult[] results");
        code.ShouldContain("global::CritterStack.Coordination.Plans.Envelope<global::CritterStack.Coordination.Plans.PlanCommandResult>.Body body");
        code.ShouldContain("global::System.Collections.Generic.Dictionary<string, global::CritterStack.Coordination.Plans.PlanCommandResult[]>");
        code.ShouldContain("this global::CritterStack.ProjectedSpecs.PlanSpecs<T> __bobcatReceiver");
        code.ShouldNotContain(" CritterStack.");
        code.ShouldNotContain("<CritterStack.");
    }

    [Fact]
    public void the_specification_manifest_qualifies_a_generic_commands_type_arguments()
    {
        // The manifest's CommandType kept the outer global:: and stripped the rest, so a generic command over a
        // CritterStack.* type was the same CS0234 in SpecificationBindings
        var outcome = GeneratorHarness.Run("""
            using System;
            using System.Threading.Tasks;
            using Bobcat;
            using Xunit;

            namespace CritterStack.Coordination.Plans
            {
                public record StartPlan(Guid Id);
                public record Envelope<T>(T Body);
            }

            namespace CritterStack.ProjectedSpecs
            {
                using CritterStack.Coordination.Plans;

                [BobcatFeature("Plans")]
                public class plan_specs
                {
                    protected Task WhenReceived(object message) => Task.CompletedTask;

                    [Fact]
                    public async Task a_plan_starts()
                    {
                        await WhenReceived(new Envelope<StartPlan>(new StartPlan(Guid.Empty)));
                    }
                }
            }
            """);

        var code = outcome.GeneratedSource("BobcatSpecificationBindings");
        outcome.CompilationErrors.ShouldBeEmpty(code);
        code.ShouldContain("typeof(global::CritterStack.Coordination.Plans.Envelope<global::CritterStack.Coordination.Plans.StartPlan>)");
    }
}
