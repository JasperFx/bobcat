namespace Bobcat;

/// <summary>
/// Marks a test class whose methods project into the Bobcat model (issue #110). The steps come
/// from marker comments in the bodies and from calls to <see cref="BobcatStepAttribute"/> helpers.
/// </summary>
/// <remarks>
/// Deliberately carries no reference to any test framework: the generator matches xUnit, TUnit and
/// NUnit test methods by attribute NAME, because Bobcat cannot depend on a runner it is trying to
/// be neutral about. The runner-specific piece — opening and closing a scenario around each test —
/// lives in the adapter package for that runner.
/// </remarks>
[AttributeUsage(AttributeTargets.Class)]
public sealed class BobcatFeatureAttribute : Attribute
{
    public BobcatFeatureAttribute(string? title = null) => Title = title;

    /// <summary>The feature title; the class name, prettified, when null.</summary>
    public string? Title { get; }
}

/// <summary>
/// States the Example Mapping rule for every specification in a class (bobcat#1026, new in 1.6.0): a class per rule,
/// each one part of the feature around it.
/// </summary>
/// <remarks>
/// <para>
/// <b>The feature comes from the class around it.</b> A class carrying this and no <see cref="BobcatFeatureAttribute"/>
/// of its own takes its feature title from the <c>[BobcatFeature]</c> of the class it is nested in, else from the
/// <c>[BobcatFeature]</c> of a base class. With neither, the title is the enclosing class's name (or its own, when it is
/// not nested) read as a sentence. So the specifications of several rule classes share one feature, and a
/// specification moved into one keeps its <c>{Feature}/{Scenario}</c> identity.
/// </para>
/// <para>
/// <b>A specification's own rule wins</b>: <c>[BobcatSpec(Rule = "…")]</c> or a method-level
/// <c>[BobcatSlice(Rule = "…")]</c>. This attribute is the class's rule, the same claim as a class-level
/// <c>[BobcatSlice(Rule = "…")]</c>, and wins over that one when a class states both.
/// </para>
/// <para>
/// <see cref="BobcatFeatureAttribute"/> is still never inherited, so no identity moves for a class that does not carry
/// this. A class with test methods of its own that only inherits <c>[BobcatFeature]</c> is BOBCAT049.
/// </para>
/// <code>
/// [BobcatFeature("Library loans")]
/// public abstract class LoanSpecs
/// {
///     [BobcatRule("A member can have at most three books on loan")]
///     public class LoanLimit : LoanSpecs
///     {
///         [BobcatSpec] public void a_fourth_book_is_refused() { }
///     }
/// }
/// </code>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class BobcatRuleAttribute : Attribute
{
    public BobcatRuleAttribute(string rule) => Rule = rule;

    /// <summary>The rule, as the model declares it: trimmed, otherwise matched exactly.</summary>
    public string Rule { get; }
}

/// <summary>
/// An attribute on a projected test method that states the scenario part of its
/// <c>{Feature}/{Scenario}</c> identity outright (bobcat#489), instead of having it read off the
/// method name. <c>Bobcat.Xunit</c>'s <c>[BobcatSpec(Name = "…")]</c> implements it.
/// </summary>
/// <remarks>
/// <para>
/// <b>An interface, not an attribute in core,</b> because the attribute a test already carries is the
/// runner's own — <c>[BobcatSpec]</c> IS xUnit's <c>[Fact]</c> — and core cannot reference a runner. The
/// runtime finds the name through this; the generator finds it by attribute name and the
/// <c>Name</c> argument, the way it reads <c>Pending</c>, and <c>MarkerSpecNamingAgreementTests</c>
/// keeps the two derivations together.
/// </para>
/// <para>
/// Two things it is for: telling apart two specifications whose method names would otherwise give
/// them the same identity (BOBCAT036), and an identity a method name cannot spell -- an apostrophe, a
/// dash, a comma.
/// </para>
/// </remarks>
public interface IExplicitScenarioName
{
    /// <summary>The scenario title, verbatim. Null, empty or whitespace means "derive it from the method name".</summary>
    string? Name { get; }
}

