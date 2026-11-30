using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using Xunit.v3;

namespace Bobcat.Xunit;

/// <summary>
/// One attribute for a projected xUnit specification (issue #403): it IS the
/// <see cref="FactAttribute"/>, it opens the scenario recording the way
/// <see cref="BobcatScenarioAttribute"/> does, and it carries the Event Modeling slice binding
/// <see cref="BobcatSliceAttribute"/> carries.
/// </summary>
/// <remarks>
/// <para>
/// Three attributes became one:
/// </para>
/// <code>
/// // Before
/// [Fact, BobcatSlice(SliceType = typeof(ConfirmAppointment))]   // plus [BobcatScenario] on the class
///
/// // After
/// [BobcatSpec(typeof(ConfirmAppointment))]
/// </code>
/// <para>
/// <b>Why it can be both a Fact and a before/after hook.</b> xUnit v3 collects test-bracket hooks
/// by the <see cref="IBeforeAfterTestAttribute"/> INTERFACE, not only from the
/// <c>BeforeAfterTestAttribute</c> base class — and those two are siblings, both deriving straight
/// from <see cref="Attribute"/>, so inheriting from both was never an option. Implementing the
/// interface on a <see cref="FactAttribute"/> subclass is what collapses the pair. Verified against
/// xunit.v3 3.2.2 rather than assumed: it is an undocumented-enough detail that
/// <c>BobcatSpecTests</c> pins it.
/// </para>
/// <para>
/// <b>The caller parameters are re-declared and forwarded, and that is not optional.</b>
/// <see cref="FactAttribute"/>'s only constructor is
/// <c>(​[CallerFilePath] string?, [CallerLineNumber] int)</c>, and the compiler fills those in at
/// the call site it sees. A subclass that calls <c>base()</c> without re-declaring them hands the
/// base <b>its own</b> file and line — this file, the line of the <c>base</c> call — so every test
/// in a suite reports the same source location and IDE test navigation lands on the attribute
/// instead of the test. Measured, not reasoned about: forwarding gives the line where
/// <c>[BobcatSpec]</c> is written, exactly as <c>[Fact]</c> does; forgetting gives the line of the
/// <c>base</c> call in the attribute's own source file.
/// </para>
/// <para>
/// <b>It implies <see cref="BobcatScenarioAttribute"/>, which is what closes the BOBCAT028 trap.</b>
/// A class binding a slice with no recording open reaches the Event Model as no specification at
/// all — green tests, an unbound slice, and a diagnostic to explain it. The attribute that claims
/// the slice is now the attribute that opens the recording, so the two cannot come apart.
/// </para>
/// <para>
/// <b>Unsealed, on purpose.</b> <c>[PostgresFact]</c> in this repository is the shape to expect:
/// a suite that gates on an environment subclasses its fact attribute. A subclass of this one
/// inherits the caller-parameter obligation above and must forward them in turn.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
[XunitTestCaseDiscoverer(typeof(BobcatSpecDiscoverer))]
public class BobcatSpecAttribute : FactAttribute, IBeforeAfterTestAttribute, ITraitAttribute, IExplicitScenarioName, IDeclaresLifecycle
{
    // Armed when the runner instantiates the attribute, which is during discovery and so before any
    // fixture or host startup can throw (bobcat#539).
    static BobcatSpecAttribute() => SpecEnvironment.Arm();

