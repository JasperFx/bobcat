using System.Reflection;
using Shouldly;
using GeneratorNaming = Bobcat.Generators.MarkerSpecNaming;

namespace Bobcat.Tests.MarkerSteps;

/// <summary>
/// Pins the generator's copy of the marker lane's naming rules
/// (<c>Bobcat.Generators.MarkerSpecNaming</c>, linked in from Bobcat.Generators) to the runtime's
/// (<see cref="MarkerStepRun"/> over <see cref="MarkerSpecNaming"/>) — issue #110.
/// </summary>
/// <remarks>
/// <para>
/// The generator stamps a projected test's <c>{Feature}/{Scenario}</c> identity at compile time —
/// it has to, because marker comments are erased and nothing at runtime can see them — and the
/// runtime publishes that same string on <c>scenario_finished</c>. If the two derivations drift,
/// the suite loses BOTH halves of what the lane is for, and reports neither: the declared steps
/// are looked up by identity (<c>DeclaredSteps.For(Uid)</c>) so the scenario renders as no steps
/// at all, and the run evidence joins no design-time slice.
/// </para>
/// <para>
/// They HAD drifted. <c>CodeFirstNamingAgreementTests</c> pinned this same generator source, but
/// against the code-first lane's <c>SpecificationFeature</c> — never against the marker lane's
/// runtime — and went out with that lane. Measured across the gap, the generator stripped a
/// <c>Specs</c>/<c>Fixture</c> suffix and Pascal-split where the runtime only swapped underscores
/// (<c>WalletSpecs</c> → "Wallet" vs "WalletSpecs"), and the runtime swapped underscores where
/// the generator did not (<c>rebuilding_projections</c> → "rebuilding projections" vs
/// "rebuilding_projections" — the shape of the suite this lane was built for). The generator's
/// derivation won; see the commit. This test is the thing that would have said so.
/// </para>
/// <para>
/// Same guard as <c>SliceTagParsingAgreementTests</c>,
/// and duplicated for the same reason: Bobcat.Generators is netstandard2.0 and references nothing.
/// </para>
/// </remarks>
public class MarkerSpecNamingAgreementTests
{
    /// <summary>
    /// Class names, exercised as the generator sees them (a string off the syntax tree) and as the
    /// runtime sees them (a <see cref="Type"/>) side by side. Every shape two hand-written
    /// derivations drift on: each strippable suffix, a suffix that is only a prefix of one, the
    /// snake_case an adopted xUnit suite is actually written in, PascalCase, both together, an
    /// acronym, and a name that is nothing but a suffix.
    /// </summary>
    public static TheoryData<string> ClassNames() =>
    [
        "Ordering",
        "WalletSpecs",
        "WalletSpec",
        "WalletSpecification",
        "BookingFixture",
        "Specs",
        "Specification",
        "Specifications",
        "ProjectionRebuildTests",
        "rebuilding_projections",
        "event_projection_scenarios",
        "daemon_with_multi_tenancy",
        "Wallet_Audit",
        "Wallet_AuditSpecs",
        "_leading_underscore",
        "trailing_underscore_",
        "double__underscore",
        "HTTPResponse",
        "HTTPResponseSpecs",
        "HTTP",
        "lowercase",
        "X",
    ];

    [Theory]
    [MemberData(nameof(ClassNames))]
    public void feature_titles_agree_without_an_attribute(string className)
        => GeneratorNaming.FeatureTitle(className, null)
            .ShouldBe(MarkerSpecNaming.FeatureTitle(className, null));

    /// <summary>
    /// Method names. The runtime is reached through <see cref="MarkerStepRun"/> rather than
    /// through <c>MarkerSpecNaming</c> directly, because <c>MarkerStepRun</c> is what actually
    /// mints the published identity and is the thing that must not drift.
    /// </summary>
    public static TheoryData<string> MethodNames() =>
    [
        "runs",
        "a_wallet_is_credited",
        "the_daemon_catches_up",
        "Accepting_an_assignment_twice",
        "EventsThenResponse",
        "HTTPResponseIsReturned",
        // What the scaffolder emits for a curated scenario named "2 proposals". Read with a plain
        // Replace this came back as " 2 proposals" — a leading space, and an identity that joins
        // nothing.
        "_2_proposals",
        "trailing_",
        "double__underscore",
        "X",
    ];

