using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#987: a step called from a specification class's own setup (BOBCAT048), which the runner runs
/// before the scenario opens.
/// </summary>
/// <remarks>
/// <para>
/// The constructor is where an xUnit author puts an arrangement several tests share. A step there records
/// nothing: it is missing from the run's output and from <c>bobcat preview</c>, and a wrong
/// <c>SpecAssert</c> inside it has no scenario to fail, so the test passes. Being silent outside a scenario is
/// deliberate at run time, because a helper is called from places that are not specifications. Here the
/// compiler can see that this one was meant for a specification.
/// </para>
/// <para>
/// <b>Only setup that every runner runs outside the scenario:</b> the constructor and the initializers of
/// instance fields and properties, and xUnit's <c>IAsyncLifetime.InitializeAsync</c>. Setup methods
/// (<c>[SetUp]</c>, <c>[Before(Test)]</c>, <c>[TestInitialize]</c>) are left alone, because where they fall
/// relative to the scenario is their runner's business. A fixture is not a specification class and is never
/// reported, nor is a call inside a lambda or local function, which runs whenever something calls it.
/// </para>
/// </remarks>
internal static class SetupSteps
{
    public static bool IsCandidate(SyntaxNode node)
        => node is InvocationExpressionSyntax invocation && setupOf(invocation) != null;

    /// <summary>The call site to report, the step's name and the setup it is in; or null.</summary>
    public static (Location Location, string Method, string Setup)? Check(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        var invocation = (InvocationExpressionSyntax)ctx.Node;
        var compilation = ctx.SemanticModel.Compilation;
        if (!StepCallCandidates.MightBeStep(invocation, compilation, ct)) return null;
        if (setupOf(invocation) is not { } setup) return null;

        if (invocation.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } declaration) return null;
        if (ctx.SemanticModel.GetDeclaredSymbol(declaration, ct) is not INamedTypeSymbol type) return null;
        if (setup == initializeAsync && !type.AllInterfaces.Any(isXunitLifetime)) return null;

        StepCallCandidates.Binding(compilation);
        if (ctx.SemanticModel.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method) return null;

        // Only what records a step: a vocabulary method with nothing but an Event Model role loses nothing here.
        var definition = (method.ReducedFrom ?? method).OriginalDefinition;
        if (StepAttributes.On(definition) is null && StepAttributes.StepTextOn(method) is null) return null;

        if (!runsSpecifications(type, compilation, ct)) return null;

        var location = invocation.Expression is MemberAccessExpressionSyntax member
            ? member.Name.GetLocation()
            : invocation.Expression.GetLocation();

        return (location, method.Name, setup);
    }

    private const string initializeAsync = "InitializeAsync";

    /// <summary>Which setup the call sits directly in, in the words the message uses, or null.</summary>
    private static string? setupOf(InvocationExpressionSyntax invocation)
    {
        foreach (var node in invocation.Ancestors())
        {
            switch (node)
            {
                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax:
                    return null;
                case ConstructorDeclarationSyntax constructor:
                    return isStatic(constructor.Modifiers) ? null : "the constructor";
                case FieldDeclarationSyntax field:
                    return isStatic(field.Modifiers) ? null : "a field initializer";
                case EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property }:
                    return isStatic(property.Modifiers) ? null : "a property initializer";
                case MethodDeclarationSyntax method:
                    return method.Identifier.ValueText == initializeAsync && method.ParameterList.Parameters.Count == 0
                        ? initializeAsync
                        : null;
                case MemberDeclarationSyntax:
                    return null;
            }
        }

        return null;
    }

    private static bool isStatic(SyntaxTokenList modifiers)
        => modifiers.Any(m => m.ValueText == "static");

    private static bool isXunitLifetime(INamedTypeSymbol type)
        => type.Name == "IAsyncLifetime" && type.ContainingNamespace?.ToDisplayString() == "Xunit";

    /// <summary>
    /// The class runs specifications of its own or a base's, or some class in this compilation that derives
    /// from it does — the shape where a shared base arranges and its subclasses assert.
    /// </summary>
    private static bool runsSpecifications(INamedTypeSymbol type, Compilation compilation, CancellationToken ct)
    {
        if (InheritedSpecs.RunsSpecifications(type, compilation)) return true;
        if (type.IsSealed) return false;

        return typesIn(compilation.Assembly.GlobalNamespace, ct)
            .Any(candidate => derivesFrom(candidate, type) && InheritedSpecs.RunsSpecifications(candidate, compilation));
    }

    private static bool derivesFrom(INamedTypeSymbol candidate, INamedTypeSymbol type)
    {
        for (var current = candidate.BaseType; current != null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, type.OriginalDefinition)) return true;
        }

        return false;
    }

    private static IEnumerable<INamedTypeSymbol> typesIn(INamespaceOrTypeSymbol container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        foreach (var member in container.GetMembers().OfType<INamespaceOrTypeSymbol>())
        {
            if (member is INamedTypeSymbol type) yield return type;
            foreach (var nested in typesIn(member, ct)) yield return nested;
        }
    }
}
