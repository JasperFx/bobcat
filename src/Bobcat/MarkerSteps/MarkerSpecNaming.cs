using System.Reflection;
using System.Text.RegularExpressions;

namespace Bobcat;

/// <summary>
/// How a projected test's <c>{Feature}/{Scenario}</c> identity is derived from its class and
/// method names (issue #110).
/// </summary>
/// <remarks>
/// <para>
/// <b>The identity is a join, so it has a twin.</b> The generator stamps this same identity at
/// compile time — it has to, because marker comments are erased and
/// <c>MarkerCommentSpecs</c> is the only thing that ever sees them — and the runtime publishes it
/// on <c>scenario_finished</c>. <c>Bobcat.Generators.MarkerSpecNaming</c> is that copy, kept
/// separate only because the generator is netstandard2.0 and references nothing.
/// <c>MarkerSpecNamingAgreementTests</c> pins the two together; without it a divergence is
/// entirely silent, and costs a projected suite both its rendered steps
/// (<see cref="DeclaredSteps.For"/> is keyed on this string) and its place on the Event Model.
/// </para>
/// </remarks>
public static partial class MarkerSpecNaming
{
    private static readonly string[] titleSuffixes = { "Specification", "Specs", "Spec", "Fixture" };

    /// <summary>The feature title: <c>[BobcatFeature]</c>'s title, else the class name derived.</summary>
    /// <remarks>
    /// <para>
    /// The attribute is read off <paramref name="testClass"/> itself, never inherited (bobcat#600): a
    /// subclass of a shared test base is its own feature, and a base's title reaching every subclass
    /// would collapse them back into one. The generator reads the class's own attribute list, which is
    /// the same rule.
    /// </para>
    /// <para>
    /// A class carrying <see cref="BobcatRuleAttribute"/> and no <c>[BobcatFeature]</c> of its own (bobcat#1026) takes
    /// its title from the class around it: the nearest enclosing class's <c>[BobcatFeature]</c>, else the nearest base
    /// class's, else the enclosing class's name (its own, when not nested). The generator's
    /// <c>FeatureClasses.Title</c> is the copy of this that has to agree.
    /// </para>
    /// </remarks>
    public static string FeatureTitle(Type? testClass)
    {
        if (testClass is null) return FeatureTitle("Specifications", null);

        if (testClass.GetCustomAttribute<BobcatFeatureAttribute>(inherit: false) is { } own)
            return FeatureTitle(testClass.Name, own.Title);

        if (!testClass.IsDefined(typeof(BobcatRuleAttribute), inherit: false))
            return FeatureTitle(testClass.Name, null);

        for (var outer = testClass.DeclaringType; outer is not null; outer = outer.DeclaringType)
        {
            if (outer.GetCustomAttribute<BobcatFeatureAttribute>(inherit: false) is { } feature)
                return FeatureTitle(outer.Name, feature.Title);
        }

        for (var parent = testClass.BaseType; parent is not null && parent != typeof(object); parent = parent.BaseType)
        {
            if (parent.GetCustomAttribute<BobcatFeatureAttribute>(inherit: false) is { } feature)
                return FeatureTitle(parent.Name, feature.Title);
        }

        return FeatureTitle((testClass.DeclaringType ?? testClass).Name, null);
    }

    /// <summary>The rule <see cref="BobcatRuleAttribute"/> states for <paramref name="testClass"/>, trimmed, or null.</summary>
    public static string? ClassRule(Type? testClass)
        => testClass?.GetCustomAttribute<BobcatRuleAttribute>(inherit: false)?.Rule?.Trim() is { Length: > 0 } rule
            ? rule
            : null;

    /// <summary>
    /// The feature title for a class name: the attribute's value when one is present, otherwise
    /// the class name with one <c>Specification</c>/<c>Specs</c>/<c>Spec</c>/<c>Fixture</c>
    /// suffix removed and the rest read as a sentence.
    /// </summary>
    public static string FeatureTitle(string className, string? attributeTitle)
    {
        if (attributeTitle != null) return attributeTitle;

        var name = WithoutArity(className);
        foreach (var suffix in titleSuffixes)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        return Prettify(name);
    }