/// <summary>
/// Binds a projected test — a class or a single test method — to an Event Modeling slice
/// (issue #324).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> A slice whose right test is a plain xUnit or TUnit test used to be
/// invisible on the Event Model: <see cref="BobcatFeatureAttribute"/> renders the test as a
/// readable specification, but carried no slice identity, so the slice stayed unbound however green
/// the test was, and no spec-identity gate could join it.
/// </para>
/// <para>
/// <b>Binding, not roles.</b> This says WHICH slice the test is evidence for. What the slice's command,
/// events, aggregates, read models and messages are comes off the scenario vocabulary the test calls —
/// methods carrying <see cref="EventModelRoleAttribute"/> (bobcat#462). Nothing on this attribute
/// states a role.
/// </para>
/// <para>
/// <b>Prefer <see cref="SliceType"/>.</b> It means exactly <c>SliceName = type.Name</c> — no suffix
/// stripping, nothing inferred — so it is rename-safe AND the type survives to the generator, where
/// a string does not. Reach for <see cref="SliceName"/> when no type bears the slice's name, which
/// is every Automation slice: its handler is <c>{Slice}Handler</c> and there is no command type at
/// all.
/// </para>
/// <code>
/// [BobcatFeature("Booking appointments")]
/// [BobcatSlice(SliceType = typeof(ConfirmAppointment), Domain = "Scheduling", Chapter = "BookingAppointments")]
/// public class BookingSpecs
/// {
///     [Fact, BobcatScenario]
///     [BobcatSlice(SliceName = "ProposeHomeCheckAppointment", Pattern = "Automation")]
///     public async Task an_accepted_assignment_proposes_a_visit() { }
/// }
/// </code>
/// <para>
/// A method-level attribute REPLACES the class's for that test, which is how one class covers
/// several slices. It replaces rather than overrides: a rebinding is a whole binding, so a test
/// that wants the class's <see cref="Domain"/> as well restates it. Otherwise rebinding to another
/// slice would stamp this class's groupings onto a slice that already has its own.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class BobcatSliceAttribute : Attribute
{
    /// <summary>The slice name — the merge key the whole pipeline folds on.</summary>
    public string? SliceName { get; set; }

    /// <summary>
    /// The type whose <c>Name</c> IS the slice name, for the 16-in-19 case where one exists: a
    /// Command slice's command record, a View slice's read model.
    /// </summary>
    public Type? SliceType { get; set; }

    /// <summary>Groups slices into sub-diagrams, mirroring the model's <c>domain:</c>.</summary>
    public string? Domain { get; set; }

    /// <summary>The board chapter, mirroring the model's <c>chapter:</c> (issue #298).</summary>
    public string? Chapter { get; set; }

    /// <summary>
    /// The slice's Event Modeling pattern, for the same reason <c>@pattern:</c> exists (issue
    /// #323): a projected test's shape cannot express Automation or Translation, and guessing
    /// Command disagrees with a model that knows better. One of
    /// Command | View | Automation | Translation.
    /// </summary>
    public string? Pattern { get; set; }

    /// <summary>
    /// Who or what triggers the slice — the label on the trigger at the head of the slice
    /// (bobcat#463): <c>"the volunteer"</c>, <c>"the nightly sweep"</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A method's wins over its class's, whatever order the tests fold in</b> — the #258 rule, found
    /// when one feature-level line put a wrong trigger on nine of a chapter's ten slices. So state it on the
    /// class only when every slice the class binds shares the trigger, and per method otherwise. A
    /// method-level attribute that sets <em>only</em> this keeps the class's slice binding; one that rebinds
    /// the slice replaces the class's binding whole, trigger included.
    /// </para>
    /// <para>
    /// The trigger's <em>kind</em> (HTTP, message handler, …) is not stated here: it is derived from the
    /// act, through <see cref="EventModelTriggerAttribute"/> on the vocabulary method the test calls.
    /// </para>
    /// </remarks>
    public string? TriggeredBy { get; set; }

    /// <summary>
    /// The Example Mapping rule the specifications claim (bobcat#575): <c>"Cannot withdraw more than the
    /// balance"</c>. On a class it is the default for every test in it; a method's own <c>Rule</c> wins.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A rule is a sentence the model declares (<c>model.Command&lt;WithdrawFunds&gt;().Rule("…")</c>) and a
    /// specification claims, and the two meet by text: trimmed, otherwise exact. A claim the slice does not declare
    /// is an <c>UndeclaredRule</c> hotspot once the slice declares any rule, which is how a typo shows up; a declared
    /// rule nothing claims is an <c>UnclaimedRule</c> hotspot.
    /// </para>
    /// <para>
    /// <b>The class default follows the class's slice.</b> A method that states no rule takes the class's, unless it
    /// binds another slice than the class does: a rule belongs to its slice. A method-level attribute that sets only
    /// this (or only it and <see cref="TriggeredBy"/>) keeps the class's slice binding.
    /// </para>
    /// <para>
    /// <b>A rule is a claim, not a grouping in code.</b> Nothing in a specification's identity comes from its rule. To
    /// state a rule once for several specifications, put them in a class carrying <see cref="BobcatRuleAttribute"/>,
    /// which takes its feature title from the class around it (bobcat#1026).
    /// </para>
    /// </remarks>
    public string? Rule { get; set; }
}

/// <summary>
/// The legacy spelling of a projected step. Prefer <see cref="StepAttribute"/> and its
/// Given/When/Then/Check subclasses, which now do the same job in both authoring lanes.
/// </summary>
/// <remarks>
/// <para>
/// This is the higher-leverage half of the marker-comment style. Marker comments are per-test
/// work; an attribute on a shared helper renders every test that calls it. Marten's
/// <c>DaemonContext</c> is the motivating case: decorating eight helpers renders hundreds of
/// existing tests with no test file touched at all.
/// </para>
/// <para>
/// <b>Text is a template.</b> <c>{threads}</c> binds to the parameter of that name at the call
/// site, so <c>PublishMultiThreaded(3)</c> renders as "the events are published on 3 threads".
/// An unbound placeholder is left as written rather than guessed at.
/// </para>
/// <para>
/// <b>The method must be reachable from a static class in the same assembly</b> — internal or
/// public, never protected. The generated interceptor is an extension method, which is a
/// requirement of the interceptor feature rather than a choice, and an extension method cannot
/// see a protected member.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BobcatStepAttribute : StepAttribute
{
    public BobcatStepAttribute(string text) : base(text) => Text = text;

    /// <summary>The step's text. The same value as <see cref="StepAttribute.Expression"/>.</summary>
    public string Text { get; }

    /// <summary>Given / When / Then, when the text alone does not say. Optional.</summary>
    public new string? Keyword { get; set; }
}
