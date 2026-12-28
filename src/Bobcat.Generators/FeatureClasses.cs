using System.Linq;
using Microsoft.CodeAnalysis;

namespace Bobcat.Generators;

/// <summary>
/// Which classes are features, and their titles, read from symbols (bobcat#1026). Every reader of a projected test's
/// feature title goes through here: the marker-comment specs, the specifications a class inherits, the specification
/// bindings and the step interceptors' identities, so <c>bobcat preview</c>, the manifest and a run agree.
/// </summary>
/// <remarks>
/// <para>
/// <b>A class is a feature when it carries <c>[BobcatFeature]</c> or <c>[BobcatRule]</c> itself.</b> Neither is read
/// as inherited. A rule's class with no <c>[BobcatFeature]</c> of its own takes the title of the nearest enclosing
/// class carrying one, else of the nearest base class carrying one, else the enclosing class's name (its own, when it is
/// not nested). <c>Bobcat.MarkerSpecNaming.FeatureTitle(Type)</c> is the run-time copy of this rule.
/// </para>
/// <para>
/// Attributes are matched by short name, as everywhere in this generator, so a suite that spells them qualified or a
/// test written against a stand-in assembly reads the same.
/// </para>
/// </remarks>
internal static class FeatureClasses
{
    internal const string RuleAttributeName = "BobcatRule";

    /// <summary>Does <paramref name="type"/> itself carry <c>[BobcatFeature]</c> or <c>[BobcatRule]</c>?</summary>
    internal static bool IsMarked(INamedTypeSymbol type)
        => own(type, MarkerCommentSpecs.AttributeName) is not null || own(type, RuleAttributeName) is not null;

    /// <summary>Does <paramref name="type"/> itself carry <c>[BobcatFeature]</c>?</summary>
    internal static bool HasFeature(INamedTypeSymbol type) => own(type, MarkerCommentSpecs.AttributeName) is not null;

    /// <summary>Does <paramref name="type"/> itself carry <c>[BobcatRule]</c>?</summary>
    internal static bool HasRule(INamedTypeSymbol type) => own(type, RuleAttributeName) is not null;

    /// <summary>The feature title of a projected test class, by the rule above.</summary>
    internal static string Title(INamedTypeSymbol type)
    {
        if (own(type, MarkerCommentSpecs.AttributeName) is { } feature)
            return MarkerSpecNaming.FeatureTitle(type.Name, titleOf(feature));

        if (own(type, RuleAttributeName) is null) return MarkerSpecNaming.FeatureTitle(type.Name, null);

        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            if (own(outer, MarkerCommentSpecs.AttributeName) is { } found)
                return MarkerSpecNaming.FeatureTitle(outer.Name, titleOf(found));
        }

        for (var parent = type.BaseType; parent is not null && parent.SpecialType != SpecialType.System_Object; parent = parent.BaseType)
        {
            if (own(parent, MarkerCommentSpecs.AttributeName) is { } found)
                return MarkerSpecNaming.FeatureTitle(parent.Name, titleOf(found));
        }

        return MarkerSpecNaming.FeatureTitle((type.ContainingType ?? type).Name, null);
    }

    /// <summary>The rule <c>[BobcatRule("…")]</c> states on <paramref name="type"/> itself, trimmed, or null.</summary>
    internal static string? RuleOf(INamedTypeSymbol type)
        => own(type, RuleAttributeName)?.ConstructorArguments.FirstOrDefault().Value is string rule && rule.Trim().Length > 0
            ? rule.Trim()
            : null;

    /// <summary>
    /// The nearest base class carrying <c>[BobcatFeature]</c>, for BOBCAT049: a class with tests of its own that only
    /// inherits the attribute.
    /// </summary>
    internal static INamedTypeSymbol? FeatureBase(INamedTypeSymbol type)
    {
        for (var parent = type.BaseType; parent is not null && parent.SpecialType != SpecialType.System_Object; parent = parent.BaseType)
        {
            if (own(parent, MarkerCommentSpecs.AttributeName) is not null) return parent;
        }

        return null;
    }

    private static string? titleOf(AttributeData feature) => feature.ConstructorArguments.FirstOrDefault().Value as string;

    private static AttributeData? own(INamedTypeSymbol type, string shortName)
        => type.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass is { } c && MarkerCommentSpecs.ShortName(c.Name) == shortName);
}