    [Theory]
    [MemberData(nameof(MethodNames))]
    public void scenario_titles_agree(string methodName)
        => GeneratorNaming.ScenarioTitle(methodName)
            .ShouldBe(MarkerStepRun.ScenarioNameFor(methodName));

    /// <summary>
    /// An explicit <c>[BobcatFeature("...")]</c> is honoured verbatim by both, including the empty
    /// and whitespace spellings — the generator takes the attribute's argument off the syntax tree
    /// and the runtime takes it off the attribute instance, and "verbatim" has to mean the same
    /// thing on both sides or a titled suite drifts too.
    /// </summary>
    [Theory]
    [InlineData("Async daemon")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Slashes/and spaces")]
    public void an_explicit_feature_title_is_honoured_verbatim_by_both(string title)
    {
        GeneratorNaming.FeatureTitle("IgnoredClassName", title).ShouldBe(title);
        MarkerSpecNaming.FeatureTitle("IgnoredClassName", title).ShouldBe(title);
    }

    /// <summary>
    /// The whole identity, end to end: the generator's registration key and the runtime's
    /// published <c>Uid</c> for the same class and method. This is the string the join is made of,
    /// so agreeing on the halves is worth nothing if the whole ever differs.
    /// </summary>
    [Theory]
    [InlineData(typeof(WalletSpecs), nameof(WalletSpecs.a_wallet_is_credited))]
    [InlineData(typeof(WalletSpecs), nameof(WalletSpecs.EventsThenResponse))]
    [InlineData(typeof(rebuilding_projections), nameof(rebuilding_projections.the_daemon_catches_up))]
    [InlineData(typeof(TitledByAttribute), nameof(TitledByAttribute.runs))]
    public void the_whole_identity_agrees(Type declaringType, string methodName)
    {
        var attributeTitle = declaringType
            .GetCustomAttribute<BobcatFeatureAttribute>()?.Title;

        var generated =
            GeneratorNaming.FeatureTitle(declaringType.Name, attributeTitle)
            + "/" + GeneratorNaming.ScenarioTitle(methodName);

        var method = declaringType.GetMethod(methodName)!;
        var published =
            MarkerStepRun.FeatureNameFor(method) + "/" + MarkerStepRun.ScenarioNameFor(method);

        published.ShouldBe(generated);
    }

    /// <summary>
    /// bobcat#489: an explicit scenario name means the same thing on both sides -- verbatim when it says
    /// anything, the method name derived when it is null, empty or whitespace.
    /// </summary>
    [Theory]
    [InlineData("a_wallet_is_credited", "A volunteer can't re-confirm, twice")]
    [InlineData("a_wallet_is_credited", "Slashes/and \"quotes\"")]
    [InlineData("a_wallet_is_credited", "  padded  ")]
    [InlineData("a_wallet_is_credited", null)]
    [InlineData("a_wallet_is_credited", "")]
    [InlineData("a_wallet_is_credited", "   ")]
    [InlineData("EventsThenResponse", null)]
    public void an_explicit_scenario_name_agrees(string methodName, string? explicitName)
        => GeneratorNaming.ScenarioTitle(methodName, explicitName)
            .ShouldBe(MarkerSpecNaming.ScenarioTitle(methodName, explicitName));

    /// <summary>
    /// The whole identity again, for a method that names itself: what the generator emits for the
    /// attribute's argument and what the runtime publishes off the attribute instance, through both of
    /// <c>BeginScenario</c>'s shapes -- the <see cref="MethodInfo"/> xUnit hands over, and the type and
    /// method name TUnit hands over.
    /// </summary>
    [Fact]
    public void the_whole_identity_agrees_for_an_explicitly_named_method()
    {
        var method = typeof(WalletSpecs).GetMethod(nameof(WalletSpecs.named_explicitly))!;

        var generated = GeneratorNaming.Identity(
            GeneratorNaming.FeatureTitle(nameof(WalletSpecs), null),
            GeneratorNaming.ScenarioTitle(method.Name, NamedAttribute.Text));

        generated.ShouldBe("Wallet/a wallet can't go below zero -- ever");

        (MarkerStepRun.FeatureNameFor(method) + "/" + MarkerStepRun.ScenarioNameFor(method)).ShouldBe(generated);
        (MarkerStepRun.FeatureNameFor(typeof(WalletSpecs)) + "/"
         + MarkerStepRun.ScenarioNameFor(typeof(WalletSpecs), method.Name)).ShouldBe(generated);
    }

    [Fact]
    public void a_method_that_states_no_name_keeps_its_derived_identity_through_the_type_and_name_shape()
        => MarkerStepRun.ScenarioNameFor(typeof(WalletSpecs), nameof(WalletSpecs.a_wallet_is_credited))
            .ShouldBe("a wallet is credited");

    /// <summary>
    /// The decided derivation, pinned as values rather than only as agreement — two
    /// implementations can agree on the wrong answer, and the acronym case below was the wrong
    /// answer on both sides until this wave ("HTTP sponse", the matched characters deleted by a
    /// <c>" $1"</c> replacement over a two-group alternation).
    /// </summary>
    [Theory]
    [InlineData("WalletSpecs", "Wallet")]
    [InlineData("BookingFixture", "Booking")]
    [InlineData("Ordering", "Ordering")]
    [InlineData("ProjectionRebuildTests", "Projection Rebuild Tests")]
    [InlineData("rebuilding_projections", "rebuilding projections")]
    [InlineData("HTTPResponse", "HTTP Response")]
    public void the_feature_derivation_is_the_decided_one(string className, string expected)
        => MarkerSpecNaming.FeatureTitle(className, null).ShouldBe(expected);

    [Theory]
    [InlineData("a_wallet_is_credited", "a wallet is credited")]
    [InlineData("EventsThenResponse", "Events Then Response")]
    [InlineData("_2_proposals", "2 proposals")]
    public void the_scenario_derivation_is_the_decided_one(string methodName, string expected)
        => MarkerStepRun.ScenarioNameFor(methodName).ShouldBe(expected);

    /// <summary>
    /// bobcat#600: a test inherited from a shared base is the SUBCLASS's specification. The generator
    /// binds it from the subclass's name and its own <c>[BobcatFeature]</c>; the runtime reads the
    /// class the method was reflected from. A base's title is never inherited on either side.
    /// </summary>
    [Theory]
    [InlineData(typeof(TitledTransport))]
    [InlineData(typeof(UntitledTransportCompliance))]
    public void the_whole_identity_agrees_for_an_inherited_test(Type testClass)
    {
        var attributeTitle = testClass.GetCustomAttribute<BobcatFeatureAttribute>(inherit: false)?.Title;

        var generated = GeneratorNaming.Identity(
            GeneratorNaming.FeatureTitle(testClass.Name, attributeTitle),
            GeneratorNaming.ScenarioTitle(nameof(SharedCompliance<int>.can_request_reply)));

        var method = testClass.GetMethod(nameof(SharedCompliance<int>.can_request_reply))!;
        (MarkerStepRun.FeatureNameFor(method) + "/" + MarkerStepRun.ScenarioNameFor(method)).ShouldBe(generated);
        (MarkerStepRun.FeatureNameFor(testClass) + "/"
         + MarkerStepRun.ScenarioNameFor(testClass, method.Name)).ShouldBe(generated);
    }

    /// <summary>
    /// bobcat#600: a generic class's CLR name carries its arity (<c>SharedCompliance`1</c>), source
    /// spells it without one. Neither side lets the backtick reach a title.
    /// </summary>
    [Theory]
    [InlineData("SharedCompliance`1", "Shared Compliance")]
    [InlineData("OrderSpecs`2", "Order")]
    public void generic_arity_never_reaches_a_title(string className, string expected)
    {
        MarkerSpecNaming.FeatureTitle(className, null).ShouldBe(expected);
        GeneratorNaming.FeatureTitle(className, null).ShouldBe(expected);
    }

    [Fact]
    public void a_generic_base_reads_without_its_arity()
        => MarkerSpecNaming.FeatureTitle(typeof(UnmarkedGeneric<int>)).ShouldBe("Unmarked Generic");

    /// <summary>
    /// bobcat#1026: a <c>[BobcatRule]</c> class takes its title from the class around it -- the enclosing class's
    /// <c>[BobcatFeature]</c>, then a base class's, then the enclosing class's name -- the same values
    /// <c>RuleClassTests</c> pins for the generator. A class without the attribute keeps its own name.
    /// </summary>
    [Theory]
    [InlineData(typeof(LoanSpecs.LoanLimit), "Library loans")]
    [InlineData(typeof(OutsideLoanLimit), "Library loans")]
    [InlineData(typeof(LoanSpecs.TitledRule), "Renewals")]
    [InlineData(typeof(UnmarkedOuter.Overdue), "Unmarked Outer")]
    [InlineData(typeof(LoneRule), "Marker Spec Naming Agreement Tests")]
    [InlineData(typeof(LoanSpecs.NoRule), "No Rule")]
    public void a_rule_class_is_titled_by_the_class_around_it(Type testClass, string expected)
    {
        MarkerSpecNaming.FeatureTitle(testClass).ShouldBe(expected);
        MarkerStepRun.FeatureNameFor(testClass.GetMethod(nameof(LoanSpecs.runs))!).ShouldBe(expected);
    }

    [Fact]
    public void a_rule_class_states_its_rule_trimmed()
    {
        MarkerSpecNaming.ClassRule(typeof(LoanSpecs.LoanLimit)).ShouldBe("At most three books");
        MarkerSpecNaming.ClassRule(typeof(LoanSpecs.NoRule)).ShouldBeNull();
    }

    [BobcatFeature("Library loans")]
    public abstract class LoanSpecs
    {
        public void runs() { }

        [BobcatRule("  At most three books  ")]
        public class LoanLimit : LoanSpecs;

        [BobcatFeature("Renewals"), BobcatRule("Twice at most")]
        public class TitledRule : LoanSpecs;

        // bobcat#600 holds: without [BobcatRule], nothing is inherited
        public class NoRule : LoanSpecs;
    }

    [BobcatRule("At most three books")]
    public class OutsideLoanLimit : LoanSpecs;

    public class UnmarkedOuter
    {
        [BobcatRule("Fines")]
        public class Overdue
        {
            public void runs() { }
        }
    }

    [BobcatRule("Alone")]
    public class LoneRule
    {
        public void runs() { }
    }

    [BobcatFeature("Shared compliance")]
    public abstract class SharedCompliance<T>
    {
        public void can_request_reply() { }
    }

    [BobcatFeature("Titled transport")]
    public class TitledTransport : SharedCompliance<int>;

    public class UntitledTransportCompliance : SharedCompliance<string>;

    public class UnmarkedGeneric<T>;

    public class WalletSpecs
    {
        public void a_wallet_is_credited() { }
        public void EventsThenResponse() { }

        [Named]
        public void named_explicitly() { }
    }

    /// <summary>Stands in for <c>[BobcatSpec(Name = "…")]</c>, which lives in Bobcat.Xunit.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class NamedAttribute : Attribute, IExplicitScenarioName
    {
        public const string Text = "a wallet can't go below zero -- ever";

        public string? Name => Text;
    }

    public class rebuilding_projections
    {
        public void the_daemon_catches_up() { }
    }

    [BobcatFeature("Async daemon")]
    public class TitledByAttribute
    {
        public void runs() { }
    }
}