    /// <param name="sourceFilePath">Filled in by the compiler; never pass this.</param>
    /// <param name="sourceLineNumber">Filled in by the compiler; never pass this.</param>
    public BobcatSpecAttribute(
        [CallerFilePath] string? sourceFilePath = null,
        [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
    }

    /// <param name="sliceType">
    /// The type whose <c>Name</c> IS the slice name — a Command slice's command record, a View
    /// slice's read model. Means exactly <see cref="SliceName"/><c> = sliceType.Name</c>: no suffix
    /// stripping, nothing inferred.
    /// </param>
    /// <param name="sourceFilePath">Filled in by the compiler; never pass this.</param>
    /// <param name="sourceLineNumber">Filled in by the compiler; never pass this.</param>
    public BobcatSpecAttribute(
        Type sliceType,
        [CallerFilePath] string? sourceFilePath = null,
        [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
        => SliceType = sliceType;

    /// <inheritdoc cref="BobcatSliceAttribute.SliceName"/>
    public string? SliceName { get; set; }

    /// <inheritdoc cref="BobcatSliceAttribute.SliceType"/>
    public Type? SliceType { get; set; }

    /// <inheritdoc cref="BobcatSliceAttribute.Domain"/>
    public string? Domain { get; set; }

    /// <inheritdoc cref="BobcatSliceAttribute.Chapter"/>
    public string? Chapter { get; set; }

    /// <inheritdoc cref="BobcatSliceAttribute.Pattern"/>
    public string? Pattern { get; set; }

    /// <inheritdoc cref="BobcatSliceAttribute.TriggeredBy"/>
    public string? TriggeredBy { get; set; }

    /// <summary>
    /// The Example Mapping rule this specification claims (bobcat#575), by its text. Wins over the class's
    /// <c>[BobcatSlice(Rule = "…")]</c>. See <see cref="BobcatSliceAttribute.Rule"/>.
    /// </summary>
    public string? Rule { get; set; }

    /// <summary>
    /// The scenario part of this specification's <c>{Feature}/{Scenario}</c> identity, stated outright
    /// instead of read off the method name (bobcat#489). Taken verbatim, the way a
    /// <c>[BobcatFeature("…")]</c> title is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two reasons to reach for it.</b> Two specifications whose method names read as the same
    /// sentence under one feature share an identity, which the generator refuses as BOBCAT036 -- naming
    /// one of them is the fix when renaming the method is not. And a method name cannot spell an
    /// apostrophe, a dash or a comma, so a scenario called "A volunteer can't confirm twice" can only
    /// keep its punctuation this way.
    /// </para>
    /// <para>
    /// <b>Leave it off and nothing changes.</b> An identity that states no name is exactly the string it
    /// was before this existed. Setting one <em>does</em> change the identity, which is the point -- and
    /// so it also moves the spec's ledger history and its place in a curated model to the new string.
    /// </para>
    /// <para>
    /// It is not xUnit's <see cref="FactAttribute.DisplayName"/>: that renames the test in a runner's
    /// output and nothing else, and Bobcat does not read it.
    /// </para>
    /// </remarks>
    public string? Name { get; set; }

    /// <summary>
    /// This specification exists before the behaviour it describes (issue #404). It reaches the
    /// Event Model as a <c>PendingSpecification</c> hotspot on the slice rather than as a
    /// specification, and xUnit SKIPS it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why stub-first work needs this.</b> In the (since removed) Gherkin lane a scenario with no
    /// steps was a pending-specification hotspot (jasperfx#689), and <c>SpecIdentityAudit</c> treats
    /// one as joined rather than as drift. The projected lane had no equivalent, so a scaffolded
    /// skeleton <em>threw</em> — and a pending spec was indistinguishable from a failing one, in the
    /// test report and on the canvas both.
    /// </para>
    /// <para>
    /// <b>Skipped, never swallowed.</b> It sets <see cref="FactAttribute.Skip"/>, so every runner
    /// and IDE reports it the way they report any skip: nobody ran it. The alternative — running
    /// the body and absorbing the failure — would launder red into green, which is the one thing a
    /// pending marker must not do. An explicit <c>Skip</c> of your own wins, whichever order the
    /// two are written in.
    /// </para>
    /// <para>
    /// <b>It disappears on its own.</b> Delete <c>Pending = true</c> and the spec is an ordinary
    /// one again — no second place to update, which is what keeps a stub from outliving its stub
    /// phase.
    /// </para>
    /// <para>
    /// <b>Only here, and not on <see cref="BobcatSliceAttribute"/>.</b> It was tempting to put it
    /// there so a TUnit suite could use it too, but that attribute is not the test: it would
    /// produce the hotspot while the body still ran and still failed, which is precisely the
    /// "indistinguishable from a failing one" state this exists to end. A TUnit suite gets it with
    /// TUnit's own equivalent of this attribute.
    /// </para>
    /// <para>
    /// <b>Strict runs fail it instead (C13).</b> Under <c>BOBCAT_LIFECYCLE=strict</c> a pending spec is
    /// not skipped: it fails without running, as <c>pending specification in strict mode: &lt;identity&gt;</c>.
    /// Strict means nothing unfinished.
    /// </para>
    /// </remarks>
    public bool Pending
    {
        get => _pending;
        set
        {
            _pending = value;
            if (value && Skip is null && !SpecLifecycle.Strict) Skip = PendingSkipReason;
        }
    }

    /// <summary>
    /// Where this specification stands (bobcat#545). <see cref="Bobcat.Lifecycle.Regression"/> by
    /// default; <see cref="Bobcat.Lifecycle.Acceptance"/> for a spec written before the behaviour is done.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An Acceptance spec <b>runs every time and is never retried</b>. When it fails, Bobcat records the
    /// failure in full as <c>acceptance: failing</c> — console, JSON, the monitor wire — and xUnit reports
    /// the test <b>skipped</b> with the reason <c>acceptance spec, not yet passing: &lt;first failure&gt;</c>,
    /// so the build stays green. When it passes, Bobcat says it is ready to promote: delete
    /// <c>Lifecycle = Lifecycle.Acceptance</c>.
    /// </para>
    /// <para>
    /// <c>BOBCAT_LIFECYCLE=strict</c> makes its failures real failures, for a branch claiming done.
    /// Use <see cref="Pending"/> instead for a stub that cannot run at all.
    /// </para>
    /// </remarks>
    public Lifecycle Lifecycle
    {
        get => _lifecycle ?? Lifecycle.Regression;
        set => _lifecycle = value;
    }

    private Lifecycle? _lifecycle;

    Lifecycle? IDeclaresLifecycle.Lifecycle => _lifecycle;

    /// <summary>What a skipped pending specification says it is waiting for.</summary>
    public const string PendingSkipReason =
        "Pending: this specification is declared before the behaviour it describes. "
        + "Remove Pending = true when the behaviour exists.";

    private bool _pending;

    public virtual void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        // C13: a pending spec in a strict run fails here, without running. Only when Pending is what
        // would have skipped it -- an explicit Skip of the author's own still skips.
        if (Pending && Skip is null && SpecLifecycle.Strict)
        {
            throw MarkerStepRun.FailPendingInStrictMode(methodUnderTest, XunitScenarioBracket.Mode);
        }

        XunitScenarioBracket.Open(methodUnderTest, test);
    }

    public virtual void After(MethodInfo methodUnderTest, IXunitTest test)
        => XunitScenarioBracket.Close(test);

    /// <summary>
    /// The specification's Event Model coordinates as traits (bobcat#573) — <c>Slice</c>, <c>Chapter</c>,
    /// <c>Domain</c> and <c>Pattern</c>, the ones the generated binding has — so
    /// <c>dotnet test --filter-trait "Slice=Deposit"</c>, IDE grouping and TRX see what <c>bobcat run
    /// --slice</c> selects on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The pattern is the derived one, not only what this attribute says</b>: the values come from
    /// the binding the generator folded with the Event Model, not from <see cref="Pattern"/> and its
    /// siblings, which is what keeps the traits, the manifest and the model from disagreeing.
    /// </para>
    /// <para>
    /// xUnit asks <see cref="ITraitAttribute.GetTraits"/> with no argument, so the attribute finds its
    /// own method by the source location the compiler stamped on it (<see cref="XunitSpecMethods"/>).
    /// A test it cannot place, or one bound to no slice, simply has no Bobcat traits.
    /// </para>
    /// </remarks>
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits()
    {
        try
        {
            var method = XunitSpecMethods.Find(SourceFilePath, SourceLineNumber);
            return DeclaredSteps.CoordinatesFor(method?.DeclaringType, method?.Name)?.ToTraits() ?? [];
        }
        catch
        {
            // Traits are a courtesy to filters and IDEs; discovery must never fail over one
            return [];
        }
    }
}
