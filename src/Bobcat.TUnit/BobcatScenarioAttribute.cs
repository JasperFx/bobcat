using TUnit.Core;
using TUnit.Core.Enums;
using TUnit.Core.Interfaces;

namespace Bobcat.TUnit;

/// <summary>
/// Opens a Bobcat scenario around a TUnit test, so its marker comments and <c>[BobcatStep]</c>
/// helpers render as specification steps and its verdict reaches a running Bobcat console
/// (issue #110).
/// </summary>
/// <remarks>
/// <para>
/// The same bracket as the xUnit adapter — <see cref="MarkerStepRun"/> holds everything both have
/// in common — reached through TUnit's event receivers instead of an inherited base attribute:
/// </para>
/// <code>
/// [BobcatFeature("Booking appointments"), BobcatScenario]
/// public class BookingSpecs
/// {
///     [Test]
///     public async Task a_proposed_appointment_is_confirmed() { /* Given ... */ }
/// }
/// </code>
/// <para>
/// <b>Two stages, deliberately.</b> The scenario opens <see cref="EventReceiverStage.Early"/> so
/// it is already ambient when the body — and any interceptor inside it — runs, and closes
/// <see cref="EventReceiverStage.Late"/> so the result TUnit records is the one that gets
/// published.
/// </para>
/// <para>
/// <b>The run bracket closes with the test session (bobcat#470).</b> The run opens on the first
/// scenario, as it always has, and closes when TUnit reports the last test of the session, so a
/// live host serving several run requests (a warm resident command) publishes one run per request,
/// the job <c>Bobcat.Xunit</c>'s <c>ITestSessionLifetimeHandler</c> does there. It is reached
/// through TUnit.Core's own receiver, so this package still takes no platform reference. Measured on
/// TUnit 1.74.0, it arrives after the last test's <see cref="EventReceiverStage.Late"/> end
/// receiver; with tests running in parallel nothing promises that every other scenario has ended
/// by then, so the close waits until every scenario this process opened has ended. It is a receiver
/// on this attribute, so a session whose last test is not a scenario may never raise it; the
/// <c>ProcessExit</c> backstop closes that run, which is the one-shot answer anyway, and a resident
/// command only ever runs scenarios.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class BobcatScenarioAttribute : Attribute, ITestStartEventReceiver, ITestEndEventReceiver,
    ILastTestInTestSessionEventReceiver, ITestDiscoveryEventReceiver, IDeclaresLifecycle
{
    // Armed when the runner instantiates the attribute, which is during discovery and so before any
    // fixture or host startup can throw (bobcat#539).
    static BobcatScenarioAttribute() => SpecEnvironment.Arm();

    internal const string Mode = "tunit";

    /// <summary>
    /// Where the specifications this attribute covers stand (bobcat#545) — on a class, every test in
    /// it; on a method, that test, beating its class's.
    /// </summary>
    /// <remarks>
    /// An <see cref="Bobcat.Lifecycle.Acceptance"/> spec runs every time. When it fails, Bobcat records
    /// it in full as <c>acceptance: failing</c> and TUnit reports the test <b>skipped</b>, with the reason
    /// <c>acceptance spec, not yet passing: &lt;first failure&gt;</c>, through
    /// <c>TestContext.Execution.OverrideResult</c>. <c>BOBCAT_LIFECYCLE=strict</c> makes it a failure.
    /// </remarks>
    public Lifecycle Lifecycle
    {
        get => _lifecycle ?? Lifecycle.Regression;
        set => _lifecycle = value;
    }

    private Lifecycle? _lifecycle;

    Lifecycle? IDeclaresLifecycle.Lifecycle => _lifecycle;

    EventReceiverStage ITestStartEventReceiver.Stage => EventReceiverStage.Early;

    EventReceiverStage ITestEndEventReceiver.Stage => EventReceiverStage.Late;

    /// <summary>
    /// The per-test output scope, held per async context rather than on the attribute — TUnit is
    /// free to share an attribute instance between tests, and tests run in parallel.
    /// </summary>
    private static readonly AsyncLocal<IDisposable?> _output = new();

    /// <summary>The attachment sink (issue #571), held and closed the same way.</summary>
    private static readonly AsyncLocal<IDisposable?> _attachments = new();

    // The deferred session close above: scenarios open right now, and whether TUnit has said the
    // session's last test is done. Process-wide, because a session is.
    private static readonly Lock _sessionGate = new();
    private static int _openScenarios;
    private static bool _sessionEnding;

    /// <summary>
    /// Marks a test whose scenario this attribute opened, so its end receiver counts it down. A test
    /// halted because the environment was lost (bobcat#539) throws from <see cref="OnTestStart"/>
    /// before it is counted, and must not be counted down either.
    /// </summary>
    private const string OpenedKey = "Bobcat.ScenarioOpened";

    public ValueTask OnTestStart(TestContext context)
    {
        var details = context.Metadata.TestDetails;
        // A data-driven row is its own specification (bobcat#569): its arguments are part of its
        // identity. TUnit carries no row label, so a row is always named by its arguments.
        MarkerStepRun.BeginScenario(details.ClassType, details.MethodName, Mode, details.TestMethodArguments, null);

        lock (_sessionGate) _openScenarios++;
        context.StateBag.GetOrAdd(OpenedKey, _ => true);

        // TUnit has no ITestOutputHelper — it hands out a TextWriter — which is exactly why
        // SpecOutput's seam is an Action<string> and core names neither runner's types (issue #409).
        _output.Value = SpecOutput.Open(context.OutputWriter.WriteLine);

        // TUnit attaches files, not bytes, so attachments are written to a temp file first
        // (issue #571). Only when the run writes no results directory.
        _attachments.Value = SpecAttachment.OpenPlatformFileSink(path => context.Output.AttachArtifact(path));

        // TUnit does not flow AsyncLocal values set in a receiver into the test unless asked
        // (bobcat#470, measured on TUnit 1.74.0): without this the recording is ambient here and
        // nowhere else, so OnTestEnd finds no scenario, publishes no verdict, and a step inside the
        // body records onto nothing.
        context.AddAsyncLocalValues();
        return default;
    }

    public ValueTask OnTestEnd(TestContext context)
    {
        // Before the sink closes: EndScenario is what raises ScenarioCompleted, and that is where
        // the scenario's reports are written.
        var closed = MarkerStepRun.CloseScenario(VerdictFrom(context.Execution.Result));

        // bobcat#545: a failing Acceptance spec is reported skipped. TUnit's own override, because a
        // throw here would not turn a failure into anything else.
        if (closed.SkipReason is { } reason && context.Execution.Result is not { IsOverridden: true })
        {
            context.Execution.OverrideResult(TestState.Skipped, reason);
        }

        // A wrong the steps gathered without throwing (a SpecAssert.Check that failed): the body returned, so TUnit
        // holds a pass. The xUnit, NUnit and MSTest adapters throw it; here TUnit's override turns the pass into the
        // failure, with every gathered wrong as its reason, and the run exits non-zero
        else if (closed.Rethrow is { } failure && context.Execution.Result is not { IsOverridden: true })
        {
            context.Execution.OverrideResult(TestState.Failed, reasonFor(failure));
        }

        _output.Value?.Dispose();
        _output.Value = null;
        _attachments.Value?.Dispose();
        _attachments.Value = null;

        if (!context.StateBag.TryRemove(OpenedKey, out _)) return default;

        bool close;
        lock (_sessionGate)
        {
            _openScenarios = Math.Max(0, _openScenarios - 1);
            close = _sessionEnding && _openScenarios == 0;
            if (close) _sessionEnding = false;
        }

        if (close) MarkerStepRun.CloseRun();
        return default;
    }

    // OverrideResult refuses an empty reason
    private static string reasonFor(Exception failure)
        => string.IsNullOrWhiteSpace(failure.Message) ? failure.GetType().FullName ?? "Bobcat specification failed" : failure.Message;

    public ValueTask OnLastTestInTestSession(TestSessionContext current, TestContext testContext)
    {
        // A scenario still open (a parallel test whose end receiver has not run yet) is left to
        // close the run when it ends. CloseRun is idempotent either way.
        bool close;
        lock (_sessionGate)
        {
            close = _openScenarios == 0;
            _sessionEnding = !close;
        }

        if (close) MarkerStepRun.CloseRun();
        return default;
    }

    /// <summary>
    /// Translate TUnit's verdict into Bobcat's. Public because it is the only part of this adapter
    /// with a decision in it, and a decision worth testing directly.
    /// </summary>
    /// <summary>
    /// The specification's Event Model coordinates as TUnit properties (bobcat#573) — <c>Slice</c>,
    /// <c>Chapter</c>, <c>Domain</c>, <c>Pattern</c> — read from the binding the generator registered,
    /// so the derived pattern is there too and a property filter sees what <c>bobcat run --slice</c>
    /// selects on. A test bound to no slice gains nothing.
    /// </summary>
    public ValueTask OnTestDiscovered(DiscoveredTestContext context)
    {
        try
        {
            var details = context.TestDetails;
            foreach (var (name, value) in DeclaredSteps.CoordinatesFor(details.ClassType, details.MethodName)?.ToTraits() ?? [])
            {
                context.AddProperty(name, value);
            }
        }
        catch
        {
            // Properties are a courtesy to filters; discovery must never fail over one
        }

        return default;
    }

    public static ScenarioVerdict VerdictFrom(TestResult? result)
        => result?.State switch
        {
            null => ScenarioVerdict.NotClaimed,
            TestState.Passed => ScenarioVerdict.Passed,

            // A timeout is a failure with a boring exception, not an absence of one.
            TestState.Failed or TestState.Timeout => ScenarioVerdict.FromException(result.Exception)
                is { Kind: ScenarioVerdictKind.Failed } failed
                    ? failed
                    : ScenarioVerdict.Failed(null, result.State.ToString()),

            // Skipped, cancelled, or never started: the body did not make its assertions, and
            // every outcome word Bobcat has would claim that it did.
            _ => ScenarioVerdict.NotClaimed
        };
}