    /// <summary>
    /// A class name without the generic arity a CLR type name carries (<c>TransportCompliance`1</c>):
    /// source spells it without one, so the generator never sees it, and a backtick in a title is
    /// nothing a reader wrote (bobcat#600).
    /// </summary>
    public static string WithoutArity(string className)
    {
        var tick = className.IndexOf('`');
        return tick > 0 ? className[..tick] : className;
    }

    /// <summary>
    /// The scenario title: the explicit name the test states (<c>[BobcatSpec(Name = "…")]</c>,
    /// bobcat#489) when it states one, else the method name read as a sentence.
    /// </summary>
    public static string ScenarioTitle(MethodInfo method) => ScenarioTitle(method.Name, ExplicitNameOf(method));

    /// <summary>
    /// The scenario title for a test a runner identifies by type and method name, for a runner that
    /// hands out no <see cref="MethodInfo"/> (TUnit). The explicit name is looked up on the method of
    /// that name, so both shapes of <c>BeginScenario</c> mint the same identity.
    /// </summary>
    public static string ScenarioTitle(Type? declaringType, string methodName)
        => ScenarioTitle(methodName, ExplicitNameOf(declaringType, methodName));

    /// <summary>The scenario title for a bare method name: the method name read as a sentence.</summary>
    public static string ScenarioTitle(string methodName) => Prettify(methodName);

    /// <summary>
    /// The scenario title for a method name and the explicit name it may carry (bobcat#489): the
    /// name verbatim, or the method name read as a sentence when there is none. A null, empty or
    /// all-whitespace name is no name. The generator holds the copy of this that has to agree.
    /// </summary>
    public static string ScenarioTitle(string methodName, string? explicitName)
        => explicitName is { } name && name.Trim().Length > 0 ? name : Prettify(methodName);

    /// <summary>
    /// The explicit scenario name on a test method — any attribute implementing
    /// <see cref="IExplicitScenarioName"/>, which is how <c>Bobcat.Xunit</c>'s <c>[BobcatSpec]</c> reaches
    /// core without core referencing a runner. Null when the method states none.
    /// </summary>
    public static string? ExplicitNameOf(MethodInfo? method)
        => method?.GetCustomAttributes(inherit: true)
            .OfType<IExplicitScenarioName>()
            .Select(x => x.Name)
            .FirstOrDefault(name => name is { } value && value.Trim().Length > 0);

    /// <summary>
    /// The explicit scenario name on the method <paramref name="methodName"/> of
    /// <paramref name="declaringType"/>, inherited methods included. An overload that names itself wins
    /// over one that does not; two overloads naming themselves differently is the duplicate-identity
    /// case BOBCAT036 refuses at build time, so the first is as good an answer as any.
    /// </summary>
    public static string? ExplicitNameOf(Type? declaringType, string methodName)
    {
        if (declaringType is null) return null;

        const BindingFlags everything =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        return declaringType.GetMethods(everything)
            .Where(method => method.Name == methodName)
            .Select(ExplicitNameOf)
            .FirstOrDefault(name => name is not null);
    }

    /// <summary>
    /// A C# identifier as the sentence it was standing in for. Underscores are how a test method
    /// spells a space; PascalCase is how the other half of the world spells one.
    /// </summary>
    /// <remarks>
    /// Underscores win when both are present, and empty segments are dropped rather than left as
    /// leading or doubled spaces — <c>_2_proposals</c>, which is what the scaffolder emits for a
    /// scenario named "2 proposals", has to come back as "2 proposals" and not " 2 proposals".
    /// </remarks>
    public static string Prettify(string name)
        => name.Contains('_')
            ? string.Join(" ", name.Split('_', StringSplitOptions.RemoveEmptyEntries))
            : PascalCaseToTitle(name);

    /// <summary>Spaces before capitals: <c>EventsThenResponse</c> → "Events Then Response".</summary>
    /// <remarks>
    /// The replacement is <c>" $1$2"</c>, not <c>" $1"</c>. The second alternation captures into
    /// group 2 — an acronym boundary such as the "Re" of <c>HTTPResponse</c> — so <c>" $1"</c>
    /// substituted the empty string for it and DELETED the matched characters: "HTTP sponse".
    /// </remarks>
    public static string PascalCaseToTitle(string name)
        => pascalCaseSplitter().Replace(name, " $1$2").Trim();

    [GeneratedRegex(@"(?<=[a-z])([A-Z])|(?<=[A-Z])([A-Z][a-z])")]
    private static partial Regex pascalCaseSplitter();
}
