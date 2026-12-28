using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#1026: BOBCAT049, a class with test methods of its own whose <c>[BobcatFeature]</c> is only on a base class.
/// </summary>
/// <remarks>
/// <para>
/// <c>[BobcatFeature]</c> is not inherited, deliberately (bobcat#600: a subclass of a shared test base is its own
/// feature). The runtime records such a class's tests all the same, because xUnit's assembly-wide hook asks whether the
/// class is a feature with inheritance, so the specifications run and pass. But nothing at compile time lists them:
/// they are missing from <c>bobcat preview</c>, the spec manifest and the Event Model, and nothing said so.
/// </para>
/// <para>
/// <b>Only a class that declares tests itself.</b> A bodyless subclass of a shared base (Wolverine's
/// <c>TransportCompliance&lt;T&gt;</c>) inherits its tests and is bound by <see cref="InheritedSpecs"/> under its own
/// name, so it loses nothing. An abstract class's tests run only under its subclasses, so it is not reported either.
/// </para>
/// </remarks>
internal static class InheritedFeatures
{
    public static bool IsCandidate(SyntaxNode node)
        => node is ClassDeclarationSyntax { BaseList: not null } declaration
           && !declaration.Modifiers.Any(m => m.IsKind(SyntaxKind.AbstractKeyword) || m.IsKind(SyntaxKind.StaticKeyword))
           && declaration.Members.OfType<MethodDeclarationSyntax>().Any(MarkerCommentSpecs.IsTestMethod);

    /// <summary>The class name to report, the base carrying <c>[BobcatFeature]</c> and that base's title; or null.</summary>
    public static (Location Location, string Class, string Base, string Title)? Check(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        var declaration = (ClassDeclarationSyntax)ctx.Node;
        if (ctx.SemanticModel.GetDeclaredSymbol(declaration, ct) is not INamedTypeSymbol type) return null;
        if (type.IsAbstract || FeatureClasses.IsMarked(type)) return null;

        // One report per class, however many partial declarations it has
        var first = type.DeclaringSyntaxReferences.FirstOrDefault();
        if (first is not null && (first.SyntaxTree != declaration.SyntaxTree || first.Span != declaration.Span)) return null;

        if (FeatureClasses.FeatureBase(type) is not { } featureBase) return null;

        // Only when one of its own tests is a specification: something opens a recording around it
        var compilation = ctx.SemanticModel.Compilation;
        var classOpens = InheritedSpecs.OpensRecordingFor(type, compilation);
        if (!declaration.Members.OfType<MethodDeclarationSyntax>()
                .Any(m => MarkerCommentSpecs.IsTestMethod(m) && (classOpens || MarkerCommentSpecs.HasScenarioAttribute(m)))) return null;

        return (declaration.Identifier.GetLocation(), type.Name, featureBase.Name, FeatureClasses.Title(featureBase));
    }
}
