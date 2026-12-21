using System.Diagnostics;
using Bobcat.Engine;
using Bobcat.Ledger;
using Bobcat.Monitoring;
using Bobcat.Resilience;
using Bobcat.Runtime;

namespace Bobcat.Supervisor;

/// <summary>
/// Runs a test suite across worker processes, applying the resilience policy at the one altitude
/// that can act on it — above the process boundary.
/// </summary>
/// <remarks>
/// <para>
/// This is the half of issue #41 that <see cref="Disposition"/> was built for.
/// <c>RetryInFreshProcess</c> and running an <c>[Isolated]</c> test alone cannot be decided or
/// performed by the thing running inside the process that needs replacing; the supervisor owns
/// the processes, so it can.
/// </para>
/// <para>
/// It knows nothing about how a suite is written. Anything that speaks MTP — xUnit v3, TUnit,
/// NUnit, MSTest — is a valid worker.
/// </para>
/// </remarks>
public sealed class Supervisor
{
    private readonly IWorkerFactory _factory;
    private readonly List<IFailurePolicy> _policies = new();
    private readonly List<ISupervisorObserver> _observers = new();

    private readonly List<string> _workerFaults = new();
    private readonly Dictionary<string, IRecyclableResource> _recyclable = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _recyclings = new();

    // One slot per lane. Each slot is touched by exactly one task while a pass is in flight, and
    // the list is sized before any of them start, so the slots need no lock of their own.
    private readonly List<IWorkerClient?> _lanes = [];
    private readonly Dictionary<string, int> _laneOfTest = new(StringComparer.Ordinal);

    // A random order's books (bobcat#578): which partition each batched test is in and where that
    // partition sits in its lane's order, so a lane — first pass or a same-process retry — runs its
    // partitions one request at a time in the order the seed gave them.
    private readonly Dictionary<string, string> _partitionOfTest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _partitionRank = new(StringComparer.Ordinal);
    private int? _seed;

    // The leg a sharded run took (bobcat#576), for the report; null when the run was not sharded.
    private ShardLeg? _shardLeg;
    private readonly object _gate = new();

    // What discovery called each test. Written once, before anything runs, and read only when a
    // worker gives us an outcome that has no name of its own.
    private readonly Dictionary<string, string> _discoveredNames = new(StringComparer.Ordinal);

    // The discovered tests themselves, for the per-test stall budget: StallThresholdFor takes
    // the WorkerTest so it can key off traits, and the timer only ever has a uid in hand.
    private readonly Dictionary<string, WorkerTest> _discoveredTests = new(StringComparer.Ordinal);

    // The run's live in-flight table (issues #145/#148). Created per run; every worker's test
    // updates fold into it, the run ticker reads it.
    private InFlightLedger? _ledger;

    // RSS sampling and attribution (issue #149). Null unless ResourceSampleInterval is set —
    // "off" means not a single sample is ever taken.
    private MemorySampler? _sampler;
    private readonly List<IMemorySampleTarget> _memoryTargets = [];
    private int _ticking;

    // The run's attempt history, shared with Snapshot() (issue #150). Recording is serial on
    // the run's own flow; the gate exists so a snapshot from another thread — a CI job's
    // termination handler, a dashboard — reads a consistent view rather than a torn one.
    private Dictionary<string, List<SupervisorAttempt>>? _attempts;
    private readonly object _recordGate = new();

    private int _workersLaunched;
    private long _launchTicks;

    /// <summary>Time workers spent running tests, summed across workers (bobcat#664).</summary>
    private long _busyTicks;

    /// <summary>The most lanes any pass planned (bobcat#664).</summary>
    private int _lanesPlanned;
    private bool _lanesReleased;

    // The first pass's lane plan and what each lane took to run it (bobcat#705), so a report can
    // set what the planner expected against what happened.
    private IReadOnlyList<WorkLane> _lanePlan = [];
    private readonly Dictionary<int, TimeSpan> _laneElapsed = [];

    // The stall escalation's books (issue #173), all behind _recordGate: written from the
    // ticker's thread when a stall fires, consumed on the run's own flow when the killed
    // worker's result is recorded.
    private readonly List<StallKill> _stallKills = [];
    private readonly Dictionary<string, int> _stallKillsOfTest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StalledTest> _pendingStallRetry = new(StringComparer.Ordinal);
    private readonly HashSet<int> _stallKilledLanes = [];
    private bool _aloneStallKilled;
    private string? _stallAbort;

    // The degradation books (bobcat#824), all behind _recordGate like the stall escalation's:
    // written from a worker's I/O thread (a slow window) or the ticker (a stall), consumed on the
    // run's own flow when the killed workers' results are recorded and the heal runs.
    private DegradationDetector? _degradation;
    private RunDegradation? _pendingHeal;
    private bool _healing;
    private readonly HashSet<int> _healKilledLanes = [];
    private bool _aloneHealKilled;
    private readonly HashSet<string> _healInFlight = new(StringComparer.Ordinal);
    private readonly List<TrackHeal> _trackHeals = [];
    private readonly HashSet<TrackHeal> _announcedHeals = [];
    private readonly List<RunDegradation> _degradations = [];

    // The one worker currently running a test alone (isolated / recycled / stall retry), so the
    // ticker can find it to kill — lanes are addressable through _lanes, this one was not.
    private IWorkerClient? _aloneWorker;

    // Fixed for the duration of one run: the registered observers plus, when publishing is on,
    // the monitor's. Computed once so a run's notifications cannot change under it.
    private ISupervisorObserver[] _watching = [];
    private IReadOnlyDictionary<string, string>? _monitorEnvironment;

    public Supervisor(IWorkerFactory factory) => _factory = factory;

    /// <summary>Caps the retrying. Defaults to none, so retries are always an explicit choice.</summary>
    public RetryBudget RetryBudget { get; set; } = RetryBudget.None;

    /// <summary>
    /// How many worker processes may run concurrently. Defaults to 1 — a run is sequential
    /// unless someone asks for otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Opt-in for the same reason retries are: parallelism changes what a suite means. Tests that
    /// share a database, a broker, or a fixed port pass alone and fail alongside each other, and
    /// turning that on by default would convert a working suite into a flaky one on upgrade.
    /// </para>
    /// <para>
    /// <see cref="WorkPlan"/> keeps each test class whole, which is what makes this safe for
    /// class-scoped state. It cannot protect against state shared <em>between</em> classes —
    /// a fixed port, or one database every class truncates. Those need per-worker environments.
    /// </para>
    /// </remarks>
    public int MaxParallelWorkers { get; set; } = 1;

    /// <summary>
    /// Overrides how tests are grouped into units that must stay in one process. Defaults to the
    /// factory's own <see cref="IWorkerFactory.PartitionKey"/>, else <see cref="WorkPlan.ClassOf"/>.
    /// </summary>
    public Func<WorkerTest, string>? PartitionKey { get; set; }

    /// <summary>
    /// The grouping in force: <see cref="PartitionKey"/>, else the factory's, else null for
    /// <see cref="WorkPlan.ClassOf"/>. A front-end whose display names do not end in
    /// <c>Class.method</c> says how its tests group (a JUnit <c>@Nested</c> class stays with the class
    /// it is nested in, bobcat#982), and a suite's own key still wins.
    /// </summary>
    private Func<WorkerTest, string>? partitionKey => PartitionKey ?? _factory.PartitionKey;

    /// <summary>
    /// The order the class partitions run in (bobcat#578). <see cref="RunOrder.Declared"/> by default:
    /// the balanced plan, one request per lane. <see cref="RunOrder.Random"/> shuffles the partitions
    /// with <see cref="Seed"/>, deals them round-robin over the lanes, and runs each lane's partitions
    /// one request at a time in that order — never the tests inside a class. For finding coupling
    /// between classes; slower than the balanced plan, and meant to be.
    /// </summary>
    public RunOrder Order { get; set; } = RunOrder.Declared;

    /// <summary>
    /// The seed a random <see cref="Order"/> is reproduced from. Null mints one at the start of the
    /// run; either way the seed used is on <see cref="SupervisorResults.Seed"/> and in the report, so
    /// the order can be run again. Ignored for a declared order.
    /// </summary>
    public int? Seed { get; set; }

    /// <summary>
    /// How the class partitions reach the lanes (bobcat#577). <c>Distribution.Eager</c>
    /// by default: <see cref="WorkPlan.Build"/> deals every lane its share before anything runs.
    /// <c>Distribution.Lazy</c> queues the partitions longest first
    /// (<see cref="WorkPlan.Queue"/>; shuffled under a random <see cref="Order"/>) and each lane pulls
    /// the next whenever it is idle, one request per partition into its long-lived worker.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lazy corrects itself where the estimates are wrong (a first run with no ledger, or a ledger
    /// from a faster machine) because a lane that drew short classes just takes more. What it gives
    /// up is that which classes share a process now depends on timing.
    /// </para>
    /// <para>
    /// What stays deterministic: results are recorded serially in the order the partitions left the
    /// queue, never the order they finished, so a report does not depend on which lane won a race.
    /// A same-process retry returns to the lane whose worker ran that class. A worker killed over a
    /// stall or to heal a track takes only its own class down with it (there are no batch-mates
    /// from other classes under lazy) and the lane relaunches a worker and keeps pulling.
    /// </para>
    /// </remarks>
    public Distribution Distribution { get; set; } = Distribution.Eager;

    /// <summary>
    /// Run one leg of the suite split across machines (bobcat#576): after discovery and any
    /// selection or filter, the class partitions are balanced over <see cref="RunShard.Count"/> legs
    /// (<see cref="WorkPlan.Legs"/>) and only leg <see cref="RunShard.Index"/> runs, through the
    /// ordinary lanes. Each isolated test is a partition of its own, keyed by its ledger key, so it
    /// lands in exactly one leg too. Deterministic for the same test list and
    /// <see cref="KnownTestDurations"/> — every leg must be given the same ledger. Null runs everything.
    /// </summary>
    public RunShard? Shard { get; set; }

    /// <summary>
    /// Disposes the idle lane workers before any fresh-process retry runs, once no pending
    /// retry needs them. Off by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lane processes sit at their peak working set after the first pass, so a fresh-process
    /// retry otherwise means <c>workers + 1</c> full test hosts resident at once — enough to get
    /// a memory-constrained CI runner killed outright (observed twice on 16GB GitHub runners
    /// driving Wolverine's Marten suite, both times timestamped during a retry).
    /// </para>
    /// <para>
    /// The trade is stated rather than hidden: a same-process retry needs the lane that ran the
    /// test, so lanes are only released when nothing pending asks for one — and a policy that
    /// asks for <c>RetryInProcess</c> <em>after</em> the release is recorded in
    /// <see cref="SupervisorAttempt.Unsupported"/> rather than silently rerun in a process that
    /// no longer exists. Turn this on when your policy only ever retries in fresh processes.
    /// </para>
    /// </remarks>
    public bool ReleaseIdleLanes { get; set; }

    /// <summary>
    /// Keeps only the tests this run should own. Applied to the discovery list before anything
    /// is scheduled — an excluded test is never launched, never retried, never reported.
    /// </summary>
    /// <remarks>
    /// This is the supervisor-level equivalent of a <c>dotnet test --filter</c> expression: a CI
    /// target that skips a quarantined category, or a shard that owns one slice of a heavy suite,
    /// states that in code against <see cref="WorkerTest.Traits"/> and
    /// <see cref="WorkerTest.DisplayName"/>. Filtering here rather than on the worker's command
    /// line keeps the decision in one place for every front-end the supervisor can drive.
    /// </remarks>
    public Func<WorkerTest, bool>? TestFilter { get; set; }

    /// <summary>
    /// Run only these specifications, named by identity (<c>{Feature}/{Scenario}</c>) — how
    /// <c>bobcat run</c> narrows a supervised run (bobcat#546). Empty, the default, runs everything.
    /// </summary>
    /// <remarks>
    /// Joined to the platform's uids through the worker's own spec manifest after discovery, the
    /// same join a warm resident command uses. An identity no discovered test runs <b>aborts the
    /// run naming it</b> rather than being dropped, because a narrowed run that silently ran fewer
    /// specifications than it was asked for looks exactly like a pass. Applied with
    /// <see cref="TestFilter"/>, when both are set.
    /// </remarks>
    public SpecSelection Specifications { get; set; } = SpecSelection.Everything;

    /// <summary>
    /// Abort a run that has no test left to run once discovery, <see cref="Specifications"/> and
    /// <see cref="TestFilter"/> are applied (bobcat#700). Off by default.
    /// </summary>
    /// <remarks>
    /// An empty run is otherwise a clean one with exit code 0, and that is the right answer only
    /// when nothing was supposed to match. On CI it rarely is: a shard whose namespaces were
    /// renamed away, a filter that went stale, or a host that discovers nothing all look exactly
    /// like a pass. Set this and such a run carries an <see cref="SupervisorResults.AbortReason"/>
    /// saying how many tests were discovered and how many the filter kept, so its exit code is 2.
    /// </remarks>
    public bool FailWhenNoTests { get; set; }

    /// <summary>
    /// Fail a run containing any collapsed theory — several rows reported under one test id —
    /// even when every row passed (bobcat#752). Off by default.
    /// </summary>
    /// <remarks>
    /// A collapsed theory is already judged by its worst row and named in the report (bobcat#649),
    /// but a green one leaves the exit code at 0, so a suite can carry it forever: its rows can't
    /// be selected, retried or timed one by one. Set this and such a run has exit code 1 and a
    /// <see cref="SupervisorResults.CollapsedFailure"/> naming the fix — make the theory data
    /// serializable, or pass a row key and look the value up inside the test.
    /// </remarks>
    public bool FailOnCollapsed { get; set; }

    /// <summary>
    /// Previously observed per-test durations, used to balance the lanes — keyed as the ledger
    /// keys them (display name, or uid where two tests share one; issue #730), or by uid.
    /// </summary>
    /// <remarks>
    /// Optional, and a first run has none — then partitions are weighted by test count, which is
    /// a poor proxy. Measured on Wolverine's <c>PersistenceTests</c>: count-balanced lanes finished
    /// at 101.5s and 11.4s, so nearly a quarter of the fleet sat idle. The natural source is the
    /// ledger (<c>design/ledger-design.md</c>), carried between CI runs as an artifact:
    /// <c>TestLedger.Load(path).KnownDurations()</c> is this exact shape, fed back from prior
    /// runs' <c>SupervisorLedger.From(results, …)</c> observations. Deliberately not read
    /// implicitly — an implicit file read is the same kind of side effect as an implicit write.
    /// </remarks>
    public IReadOnlyDictionary<string, TimeSpan>? KnownTestDurations { get; set; }

    private DurationCoverage? _durationCoverage;

    /// <summary>Progress, for a console or a log. Never required.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>
    /// The clock the stall and heartbeat machinery reads. Injectable so time-based behaviour is
    /// testable against a fake clock instead of by sleeping.
    /// </summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>
    /// Emit a one-line progress report this often while the run is in flight — through
    /// <see cref="Log"/> and <see cref="ISupervisorObserver.Heartbeat"/>. Off by default:
    /// on a fast unit-test suite this is noise. (issue #148)
    /// </summary>
    /// <remarks>
    /// A supervised run otherwise logs only at events — the batch plan, retries, the summary —
    /// and for a single-worker run over a large batch the silence between the plan and the
    /// summary is the entire run: a real CI log went 18m33s from "275 batched" straight to the
    /// job cap cancelling it. The line stays a single line however many lanes are running, and
    /// its "longest running" clause is the part a reader watches: a stuck run shows up as that
    /// figure climbing, well before any stall threshold fires.
    /// </remarks>
    public TimeSpan? HeartbeatInterval { get; set; }

    /// <summary>
    /// A test in flight longer than this is reported as stalled — named in the log, announced
    /// via <see cref="ISupervisorObserver.TestStalled"/>, and collected on
    /// <see cref="SupervisorResults.StalledTests"/>. Off by default. (issue #145)
    /// </summary>
    /// <remarks>
    /// Reporting by default, and that is a decision, not a gap: the name of the hung test is
    /// the thing a capped CI job cannot produce today, and a threshold turned into an automatic
    /// kill is a knob that will eventually fire on a legitimately slow integration test —
    /// <c>RunTiming</c>'s "report, don't act" note is the right instinct. Whether the
    /// supervisor should then kill the worker is the second, separable, opt-in decision:
    /// <see cref="StallAction"/> (issue #173).
    /// </remarks>
    public TimeSpan? StallThreshold { get; set; }

    /// <summary>
    /// A per-test stall budget, so an integration suite can budget differently by trait. Wins
    /// over <see cref="StallThreshold"/> for every discovered test when set; a test discovery
    /// never saw falls back to <see cref="StallThreshold"/>.
    /// </summary>
    public Func<WorkerTest, TimeSpan>? StallThresholdFor { get; set; }

    /// <summary>
    /// What happens when a stall fires (issue #173) — the deferred second half of the stall
    /// detection, opt-in and off (<see cref="StallAction.Report"/>) by default. See
    /// <see cref="Supervisor.StallAction"/>'s enum members for the ladder;
    /// <see cref="MaxStallKills"/> caps how far <see cref="StallAction.KillAndRetry"/> goes
    /// before conceding the environment is dead. Meaningless without a
    /// <see cref="StallThreshold"/> / <see cref="StallThresholdFor"/>, since nothing fires.
    /// </summary>
    public StallAction StallAction { get; set; } = StallAction.Report;

    /// <summary>
    /// How many stall kills <see cref="StallAction.KillAndRetry"/> may perform before the next
    /// stall aborts the run instead. Repeated stalls across different tests are the shape of
    /// dead infrastructure — a Docker daemon that stopped answering mid-run — and killing one
    /// worker at a time through that just burns the budget producing misleading failures.
    /// </summary>
    public int MaxStallKills { get; set; } = 3;

    /// <summary>
    /// How many consecutive completed tests must each run past <see cref="DegradationFactor"/>
    /// times their known duration before the run is <b>degraded</b> (bobcat#824). Default 5. Zero
    /// turns the signal off. Only tests with an entry in <see cref="KnownTestDurations"/> count,
    /// so a run with no durations — every first run — can never degrade.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A stall is a test that is stuck; this is a run that is <em>slow</em>. Wolverine's Azure
    /// Service Bus emulator suite went from ~2 seconds a test to ~2 minutes a test while every test
    /// still finished under its 5-minute stall threshold, and a 5-day-old SQL Server did the same
    /// at 328% CPU — neither was a stall, and <see cref="StallAction.KillAndRetry"/> kills the
    /// worker, which cannot help when the service is the problem.
    /// </para>
    /// <para>
    /// <b>Report-only by default</b>, the same guardrail as stalls: the signal is logged
    /// (<c>DEGRADED:</c>), announced through <see cref="ISupervisorObserver.Degraded"/> and
    /// collected on <see cref="SupervisorResults.Degradations"/>. Acting on it is
    /// <see cref="OnDegraded"/>, which a gate wires for a track that declared how to heal its
    /// service (<see cref="Track.Heal(Func{TrackHealContext,CancellationToken,Task})"/>). Five
    /// rather than one because a single slow test is a slow test; five in a row is the environment.
    /// </para>
    /// </remarks>
    public int DegradationWindow { get; set; } = 5;

    /// <summary>
    /// A completed test is slow when it ran more than this many times its known duration. Default
    /// 10: the degradations this exists for were 30-60x, and ten leaves an ordinary noisy runner
    /// (2-3x on a busy box) well clear of it.
    /// </summary>
    public double DegradationFactor { get; set; } = 10;

    /// <summary>
    /// A completed test shorter than this is never slow, whatever its known duration. Default one
    /// second: a 5ms test taking 60ms is 12x and means nothing, and without a floor a fast suite's
    /// jitter would read as a degraded service.
    /// </summary>
    public TimeSpan DegradationFloor { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// What the supervisor does when the run degrades (bobcat#824) — the narrow seam between the
    /// supervisor, which watches tests, and whoever owns the service they run against (a gate's
    /// <see cref="Track"/>). Null, the default, means report only.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The supervisor pauses, the handler heals, the supervisor resumes.</b> On the signal the
    /// supervisor kills every live worker (so nothing is mid-test while the service is recreated),
    /// books the killed attempts as <see cref="SupervisorAttempt.HealInduced"/>, and — on its own
    /// flow, once those results are recorded — awaits this handler with every lane torn down.
    /// The handler recreates the service, re-runs whatever setup the service needs (lane catalogs)
    /// and re-checks the track's preflight; it answers with the tracks it healed, or with a reason
    /// to abort (a heal budget spent, a preflight that failed after the heal), and a throw is an
    /// abort too. Then the supervisor resumes: the test that was in flight is retried alone in a
    /// fresh process, its batch-mates resume in their lane on a fresh worker, and nothing is charged
    /// to the <see cref="RetryBudget"/> or counted as a flake — the kill was the supervisor's own act,
    /// the same rule stall kills follow.
    /// </para>
    /// <para>
    /// <b>A stall is a degradation too</b> when this is set: the stall is reported as it always was,
    /// then healed instead of escalated through <see cref="StallAction"/> — the heal is the
    /// kill-and-retry-alone with the service recreated in between. Without a handler stalls follow
    /// <see cref="StallAction"/> exactly as before.
    /// </para>
    /// <para>
    /// A callback the supervisor awaits, rather than a pause/resume pair the owner drives, because
    /// only the supervisor knows when nothing is in flight; a seam that let a caller reach into the
    /// lanes would have to re-create that knowledge outside the type that has it.
    /// </para>
    /// </remarks>
    public Func<RunDegradation, CancellationToken, Task<DegradationResponse>>? OnDegraded { get; set; }

    /// <summary>
    /// Sample each live worker's resident set this often while the run is in flight — RunTiming
    /// for RSS (issue #149). Off by default. Turning it on also brackets every attempt with
    /// boundary samples, which is what produces the per-test "memory retained" attribution in
    /// <see cref="RunResources"/>; the interval adds the peaks in between.
    /// </summary>
    /// <remarks>
    /// Reporting only, same note as <c>RunTiming</c>'s: a memory threshold turned into a build
    /// failure converts a useful signal into a flaky one. The prompting case was a green
    /// 16 GB runner finishing with 172 MB free — evidence nothing could produce, because the
    /// external sampler could neither attribute growth to a test nor be sure which process was
    /// the test host.
    /// </remarks>
    public TimeSpan? ResourceSampleInterval { get; set; }

    /// <summary>
    /// Sample something besides the workers — the database container — and report it beside
    /// the worker peaks (bobcat#702). On a hosted runner Postgres or SQL Server is often the
    /// larger consumer, and what kills a runner is the total. Use
    /// <see cref="MemorySampleTargets.Container"/> or <see cref="MemorySampleTargets.Process"/>.
    /// </summary>
    /// <remarks>
    /// Sampled only while <see cref="ResourceSampleInterval"/> is set: once before the first
    /// test, at every interval, and once after the last. Reported, never acted on; a target
    /// that cannot be measured reports null, never zero.
    /// </remarks>
    public Supervisor AddMemorySampleTarget(IMemorySampleTarget target)
    {
        _memoryTargets.Add(target);
        return this;
    }

    /// <summary>The extra sampling targets, in registration order.</summary>
    public IReadOnlyList<IMemorySampleTarget> MemoryTargets => _memoryTargets;

    /// <summary>
    /// Publish this run to a Bobcat.Console host. Opt-in: a unit test driving a supervisor must
    /// never probe a monitor that happens to be running on the box.
    /// </summary>
    /// <remarks>
    /// When on and a monitor answers, the supervisor owns the run bracket — one dashboard
    /// card for the whole run, with the true test total and the final counts including
    /// <c>Indeterminate</c> — and every worker inherits <c>BOBCAT_RUN_ID</c> +
    /// <c>BOBCAT_RUN_OWNER</c>, so worker scenario/step streams land on this run instead of
    /// each worker being its own card. When the monitor is absent, the run proceeds exactly
    /// as before; the probe costs one refused local connection — one per target, probed
    /// concurrently, when <c>BOBCAT_MONITOR_URL</c> names more than one (bobcat#530).
    /// </remarks>
    public bool PublishToMonitor { get; set; }

    /// <summary>
    /// Where the run bracket goes when <see cref="PublishToMonitor"/> is on. Null means
    /// connect to the real monitor over HTTP; tests (or a custom transport) substitute a sink.
    /// </summary>
    public IMonitorEventSink? MonitorSink { get; set; }

    /// <summary>
    /// The correlation tag this run publishes under, overriding whatever <c>BOBCAT_RUN_TAG</c>
    /// says in the process environment (bobcat#768). Null, the default, keeps the environment's
    /// tag exactly as before.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The environment variable is read once per process, so several supervisors running inside
    /// one process — a gate running every test project of a repository — would all publish
    /// under the same tag, and a board would show N runs claiming one plan node. Set this per
    /// supervisor (<c>&lt;plan&gt;/&lt;node&gt;/&lt;project&gt;.&lt;tfm&gt;</c> is the gate's
    /// spelling) and each run speaks for its own unit.
    /// </para>
    /// <para>
    /// Applied two ways, so the whole unit agrees: the run bracket's <c>run_started</c> is stamped
    /// through a <see cref="TagRewritingSink"/> over <see cref="MonitorSink"/> (or over the targets
    /// the supervisor connected to itself), and every worker is launched with
    /// <c>BOBCAT_RUN_TAG</c> set to it, beside the <c>BOBCAT_RUN_ID</c> grouping pair, so a
    /// worker's own records (its results file, for one) name the same tag. Opaque and never
    /// interpreted, like the variable it overrides.
    /// </para>
    /// </remarks>
    public string? RunTag { get; set; }

    public Supervisor AddFailurePolicy(IFailurePolicy policy)
    {
        _policies.Add(policy);
        return this;
    }

    /// <summary>
    /// Watches the run as it happens — retry topology, lane lifecycle, recycles, worker deaths.
    /// See <see cref="ISupervisorObserver"/> for the contract.
    /// </summary>
    public Supervisor AddObserver(ISupervisorObserver observer)
    {
        _observers.Add(observer);
        return this;
    }

    /// <summary>
    /// Registers infrastructure the supervisor owns and may throw away between attempts.
    /// A worker cannot recycle the broker it is about to be replaced alongside, so these are
    /// hoisted to supervisor scope.
    /// </summary>
    public Supervisor AddRecyclableResource(IRecyclableResource resource)
    {
        _recyclable[resource.Name] = resource;
        return this;
    }

    /// <summary>Resources recycled during the run, in order. Reported: recycling is not free.</summary>
    public IReadOnlyList<string> Recyclings => _recyclings;

    /// <summary>
    /// Checks run ONCE before any worker is launched. This is the Playwright-never-renders case
    /// promoted to a first-class, test-independent stage: a broken environment aborts in seconds
    /// instead of after thousands of identical failures.
    /// </summary>
    public Preflight Preflight { get; } = new();

    /// <summary>
    /// Author-declared knowledge about which failures recover how — issue #44 layer 1.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The supervisor drives the worker as a <em>process</em> and never loads the assembly the
    /// <see cref="RecoveryHintAttribute"/>s are compiled into, so it cannot read them itself. The
    /// worker can: a suite writes its <see cref="SpecManifest"/> when asked, and since issue #469
    /// that manifest carries the hints the suite declares on its assembly, classes and methods.
    /// Discovery asks for it, and the hints it carries are added here before anything runs — see
    /// <see cref="ReadWorkerRecoveryHints"/>.
    /// </para>
    /// <para>
    /// Hints registered here by hand still work and merge with the worker's. They come first, so
    /// where a hand-registered hint and a declared one tie on scope and on how closely they name
    /// the failure, the hand-registered one wins. Otherwise the ordinary rule holds: the narrowest
    /// declaration wins, whoever declared it.
    /// </para>
    /// <para>
    /// <b>From the wire a failure carries one type name</b>, so a declared hint naming a base class
    /// abstains rather than matching a derived failure the way it would in process. That
    /// degradation is <see cref="FailureSignature"/>'s, documented there, and it never produces a
    /// wrong retry — only a missing one.
    /// </para>
    /// </remarks>
    public RecoveryHintSet RecoveryHints { get; } = new();

    /// <summary>
    /// Ask the worker for its spec manifest during discovery, for the recovery hints it declares
    /// on itself (issue #469). On by default: a hint an author wrote down and nothing honoured is
    /// the bug this exists to fix.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Costs one environment variable on the discovery worker and one small file. A worker that
    /// writes no manifest — one that does not reference Bobcat, or a front-end that does not
    /// write one — simply contributes no hints, and the run proceeds on whatever
    /// <see cref="RecoveryHints"/> holds.
    /// </para>
    /// <para>
    /// The manifest has a second reader since issue #515: the spec identity each test runs, which
    /// the monitor's forwarded per-test stream carries beside the platform uid. Turning this off
    /// therefore also leaves <c>test_started</c> / <c>test_finished</c> without a <c>specId</c>.
    /// The name is kept because it is public API; what it gates is "read what the suite says
    /// about itself".
    /// </para>
    /// </remarks>
    public bool ReadWorkerRecoveryHints { get; set; } = true;

    // The hints the last discovery read from the worker's manifest, so a second Run on the same
    // supervisor replaces them instead of stacking a duplicate set behind the first.
    private readonly List<RecoveryHint> _declaredHints = [];

    private IFailurePolicy policy => new FailurePolicyChain(
        [.. _policies, new HintedFailurePolicy(RecoveryHints), new DefaultFailurePolicy()]);

    public async Task<SupervisorResults> Run(CancellationToken ct = default)
    {
        // Started before anything else so the run's wall clock accounts for the whole run —
        // preflight, discovery and the gaps between passes included. Anything narrower would
        // flatter the harness by measuring only the parts that are already in the report.
        var clock = Stopwatch.StartNew();

        // Connected before anything launches, because every worker — the discovery one
        // included — must inherit the grouping environment from its very first launch.
        IAsyncDisposable? ownedTargets = null;
        var monitor = PublishToMonitor
            ? await startMonitor(targets => ownedTargets = targets)
            : null;
        _monitorEnvironment = monitor is null ? null : workerEnvironmentFor(monitor);

        // The monitor publisher watches like any other observer — the run bracket and the
        // retry topology are the same kind of fact, and there is no reason for the supervisor
        // to know which of its watchers happens to be the monitor.
        _watching = monitor is null ? [.. _observers] : [.. _observers, monitor];

        try
        {
            var results = await run(monitor, ct);

            results.Duration = clock.Elapsed;
            results.WorkerLaunchTime = TimeSpan.FromTicks(Interlocked.Read(ref _launchTicks));
            results.WorkerBusyTime = TimeSpan.FromTicks(Interlocked.Read(ref _busyTicks));
            results.Lanes = _lanesPlanned;

            // Posted for every run that produced results — including preflight failures and
            // empty filters — so a dashboard never shows a bracket that opened and never closed
            // unless the supervisor itself died.
            monitor?.RunFinished(results);

            // Once, at the end (bobcat#767): events a slow console cost this run, so a short
            // per-test fold on that console is explained rather than puzzling. The console
            // itself learns the same figure from its run_finished. Under RunTag the publisher
            // sees only the wrapper, and the targets it would have asked are the ones held here.
            if ((monitor?.DropReport() ?? (ownedTargets as MonitorTargets)?.DropReport()) is { } drops)
            {
                Log?.Invoke(drops);
            }

            return results;
        }
        finally
        {
            // A cancelled or thrown-through run posts no RunFinished — its heartbeats just
            // stop, and the monitor's orphan detection tells the truth about what happened.
            if (monitor is not null) await monitor.DisposeAsync();

            // The targets this supervisor connected to itself in order to wrap them for RunTag.
            // Flushed after the publisher, which is the last thing to post to them.
            if (ownedTargets is not null) await ownedTargets.DisposeAsync();
        }
    }

    /// <summary>
    /// Open the run's monitor publisher. Without a <see cref="RunTag"/> this is exactly
    /// <see cref="SupervisorRunPublisher.TryStart"/>; with one, the sink the run publishes to is
    /// wrapped in a <see cref="TagRewritingSink"/> first — so the supervisor connects to the
    /// targets itself when no <see cref="MonitorSink"/> was given, and hands them to the caller
    /// to flush at the end, since a publisher only disposes what it connected on its own.
    /// </summary>
    private async Task<SupervisorRunPublisher?> startMonitor(Action<IAsyncDisposable> owning)
    {
        if (RunTag is null) return await SupervisorRunPublisher.TryStart(MonitorSink, _factory.Description, Time);

        var sink = MonitorSink;
        if (sink is null)
        {
            var targets = await MonitorTargets.TryConnect();
            if (targets is null) return null;

            owning(targets);
            sink = targets;
        }

        return await SupervisorRunPublisher.TryStart(new TagRewritingSink(sink, RunTag), _factory.Description, Time);
    }

    /// <summary>
    /// What every worker launch carries for the monitor: the publisher's grouping pair, plus
    /// <c>BOBCAT_RUN_TAG</c> when <see cref="RunTag"/> overrides the process's own, so a worker
    /// names the same unit its supervisor does.
    /// </summary>
    private IReadOnlyDictionary<string, string> workerEnvironmentFor(SupervisorRunPublisher monitor)
    {
        if (RunTag is null) return monitor.WorkerEnvironment;

        return new Dictionary<string, string>(monitor.WorkerEnvironment, StringComparer.Ordinal)
        {
            [MonitorRunInfo.RunTagVariable] = RunTag
        };
    }

    /// <summary>
    /// A consistent view of the run so far, safe to call from any thread while <see cref="Run"/>
    /// is in flight — issue #150. Every verdict already recorded comes back as-is; every planned
    /// test without one comes back as <see cref="WorkerTestState.Indeterminate"/>, the state
    /// that already means "the supervisor asked and never heard", with the message saying
    /// whether the test was in flight when the snapshot was taken or never reached. The result
    /// is stamped <see cref="SupervisorResults.IsPartial"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This exists because a cancelled <see cref="Run"/> throws and returns nothing, and a
    /// capped CI job is exactly that case — the run whose retry counts matter most is the one
    /// that reports nothing, and GitHub discards a cancelled job's logs, so nothing survives at
    /// all. The consumer pattern: wire the CI termination signal to <c>Snapshot()</c> and write
    /// the flakiness ledger from it — GitHub Actions sends SIGTERM and allows a real grace
    /// period before the force-kill. A SIGKILL still leaves nothing; nothing can help there.
    /// </para>
    /// <para>
    /// <see cref="Run"/>'s own cancellation contract is unchanged: it still throws. Catching
    /// its own cancellation and returning partial results would change an established contract;
    /// this is the safer surface, and independently useful for dashboards.
    /// </para>
    /// </remarks>
    public SupervisorResults Snapshot()
    {
        // Before any run: nothing planned, nothing learned — but still honestly partial.
        if (_ledger is not { } ledger || _attempts is not { } attempts)
        {
            return new SupervisorResults { Tests = [], IsPartial = true };
        }

        var live = ledger.Snapshot();
        var inFlight = live.InFlight.ToDictionary(t => t.Uid, StringComparer.Ordinal);
        var heard = ledger.ProvisionalVerdicts.ToDictionary(v => v.Uid, StringComparer.Ordinal);

        var tests = new List<TestReport>();
        IReadOnlyList<string> faults;
        IReadOnlyList<string> recyclings;
        List<(string Uid, WorkerTest Test)> unreported = [];

        lock (_recordGate)
        {
            foreach (var (uid, history) in attempts)
            {
                tests.Add(new TestReport
                {
                    Uid = uid,
                    DisplayName = reportNameOf(uid, history),
                    Attempts = history.ToList()
                });
            }

            foreach (var (uid, test) in _discoveredTests)
            {
                if (!attempts.ContainsKey(uid)) unreported.Add((uid, test));
            }

            faults = _workerFaults.ToList();
            recyclings = _recyclings.ToList();
        }

        foreach (var (uid, test) in unreported)
        {
            // Results are recorded when a lane FINISHES, so a snapshot mid-lane would call a
            // test the worker already decided "indeterminate" — for a single-lane run that
            // would be nearly the whole batch, gutting the point of the snapshot. The live
            // stream's verdict fills that gap; what it cannot supply (error detail, duration,
            // the policy's disposition) stays absent rather than invented.
            var state = WorkerTestState.Indeterminate;
            string reason;
            if (heard.TryGetValue(uid, out var verdict) && verdict.State is { } heardState)
            {
                state = heardState;
                reason = "heard live from the worker; the run ended before the lane's results were recorded";
            }
            else if (inFlight.TryGetValue(uid, out var running))
            {
                reason = "the run was still executing this test when the snapshot was taken — " +
                         $"in flight {(int)running.InFlight.TotalSeconds}s on lane {running.Worker.Lane}";
            }
            else
            {
                // Indeterminate, never "failed" — the same rule a crashed worker's silence
                // gets: absence of evidence is not evidence of failure.
                reason = "the run had not reached this test when the snapshot was taken";
            }

            var outcome = new WorkerOutcome(uid, test.DisplayName, state)
            {
                ErrorMessage = state is WorkerTestState.Passed or WorkerTestState.Skipped ? null : reason,
                Traits = test.Traits
            };

            var placement = isIsolated(test.Traits)
                ? AttemptPlacement.IsolatedProcess
                : AttemptPlacement.Batched;

            var disposition = outcome.Succeeded ? Disposition.Pass : Disposition.FailAndContinue(reason);

            tests.Add(new TestReport
            {
                Uid = uid,
                DisplayName = test.DisplayName,
                Attempts = [new SupervisorAttempt(1, outcome, placement, disposition)]
            });
        }

        return new SupervisorResults
        {
            Tests = tests.OrderBy(t => t.DisplayName, StringComparer.Ordinal).ToList(),
            IsPartial = true,
            WorkersLaunched = _workersLaunched,
            WorkerFaults = faults,
            Recyclings = recyclings,
            StalledTests = ledger.Stalled,
            StallKills = stallKills(),
            TrackHeals = trackHeals(),
            Degradations = degradations(),
            WorkerMemory = _sampler?.Workers ?? [],
            TargetMemory = _sampler?.Targets ?? [],
            TestMemory = _sampler?.Tests ?? [],
            DurationCoverage = _durationCoverage,
            KnownTestDurations = KnownTestDurations,
            LanePlan = _lanePlan,
            LaneElapsed = laneElapsed(),
            FailOnCollapsed = FailOnCollapsed,
            Order = Order,
            Seed = _seed,
            ShardLeg = _shardLeg,
            Duration = live.Elapsed,
            WorkerLaunchTime = TimeSpan.FromTicks(Interlocked.Read(ref _launchTicks)),
            WorkerBusyTime = TimeSpan.FromTicks(Interlocked.Read(ref _busyTicks)),
            Lanes = _lanesPlanned
        };
    }

    private async Task<SupervisorResults> run(SupervisorRunPublisher? monitor, CancellationToken ct)
    {
        var attempts = new Dictionary<string, List<SupervisorAttempt>>(StringComparer.Ordinal);
        string? abortReason = null;

        _attempts = attempts;
        _ledger = new InFlightLedger(Time);
        _sampler = ResourceSampleInterval is null ? null : new MemorySampler(Time, _memoryTargets);
        ITimer? ticker = null;

        // Settled before anything runs and said out loud, so a run that found a coupling can be
        // run again in the same order (bobcat#578). A declared order has no seed.
        _seed = Order == RunOrder.Random ? Seed ?? Random.Shared.Next() : null;
        if (_seed is { } seed) Log?.Invoke($"Order: random, seed {seed}");
        _shardLeg = null;

        try
        {
            // Before any worker exists. Nothing downstream is meaningful if the environment is
            // broken, and finding that out per-test wastes the whole CI slot.
            var preflight = await runPreflight(ct);
            if (preflight is not null)
            {
                // The total is genuinely unknown — discovery never ran.
                monitor?.RunStarted(totalTests: null);

                return new SupervisorResults
                {
                    Tests = [],
                    AbortReason = preflight,
                    WorkersLaunched = 0
                };
            }

            var (tests, manifest) = await discover(ct);
            var discoveredCount = tests.Count;

            // Before the filter, so a hint's reach is decided against everything the worker has —
            // a filter narrows what runs, not what was declared.
            applyDeclaredHints(manifest, tests);

            // The same manifest names each test's specification, which is what lets a console
            // fold the forwarded per-test stream onto the worker's own scenario stream exactly
            // (issue #515). Also before the filter: the map is a lookup, and a filtered-out test
            // is simply never looked up.
            monitor?.BindSpecIdentities(SpecUidJoin.IdentityByUid(manifest, tests));

            if (Specifications.NarrowsAnything)
            {
                var (selected, missing) = selectSpecifications(manifest, tests);
                if (missing is not null)
                {
                    return new SupervisorResults
                    {
                        Tests = [],
                        AbortReason = missing,
                        WorkersLaunched = _workersLaunched
                    };
                }

                Log?.Invoke($"Selected {selected.Count} of {tests.Count} discovered test(s) by specification identity");
                tests = selected;
            }

            if (TestFilter is not null)
            {
                var discovered = tests.Count;
                tests = tests.Where(TestFilter).ToList();
                Log?.Invoke($"Filter kept {tests.Count} of {discovered} discovered test(s)");
            }

            // One leg of a run split across machines (bobcat#576), decided after every narrowing so
            // each leg splits the same list. An isolated test is a partition of its own, keyed by
            // what the ledger keys it by (display name, uid only where two share one) — never by
            // the uid alone, which on xUnit hashes the assembly path and so differs between machines.
            var emptyLeg = false;
            if (Shard is { } shard && tests.Count > 0)
            {
                var ledgerKeys = LedgerKeys.For(tests.Select(t => (t.Uid, t.DisplayName)).ToList());
                var classOf = partitionKey ?? WorkPlan.ClassOf;
                var leg = WorkPlan.Shard(tests, shard,
                    test => isIsolated(test.Traits) ? "isolated: " + ledgerKeys[test.Uid] : classOf(test),
                    KnownTestDurations);

                _shardLeg = leg;
                Log?.Invoke(leg.ToString());
                tests = leg.Tests;
                emptyLeg = tests.Count == 0;
            }

            // The bracket opens with the true post-filter total — something no single
            // worker knows.
            monitor?.RunStarted(tests.Count);

            if (tests.Count == 0)
            {
                return new SupervisorResults
                {
                    Tests = [],
                    // A leg of a sharded run with more legs than classes has nothing to run, and
                    // that is the split working, not a filter gone stale.
                    AbortReason = FailWhenNoTests && !emptyLeg ? noTestsReason(discoveredCount) : null,
                    WorkersLaunched = _workersLaunched,
                    Order = Order,
                    Seed = _seed,
                    ShardLeg = _shardLeg,
                    Distribution = Distribution
                };
            }

            var traits = tests.ToDictionary(t => t.Uid, t => t.Traits, StringComparer.Ordinal);

            // Kept so a test that never reports a result can still be named in the report — the
            // uid is a hash on some front-ends, and a hash makes triage a guessing game. Under
            // the gate because this is also Snapshot()'s planned-test set.
            lock (_recordGate)
            {
                foreach (var test in tests)
                {
                    _discoveredNames[test.Uid] = test.DisplayName;
                    _discoveredTests[test.Uid] = test;
                }
            }

            _ledger.TotalTests = tests.Count;

            // The degradation signal (bobcat#824) reads each finished test against its known
            // duration, through the same join the planner uses — so a ledger that matched nothing
            // (bobcat#663) also degrades nothing, and a first run never can.
            _degradation = KnownTestDurations is not null && DegradationWindow > 0
                ? new DegradationDetector(DegradationWindow, DegradationFactor, DegradationFloor,
                    WorkPlan.KnownDurationsByUid(tests.Select(t => (t.Uid, t.DisplayName)), KnownTestDurations))
                : null;

            // Isolation is decided from discovery metadata, before anything runs. That is the
            // point of Q4 in the #43 spike: traits arrive early enough to plan scheduling.
            var isolated = tests.Where(t => isIsolated(t.Traits)).Select(t => t.Uid).ToList();
            var batched = tests.Where(t => !isIsolated(t.Traits)).ToList();

            Log?.Invoke($"{tests.Count} test(s): {batched.Count} batched, {isolated.Count} isolated");

            // The extra targets' baseline (bobcat#702), before the first test touches them.
            if (_sampler is { } baseline) await baseline.SampleTargets(ct);

            ticker = startTicker();

            abortReason = await firstPass(batched, isolated, traits, attempts, ct);

            if (abortReason is null)
            {
                abortReason = await retryPasses(traits, attempts, ct);
            }
        }
        finally
        {
            ticker?.Dispose();
            await disposeLanes();
            if (_sampler is { } sampler) await sampler.FinishTargets();

            // A heal whose after-pace window never filled is announced now, with whatever the
            // run measured after it — never left unannounced because the run was short.
            announceHeals(_degradation?.PartialAfterPace());
        }

        return new SupervisorResults
        {
            Tests = attempts
                .Select(pair => new TestReport
                {
                    Uid = pair.Key,
                    DisplayName = reportNameOf(pair.Key, pair.Value),
                    Attempts = pair.Value
                })
                .OrderBy(t => t.DisplayName, StringComparer.Ordinal)
                .ToList(),
            AbortReason = abortReason,
            WorkersLaunched = _workersLaunched,
            WorkerFaults = _workerFaults,
            Recyclings = _recyclings,
            StalledTests = _ledger.Stalled,
            StallKills = stallKills(),
            TrackHeals = trackHeals(),
            Degradations = degradations(),
            WorkerMemory = _sampler?.Workers ?? [],
            TargetMemory = _sampler?.Targets ?? [],
            TestMemory = _sampler?.Tests ?? [],
            DurationCoverage = _durationCoverage,
            KnownTestDurations = KnownTestDurations,
            LanePlan = _lanePlan,
            LaneElapsed = laneElapsed(),
            FailOnCollapsed = FailOnCollapsed,
            Order = Order,
            Seed = _seed,
            ShardLeg = _shardLeg,
            Distribution = Distribution
        };
    }

    private string noTestsReason(int discovered)
    {
        var reason = discovered == 0
            ? "No tests to run: the worker discovered none."
            : $"No tests to run: {discovered} test(s) were discovered and the selection kept none.";

        reason += " FailWhenNoTests is set, so an empty run is refused rather than reported as a pass.";
        Log?.Invoke(reason);
        return reason;
    }

    private IReadOnlyList<StallKill> stallKills()
    {
        lock (_recordGate) return _stallKills.ToList();
    }

    private IReadOnlyList<TrackHeal> trackHeals()
    {
        lock (_recordGate) return _trackHeals.ToList();
    }

    private IReadOnlyList<RunDegradation> degradations()
    {
        lock (_recordGate) return _degradations.ToList();
    }

    private async Task<string?> runPreflight(CancellationToken ct)
    {
        // Recyclable infrastructure is supervisor-owned, so the supervisor is the only thing
        // that can check it before the run starts.
        Preflight.AddResourceChecks(_recyclable.Values);
        if (Preflight.IsEmpty) return null;

        var results = await Preflight.Run(ct);
        if (results.Succeeded()) return null;

        var description = Bobcat.Runtime.Preflight.Describe(results);
        Log?.Invoke(description);
        return description;
    }

    private (List<WorkerTest> Selected, string? Missing) selectSpecifications(
        SpecManifest? manifest, IReadOnlyList<WorkerTest> tests)
    {
        if (manifest is null)
        {
            return ([], "Specifications were selected by identity, but the worker wrote no spec manifest to join them "
                        + "to its tests (is it a Bobcat spec suite, and is ReadWorkerRecoveryHints on?)");
        }

        var uidsByIdentity = SpecUidJoin.UidsByIdentity(manifest, tests);
        var uids = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();

        foreach (var identity in Specifications.Identities)
        {
            if (uidsByIdentity.TryGetValue(identity, out var joined) && joined.Count > 0) uids.UnionWith(joined);
            else missing.Add(identity);
        }

        if (missing.Count > 0)
        {
            return ([], $"No discovered test runs {(missing.Count == 1 ? "the specification" : "these specifications")}: "
                        + string.Join(", ", missing));
        }

        return (tests.Where(test => uids.Contains(test.Uid)).ToList(), null);
    }

    private async Task<(IReadOnlyList<WorkerTest> Tests, SpecManifest? Manifest)> discover(CancellationToken ct)
    {
        if (!ReadWorkerRecoveryHints)
        {
            return (await discoverWith(WorkerLaunchContext.Discovery, ct), null);
        }

        // Discovery is when the worker loads its assembly and enumerates without running, which
        // is exactly when a suite answers BOBCAT_LIST_SPECS. Only the discovery worker is asked:
        // a lane is running tests, and a run is not a listing.
        var path = Path.Combine(Path.GetTempPath(), $"bobcat-supervisor-{Guid.NewGuid():N}.specs.json");
        var context = WorkerLaunchContext.Discovery with
        {
            Environment = new Dictionary<string, string> { [SpecManifest.PathVariable] = path }
        };

        try
        {
            var tests = await discoverWith(context, ct);
            return (tests, readManifest(path));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { /* a leftover listing in a temp directory is not worth a failure */ }
        }
    }

    private async Task<IReadOnlyList<WorkerTest>> discoverWith(WorkerLaunchContext context, CancellationToken ct)
    {
        // Discovery gets its own short-lived worker: it must not inherit state from, or leave
        // state in, a process that will go on to run tests.
        await using var worker = await launchWorker(context, ct);
        return await worker.Discover(ct);
    }

    private SpecManifest? readManifest(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            return SpecManifest.Read(path);
        }
        catch (Exception e)
        {
            // The manifest is a courtesy from the worker, and so are the hints in it. One that
            // cannot be read costs the run its declared hints, never the run itself.
            Log?.Invoke($"The worker's spec manifest could not be read, so its recovery hints are not in force: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Turn the hints a worker's manifest declares into <see cref="RecoveryHint"/>s scoped to the
    /// uids discovery reported, and add them to <see cref="RecoveryHints"/> (issue #469).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The join is the one place this can be lossy. A manifest names the class and method a hint
    /// was declared on; the supervisor runs uids. Discovery's <c>location.type</c> and
    /// <c>location.method</c> make the join exact on a front-end that reports them, and the display
    /// name — <c>Namespace.Class.Method</c> on xUnit v3 — is the fallback. A test that neither
    /// places is reached by assembly-wide hints only, which is the rule's own fallback: with
    /// nothing narrower known, the widest declaration speaks.
    /// </para>
    /// <para>
    /// One <see cref="RecoveryHint"/> per declaration, carrying the set of uids it reaches, rather
    /// than one per test — so the report's "declared on" names the declaration once.
    /// </para>
    /// </remarks>
    private void applyDeclaredHints(SpecManifest? manifest, IReadOnlyList<WorkerTest> tests)
    {
        foreach (var previous in _declaredHints) RecoveryHints.Remove(previous);
        _declaredHints.Clear();

        if (manifest?.RecoveryHints is not { Count: > 0 } declared) return;

        var placed = tests.Select(test => (test.Uid, Place: PlaceOf(test))).ToList();

        foreach (var entry in declared)
        {
            var uids = entry.Scope == HintScope.Global
                ? null
                : placed.Where(t => entry.Covers(t.Place.TestClass, t.Place.TestMethod)).Select(t => t.Uid).ToList();

            var hint = entry.ToRecoveryHint(uids);
            RecoveryHints.Add(hint);
            _declaredHints.Add(hint);
        }

        Log?.Invoke($"{_declaredHints.Count} recovery hint(s) declared by the worker are in force");
    }

    /// <summary>The class and method a discovered test is declared as, as best discovery says.</summary>
    internal static (string? TestClass, string? TestMethod) PlaceOf(WorkerTest test)
    {
        if (test.TestClass is { Length: > 0 } && test.TestMethod is { Length: > 0 })
        {
            return (test.TestClass, test.TestMethod);
        }

        // xUnit v3's default display name is Namespace.Class.Method, with any theory arguments in
        // parentheses after it. A custom display name will not split this way, and then the test
        // is reached only by assembly-wide hints — never by the wrong class's.
        var name = test.DisplayName;
        if (string.IsNullOrWhiteSpace(name)) return (null, null);

        var openParen = name.IndexOf('(');
        var withoutArguments = (openParen > 0 ? name[..openParen] : name).Trim();
        var dot = withoutArguments.LastIndexOf('.');

        return dot > 0 && dot < withoutArguments.Length - 1
            ? (withoutArguments[..dot], withoutArguments[(dot + 1)..])
            : (null, null);
    }

    private async Task<string?> firstPass(
        IReadOnlyList<WorkerTest> batched,
        IReadOnlyList<string> isolated,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> traits,
        Dictionary<string, List<SupervisorAttempt>> attempts,
        CancellationToken ct)
    {
        if (batched.Count > 0 && Distribution == Distribution.Lazy)
        {
            if (await lazyFirstPass(batched, traits, attempts, ct) is { } lazyAbort) return lazyAbort;
        }
        else if (batched.Count > 0)
        {
            var plan = WorkPlan.Build(batched, MaxParallelWorkers, partitionKey, KnownTestDurations, Order, _seed ?? 0);
            _lanesPlanned = Math.Max(_lanesPlanned, plan.Count);
            _lanePlan = plan;

            if (Order == RunOrder.Random)
            {
                var key = partitionKey ?? WorkPlan.ClassOf;
                lock (_gate)
                {
                    foreach (var test in batched) _partitionOfTest[test.Uid] = key(test);
                    foreach (var lane in plan)
                    {
                        for (var rank = 0; rank < lane.Partitions.Count; rank++) _partitionRank[lane.Partitions[rank]] = rank;
                    }
                }
            }

            // Said out loud (bobcat#663): a ledger keyed by uids from another machine or TFM can
            // match nothing, and the run then reads exactly like a duration-balanced one.
            _durationCoverage = WorkPlan.CoverageOf(batched, KnownTestDurations);
            if (_durationCoverage is { } coverage) Log?.Invoke(coverage.ToString());
            notify(observer => observer.LanesPlanned(plan, _durationCoverage));

            if (plan.Count > 1)
            {
                Log?.Invoke($"{plan.Count} lanes: " +
                            string.Join(", ", plan.Select(l => $"{l.Uids.Count} test(s) in {l.Partitions.Count} class(es)")));
            }

            // Sized before any lane starts, so each task owns its slot outright.
            lock (_gate)
            {
                while (_lanes.Count < plan.Count) _lanes.Add(null);
                foreach (var lane in plan)
                {
                    foreach (var uid in lane.Uids) _laneOfTest[uid] = lane.Index;
                }
            }

            var results = await Task.WhenAll(plan.Select(lane => runLane(lane.Index, lane.Uids, ct)));

            // Recording is deliberately serial and in lane order: it mutates the attempt history
            // and consults the policy, and a run's report should not depend on which worker
            // happened to finish first.
            foreach (var (index, result, elapsed) in results.OrderBy(r => r.Index))
            {
                lock (_recordGate) _laneElapsed[index] = elapsed;
                if (result.Crashed) invalidateLane(index, result.Fault!);

                // A death the supervisor ordered over a stall (issue #173) or to heal a degraded
                // track (bobcat#824) is not a worker fault — it is the supervisor's own action,
                // reported on StallKills / TrackHeals.
                var killed = consumeKill(index);
                if (killed is null) recordFault(result, index);

                var abort = record(result, AttemptPlacement.Batched, traits, attempts, killed);
                if (abort is not null) return abort;
            }

            // Every lane has returned: if the run degraded while they ran, heal before anything
            // else is launched against the service.
            if (await healIfPending(ct) is { } healAbort) return healAbort;
        }

        foreach (var uid in isolated)
        {
            ct.ThrowIfCancellationRequested();

            Log?.Invoke($"running alone: {nameOf(uid)}");
            var (result, killed) = await runAlone(uid, WorkerPurpose.Isolated, ct);

            var abort = record(result, AttemptPlacement.IsolatedProcess, traits, attempts, killed);
            if (abort is not null) return abort;
            if (await healIfPending(ct) is { } healAbort) return healAbort;
        }

        return null;
    }

    /// <summary>
    /// The first pass under <c>Distribution.Lazy</c> (bobcat#577): the lanes pull class
    /// partitions from one queue, one request per partition into each lane's long-lived worker, until
    /// the queue is empty.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Recorded in dequeue order.</b> Each pulled partition's result is kept at its position in the
    /// queue and recorded serially once the lanes return. That is the eager path's rule (a report must
    /// not depend on which worker finished first) restated for a queue: the partitions left the queue
    /// in a deterministic order, even though which lane took each did not.
    /// </para>
    /// <para>
    /// <b>Waves.</b> A pending heal or a stall abort stops every lane pulling; the lanes return, what
    /// they ran is recorded, the heal runs with nothing in flight, and the lanes start pulling again on
    /// fresh workers where the queue left off. Without either, the whole queue is one wave.
    /// </para>
    /// <para>
    /// <b>A dead worker is replaced at once</b>, inside the lane, rather than at recording time as the
    /// eager path does: the lane has more to pull, and pulling into a corpse would fail every class
    /// after it. A kill the supervisor ordered (stall, heal) is read for a partition right after its
    /// request returns, so it marks the class the kill landed on and no other.
    /// </para>
    /// </remarks>
    private async Task<string?> lazyFirstPass(
        IReadOnlyList<WorkerTest> batched,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> traits,
        Dictionary<string, List<SupervisorAttempt>> attempts,
        CancellationToken ct)
    {
        var queue = WorkPlan.Queue(batched, partitionKey, KnownTestDurations, Order, _seed ?? 0);
        var laneCount = Math.Max(1, Math.Min(MaxParallelWorkers, queue.Count));
        _lanesPlanned = Math.Max(_lanesPlanned, laneCount);

        _durationCoverage = WorkPlan.CoverageOf(batched, KnownTestDurations);
        if (_durationCoverage is { } coverage) Log?.Invoke(coverage.ToString());

        Log?.Invoke($"Distribution: lazy, {queue.Count} class(es) queued " +
                    (Order == RunOrder.Random ? "in the seed's order" : "longest first") +
                    $", pulled by {laneCount} lane(s)");

        var pulled = new (int Lane, WorkerRunResult Result, InducedKill? Killed)[queue.Count];
        var observed = Enumerable.Range(0, laneCount).Select(_ => new List<WorkPartition>()).ToArray();
        var elapsed = new TimeSpan[laneCount];
        var cursor = 0;

        lock (_gate)
        {
            while (_lanes.Count < laneCount) _lanes.Add(null);

            // A random order's retries run a lane's classes one request each in queue order, and
            // runPartitionsInOrder reads them from these books.
            for (var position = 0; position < queue.Count; position++)
            {
                foreach (var uid in queue[position].Uids) _partitionOfTest[uid] = queue[position].Key;
                _partitionRank[queue[position].Key] = position;
            }
        }

        bool stopPulling()
        {
            lock (_recordGate) return _pendingHeal is not null || _healing || _stallAbort is not null;
        }

        async Task pull(int lane)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                // Read before _gate is taken: degrade() takes _recordGate and then _gate, so taking
                // them the other way round here could deadlock against it.
                if (stopPulling()) return;

                int position;
                lock (_gate)
                {
                    if (cursor >= queue.Count) return;
                    position = cursor++;

                    // Where a same-process retry of any of these tests goes back to.
                    foreach (var uid in queue[position].Uids) _laneOfTest[uid] = lane;
                }

                var partition = queue[position];
                var worker = await laneWorker(lane, ct);
                notify(observer => observer.LaneStarted(lane, partition.Uids));

                WorkerRunResult result;
                var started = Stopwatch.GetTimestamp();
                try
                {
                    result = await worker.Run(partition.Uids, ct);
                }
                finally
                {
                    var spent = Stopwatch.GetElapsedTime(started);
                    elapsed[lane] += spent;
                    Interlocked.Add(ref _busyTicks, spent.Ticks);
                }

                notify(observer => observer.LaneFinished(lane, result));
                observed[lane].Add(partition);

                var killed = consumeKill(lane);
                if (result.Crashed)
                {
                    invalidateLane(lane, result.Fault!);
                }
                else if (killed is not null)
                {
                    // The kill was aimed at this worker but its request finished first: the kill is
                    // still on its way, so the next class must not be handed to it.
                    invalidateLane(lane, "killed by the supervisor after its class finished");
                }

                pulled[position] = (lane, result, killed);
            }
        }

        var recorded = 0;
        while (recorded < queue.Count)
        {
            await Task.WhenAll(Enumerable.Range(0, laneCount).Select(pull));

            int reached;
            lock (_gate) reached = cursor;

            for (; recorded < reached; recorded++)
            {
                var (lane, result, killed) = pulled[recorded];
                if (killed is null) recordFault(result, lane);

                var abort = record(result, AttemptPlacement.Batched, traits, attempts, killed);
                if (abort is not null) return abort;
            }

            lock (_recordGate)
            {
                if (_stallAbort is { } stallAbort) return stallAbort;
            }

            if (await healIfPending(ct) is { } healAbort) return healAbort;
        }

        // What the lanes actually ran, for the report: a lazy run has no plan to set it against.
        _lanePlan = Enumerable.Range(0, laneCount)
            .Where(lane => observed[lane].Count > 0)
            .Select(lane => new WorkLane(
                lane,
                observed[lane].SelectMany(p => p.Uids).ToList(),
                observed[lane].Aggregate(TimeSpan.Zero, (sum, p) => sum + p.Estimate))
            {
                Partitions = observed[lane].Select(p => p.Key).ToList()
            })
            .ToList();

        lock (_recordGate)
        {
            for (var lane = 0; lane < laneCount; lane++)
            {
                if (observed[lane].Count > 0) _laneElapsed[lane] = elapsed[lane];
            }
        }

        if (_lanePlan.Count > 1)
        {
            Log?.Invoke($"{_lanePlan.Count} lanes pulled: " +
                        string.Join(", ", _lanePlan.Select(l => $"{l.Uids.Count} test(s) in {l.Partitions.Count} class(es)")));
        }

        return null;
    }

    /// <summary>
    /// Keeps retrying while the policy asks for it and the budget allows. Each pass re-consults
    /// the policy with the latest outcome, so a test can change its mind about what it needs.
    /// </summary>
    private async Task<string?> retryPasses(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> traits,
        Dictionary<string, List<SupervisorAttempt>> attempts,
        CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // A degradation the previous pass's last result left pending is healed before this
            // pass launches anything — the heal always runs with nothing in flight.
            if (await healIfPending(ct) is { } pendingHealAbort) return pendingHealAbort;

            var sameProcess = new List<string>();
            var freshProcess = new List<string>();
            var afterRecycle = new List<(string Uid, IReadOnlyList<string> Resources)>();

            foreach (var (uid, history) in attempts)
            {
                var latest = history[^1];
                if (latest.Succeeded) continue;
                if (!latest.Disposition.IsRetry || latest.Unsupported is not null) continue;

                if (latest.Disposition.Kind == DispositionKind.RetryAfterRecycle)
                {
                    afterRecycle.Add((uid, latest.Disposition.Resources));
                }
                else if (latest.Disposition.Kind == DispositionKind.RetryInFreshProcess ||
                         isIsolated(traitsFor(traits, uid)))
                {
                    freshProcess.Add(uid);
                }
                else
                {
                    sameProcess.Add(uid);
                }

                // Announced here rather than from record(...): by this point the budget and the
                // resolve step have had their say, so a retry that was requested and not honoured
                // never reaches a watcher as though it were about to happen. The attempt number
                // is the supervisor's — the worker that runs it counts from one, whichever
                // process it lands in.
                notify(observer => observer.RetryScheduled(uid, history.Count + 1, latest.Disposition));
            }

            if (sameProcess.Count == 0 && freshProcess.Count == 0 && afterRecycle.Count == 0) return null;

            // Nothing pending needs a warm lane, so stop paying for them: every retry from here
            // launches its own process, and idle lanes at peak working set are what pushes a
            // memory-constrained runner over the edge.
            if (ReleaseIdleLanes && !_lanesReleased && sameProcess.Count == 0)
            {
                Log?.Invoke("releasing idle lane worker(s) before fresh-process retries");
                await disposeLanes();
                _lanesReleased = true;
            }

            if (sameProcess.Count > 0)
            {
                Log?.Invoke($"retrying {sameProcess.Count} test(s) in place: " +
                            string.Join(", ", sameProcess.Select(nameOf)));

                // Back to the lane the test already ran in, not merely to some warm process. A
                // class's static state lives in the process that ran it, so retrying elsewhere
                // would be a fresh-process retry wearing a same-process label.
                var byLane = sameProcess
                    .GroupBy(uid => _laneOfTest.TryGetValue(uid, out var lane) ? lane : 0)
                    .OrderBy(g => g.Key)
                    .ToList();

                var results = await Task.WhenAll(byLane.Select(g => runLane(g.Key, g.ToList(), ct)));

                foreach (var (index, result, _) in results.OrderBy(r => r.Index))
                {
                    if (result.Crashed) invalidateLane(index, result.Fault!);

                    var killed = consumeKill(index);
                    if (killed is null) recordFault(result, index);

                    var abort = record(result, AttemptPlacement.SameProcess, traits, attempts, killed);
                    if (abort is not null) return abort;
                }

                if (await healIfPending(ct) is { } healAbort) return healAbort;
            }

            foreach (var uid in freshProcess)
            {
                ct.ThrowIfCancellationRequested();

                Log?.Invoke($"retrying alone in a fresh process: {nameOf(uid)}{failedWith(attempts, uid)}");
                var (result, killed) = await runAlone(uid, WorkerPurpose.Isolated, ct);

                var abort = record(result, AttemptPlacement.IsolatedProcess, traits, attempts, killed);
                if (abort is not null) return abort;
                if (await healIfPending(ct) is { } healAbort) return healAbort;
            }

            foreach (var (uid, resources) in afterRecycle)
            {
                ct.ThrowIfCancellationRequested();

                // Recycle FIRST, then run alone in a fresh process. Reusing the shared worker
                // would leave it connected to the broker we just threw away.
                var recycleFailure = await recycle(resources, ct);
                if (recycleFailure is not null) return recycleFailure;

                Log?.Invoke($"retrying after recycling [{string.Join(", ", resources)}]: {nameOf(uid)}{failedWith(attempts, uid)}");
                var (result, killed) = await runAlone(uid, WorkerPurpose.Recycled, ct);

                var abort = record(result, AttemptPlacement.RecycledProcess, traits, attempts, killed);
                if (abort is not null) return abort;
                if (await healIfPending(ct) is { } healAbort) return healAbort;
            }
        }
    }

    /// <summary>A dedicated process running exactly one test, then thrown away.</summary>
    private async Task<(WorkerRunResult Result, InducedKill? Killed)> runAlone(
        string uid, WorkerPurpose purpose, CancellationToken ct)
    {
        // Lane 0: these never run while the pool is running, so reusing the first slot's
        // per-worker resources cannot collide with anything.
        await using var worker = await launchWorker(new WorkerLaunchContext(0, purpose), ct);

        // Registered so the stall ticker can find (and kill) it — a solo retry can wedge too.
        Volatile.Write(ref _aloneWorker, worker);
        WorkerRunResult result;
        try
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                result = await worker.Run([uid], ct);
            }
            finally
            {
                Interlocked.Add(ref _busyTicks, Stopwatch.GetElapsedTime(started).Ticks);
            }
        }
        finally
        {
            Volatile.Write(ref _aloneWorker, null);
        }

        var killed = consumeKill(lane: null);

        // Not a lane: this process ran one test alone and is about to be thrown away. A death
        // the supervisor itself ordered — over a stall, or to heal — is not a fault.
        if (killed is null) recordFault(result, lane: null);
        return (result, killed);
    }

    /// <summary>Why the supervisor killed a worker of its own accord, when it did.</summary>
    private enum InducedKill
    {
        /// <summary>The stall escalation (issue #173).</summary>
        Stall,

        /// <summary>Pausing a degraded run so its track can be healed (bobcat#824).</summary>
        Heal
    }

    /// <summary>
    /// Records outcomes and asks the policy what to do next. Returns an abort reason when a
    /// policy said to stop the whole run — or when the stall escalation did (issue #173).
    /// </summary>
    /// <param name="killed">
    /// Set when this result came from a worker the supervisor itself killed — over a stall, or
    /// to heal a degraded track. Its indeterminate outcomes are then the supervisor's own doing —
    /// the test that was in flight and the batch-mates that died alongside it — so they take the
    /// stall or heal dispositions directly instead of consulting the policy or spending the
    /// retry budget.
    /// </param>
    private string? record(
        WorkerRunResult result,
        AttemptPlacement placement,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> traits,
        Dictionary<string, List<SupervisorAttempt>> attempts,
        InducedKill? killed = null)
    {
        foreach (var reported in result.Outcomes)
        {
            var outcome = named(reported);

            List<SupervisorAttempt>? history;
            lock (_recordGate)
            {
                if (!attempts.TryGetValue(outcome.Uid, out history))
                {
                    history = [];
                    attempts[outcome.Uid] = history;
                }

                // A real verdict supersedes a pending stall retry — the race where the test
                // finished in the instant between detection and the kill landing. Same for a
                // test the heal's kill was aimed at.
                if (outcome.State != WorkerTestState.Indeterminate)
                {
                    _pendingStallRetry.Remove(outcome.Uid);
                    _healInFlight.Remove(outcome.Uid);
                }
            }

            var attemptNumber = history.Count + 1;
            var testTraits = traitsFor(traits, outcome.Uid);

            if (killed is { } cause && outcome.State == WorkerTestState.Indeterminate)
            {
                var induced = new SupervisorAttempt(
                    attemptNumber, outcome, placement,
                    cause == InducedKill.Stall ? stallDisposition(outcome) : healDisposition(outcome))
                {
                    StallInduced = cause == InducedKill.Stall,
                    HealInduced = cause == InducedKill.Heal
                };

                lock (_recordGate) history.Add(induced);
                notify(observer => observer.AttemptRecorded(outcome.Uid, induced));
                continue;
            }

            var decided = policy.Decide(new AttemptContext
            {
                TestId = outcome.Uid,
                Title = outcome.DisplayName,
                AttemptNumber = attemptNumber,
                Succeeded = outcome.Succeeded,
                FailureLevel = failureLevelFor(outcome),
                Exception = exceptionFor(outcome),
                // Set explicitly: deriving it from ExceptionFor's stand-in would report
                // WorkerFailureException, which describes our wrapper rather than the failure.
                Failure = FailureSignature.FromReportedType(outcome.ErrorType, outcome.ErrorMessage),
                Traits = testTraits,
                RetriesAvailable = RetryBudget.CanRetry(outcome.Uid, testTraits),
                AttemptsAllowed = RetryBudget.AttemptsAllowedFor(testTraits)
            }) ?? Disposition.FailAndContinue("failed");

            var (effective, unsupported) = resolve(decided, outcome.Uid, testTraits);

            var recorded = new SupervisorAttempt(attemptNumber, outcome, placement, effective)
            {
                Unsupported = unsupported
            };

            lock (_recordGate) history.Add(recorded);
            notify(observer => observer.AttemptRecorded(outcome.Uid, recorded));

            if (effective.Kind == DispositionKind.AbortRun) return effective.Reason;
        }

        // The stall escalation's abort (issue #173): raised on the ticker's thread, honoured
        // here on the run's own flow, after this result's outcomes were still recorded — the
        // same manners as a policy's AbortRun, and the same "everything learned so far
        // survives" rule as a failed recycle.
        lock (_recordGate) return _stallAbort;
    }

    /// <summary>
    /// Gives an outcome the name discovery knew it by, when the worker supplied none of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A synthesized <see cref="WorkerTestState.Indeterminate"/> outcome carries the uid as its
    /// display name, because the only thing the client knows about a test nobody reported is the
    /// uid it asked for. On front-ends whose uid is a hash — an environment-dependent xUnit theory
    /// identity, for instance — that report names a 64-character hash and triage becomes a
    /// guessing game. The supervisor ran discovery, so it is the one thing in the run that still
    /// has the human-readable name.
    /// </para>
    /// <para>
    /// The condition is "this outcome has no name but its uid", not "this outcome is
    /// indeterminate": it is a fallback for a missing name, and it never overwrites a name a
    /// worker actually reported.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A test's discovered display name for a log line, never its uid — on xUnit the uid is a
    /// hash that names nothing (bobcat#662, the #82 rule for log lines).
    /// </summary>
    private string nameOf(string uid)
        => _discoveredNames.TryGetValue(uid, out var name) && !string.IsNullOrWhiteSpace(name) ? name : uid;

    /// <summary>What the attempt being retried failed with, for the retry's log line (bobcat#662).</summary>
    private static string failedWith(Dictionary<string, List<SupervisorAttempt>> attempts, string uid)
    {
        if (!attempts.TryGetValue(uid, out var history) || history.Count == 0) return "";

        var outcome = history[^1].Outcome;
        var what = outcome.ErrorType ?? outcome.State.ToString().ToLowerInvariant();
        return $" (attempt {history[^1].AttemptNumber} {(outcome.ErrorType is null ? "was" : "failed with")} {what})";
    }

    /// <summary>
    /// The name a test is reported, and so recorded in the ledger, under. A collapsed theory
    /// (bobcat#649) reports each row's name under one uid, so its last outcome carries whichever
    /// row decided the fold — and that moves from run to run. Discovery named the test by its
    /// method, and that is the key <see cref="WorkPlan"/> looks its duration up by (bobcat#747).
    /// </summary>
    private string reportNameOf(string uid, IReadOnlyList<SupervisorAttempt> history)
        => history.Any(a => a.Outcome.IsCollapsed) &&
           _discoveredNames.TryGetValue(uid, out var discovered) &&
           !string.IsNullOrWhiteSpace(discovered)
            ? discovered
            : history[^1].Outcome.DisplayName;

    private WorkerOutcome named(WorkerOutcome outcome)
        => outcome.DisplayName == outcome.Uid &&
           _discoveredNames.TryGetValue(outcome.Uid, out var discovered) &&
           discovered != outcome.Uid
            ? outcome with { DisplayName = discovered }
            : outcome;

    /// <summary>
    /// Turns a policy's wish into what will actually happen. Anything not honoured is recorded
    /// with its reason rather than silently downgraded — a report that implies a retry which
    /// never happened is worse than no report.
    /// </summary>
    private (Disposition Effective, string? Unsupported) resolve(
        Disposition decided, string uid, IReadOnlyDictionary<string, string> traits)
    {
        if (!decided.IsRetry) return (decided, null);

        if (decided.Kind == DispositionKind.RetryInProcess && _lanesReleased)
        {
            // The process that ran the test is gone; rerunning "in process" elsewhere would be
            // a fresh-process retry wearing a same-process label.
            return (decided,
                "RetryInProcess was requested after the lane workers were released " +
                "(ReleaseIdleLanes) — this attempt was NOT retried.");
        }

        if (decided.Kind == DispositionKind.RetryAfterRecycle)
        {
            // Naming a resource nobody registered is a wiring mistake, and silently retrying
            // without recycling would hide it behind an ordinary flaky-test failure.
            var unknown = decided.Resources.Where(r => !_recyclable.ContainsKey(r)).ToList();
            if (unknown.Count > 0)
            {
                return (decided,
                    $"RetryAfterRecycle names [{string.Join(", ", unknown)}], which " +
                    (unknown.Count == 1 ? "is" : "are") + " not registered with the supervisor — " +
                    "this attempt was NOT retried. Register with AddRecyclableResource(...).");
            }
        }

        if (RetryBudget.TryConsume(uid, traits, out var denial)) return (decided, null);

        return (Disposition.FailAndContinue($"a retry was requested ({decided.Reason}) but {denial}"), null);
    }

    /// <summary>
    /// The level a worker's verdict is judged at. A failure the worker reports as a
    /// <see cref="SpecCatastrophicException"/> is <see cref="FailureLevel.Catastrophic"/> whatever
    /// state the framework gave it (xUnit reports a thrown exception as <c>failed</c>), so
    /// <see cref="DefaultFailurePolicy"/> aborts the run instead of carrying on or retrying it
    /// (issue #538).
    /// </summary>
    /// <remarks>
    /// Out of process the exception type is only ever a name read off the message, so this is
    /// best effort: a framework that erases the type on the wire (TUnit) degrades to the
    /// state-based mapping below — the run carries on, exactly as it did before.
    /// </remarks>
    private static FailureLevel failureLevelFor(WorkerOutcome outcome) => outcome.State switch
    {
        WorkerTestState.Passed or WorkerTestState.Skipped => FailureLevel.None,
        _ when IsCatastrophic(outcome.ErrorType) => FailureLevel.Catastrophic,
        WorkerTestState.Failed => FailureLevel.Assertion,
        _ => FailureLevel.Critical
    };

    /// <summary>
    /// Whether a reported exception type names <see cref="SpecCatastrophicException"/>, by its
    /// simple or full name. Exact, not a suffix match: an application's own type that happens to
    /// share the simple name inside another namespace is not Bobcat's signal to stop the run.
    /// <see cref="SpecEnvironmentLostException"/> counts too (bobcat#539): it is what a worker's
    /// later scenarios fail with once its environment is lost, and where the first failure was a
    /// fixture's, the framework may report it under its own wrapper type.
    /// </summary>
    internal static bool IsCatastrophic(string? errorType)
        => errorType is not null &&
           (errorType == typeof(SpecCatastrophicException).FullName ||
            errorType == nameof(SpecCatastrophicException) ||
            errorType == typeof(SpecEnvironmentLostException).FullName ||
            errorType == nameof(SpecEnvironmentLostException));

    private static Exception? exceptionFor(WorkerOutcome outcome)
        => outcome.Succeeded
            ? null
            : new WorkerFailureException(outcome.ErrorType, outcome.ErrorMessage ?? outcome.State.ToString());

    private static bool isIsolated(IReadOnlyDictionary<string, string> traits)
        => traits.TryGetValue(ResilienceTags.Isolated, out var value) &&
           value.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, string> traitsFor(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> traits, string uid)
        => traits.TryGetValue(uid, out var found)
            ? found
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Throws the named resources away and stands fresh ones up. A recycle that fails is
    /// catastrophic by nature — the retry would run against infrastructure in an unknown state,
    /// so it is better to stop than to produce a result nobody can trust.
    /// </summary>
    private async Task<string?> recycle(IReadOnlyList<string> resources, CancellationToken ct)
    {
        foreach (var name in resources)
        {
            if (!_recyclable.TryGetValue(name, out var resource)) continue;

            Log?.Invoke($"recycling {name}");

            try
            {
                await resource.Recycle(ct);
                lock (_recordGate) _recyclings.Add(name);
                notify(observer => observer.ResourceRecycled(name));
            }
            catch (Exception e)
            {
                // Reported as an abort rather than thrown, so everything already learned this
                // run survives. A thrown exception here would discard every result collected
                // so far, which is the opposite of useful when infrastructure breaks late.
                return $"Recycling the resource '{name}' failed, so the retry would run against " +
                       $"infrastructure in an unknown state: {e.Message}";
            }
        }

        return null;
    }

    /// <summary>Keeps a worker's dying words so the report can explain an indeterminate result.</summary>
    /// <param name="lane">The lane whose worker died, or null for a one-test process.</param>
    private void recordFault(WorkerRunResult result, int? lane)
    {
        if (result.Fault is null) return;

        lock (_recordGate) _workerFaults.Add(result.Fault);
        var fault = new WorkerFault(result.Fault, result.ExitCode, result.StandardError, lane, result.ProcessId);
        notify(observer => observer.WorkerFaulted(fault));
    }

    /// <summary>How often the run ticker wakes to check for stalls between heartbeats.</summary>
    /// <remarks>
    /// Deliberately not derived from the thresholds: <see cref="StallThresholdFor"/> is a
    /// function, so there is no minimum to derive, and a once-a-second scan of a small
    /// dictionary costs nothing against a run measured in minutes.
    /// </remarks>
    internal static readonly TimeSpan StallCheckPeriod = TimeSpan.FromSeconds(1);

    /// <summary>
    /// One timer serves every periodic surface (issues #145/#148/#149): stalls are checked
    /// every wake, while the heartbeat and the memory sampler each fire only when their own
    /// interval has elapsed (each consumes its own beat). Null when nothing is configured —
    /// an unconfigured run schedules nothing at all.
    /// </summary>
    private ITimer? startTicker()
    {
        var cadences = new List<TimeSpan>();
        if (StallThreshold is not null || StallThresholdFor is not null) cadences.Add(StallCheckPeriod);
        if (HeartbeatInterval is { } beat) cadences.Add(beat);
        if (ResourceSampleInterval is { } sample) cadences.Add(sample);

        if (cadences.Count == 0) return null;

        var period = cadences.Min();
        return Time.CreateTimer(_ => tick(), null, period, period);
    }

    private void tick()
    {
        // Skipped, not queued: ticks must not stack up behind a slow observer, and a missed
        // beat costs nothing when the next one is a second away.
        if (Interlocked.CompareExchange(ref _ticking, 1, 0) != 0) return;

        try
        {
            if (_ledger is not { } ledger) return;

            foreach (var stalled in ledger.DetectStalls(stallThresholdFor))
            {
                Log?.Invoke(
                    $"STALLED: {stalled.DisplayName} has been in flight " +
                    $"{(int)stalled.InFlight.TotalSeconds}s on lane {stalled.Worker.Lane}" +
                    (stalled.Worker.ProcessId is { } pid ? $" (pid {pid})" : ""));

                var report = stalled;
                notify(observer =>
                    observer.TestStalled(report.Worker, report.Uid, report.DisplayName, report.InFlight));

                // A stall is a degradation too (bobcat#824): reported as one, and healed instead
                // of escalated when a handler owns the response. Otherwise detection reports
                // (above, unchanged) and acting on it is the opt-in second decision (issue #173).
                var healed = degrade(new RunDegradation(
                    DegradationCause.Stall,
                    $"{stalled.DisplayName} stalled: {(int)stalled.InFlight.TotalSeconds}s in flight, past its stall threshold",
                    _degradation?.PaceOf(stalled.Uid, stalled.InFlight),
                    [],
                    DateTimeOffset.UtcNow));

                if (!healed && StallAction != StallAction.Report) escalate(stalled);
            }

            if (HeartbeatInterval is { } interval && ledger.HeartbeatDue(interval))
            {
                var heartbeat = ledger.Snapshot() with { PeakWorkerRssBytes = _sampler?.PeakBytes };
                Log?.Invoke(heartbeat.Describe());
                notify(observer => observer.Heartbeat(heartbeat));
            }

            if (ResourceSampleInterval is { } sampleInterval &&
                _sampler is { } sampler && sampler.SampleDue(sampleInterval))
            {
                sampler.SamplePeaks();
                sampler.BeginTargetPass();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private TimeSpan? stallThresholdFor(string uid)
    {
        if (StallThresholdFor is not null && _discoveredTests.TryGetValue(uid, out var test))
        {
            return StallThresholdFor(test);
        }

        return StallThreshold;
    }

    /// <summary>
    /// Act on a stall (issue #173): kill the worker and book the retry, or abort the run. Runs
    /// on the ticker's thread; everything it decides is written under <c>_recordGate</c> and
    /// consumed later on the run's own flow, when the killed worker's <c>Run</c> call returns.
    /// </summary>
    private void escalate(StalledTest stalled)
    {
        string? abort = null;
        StallKill? kill = null;

        lock (_recordGate)
        {
            // One abort is enough; later stalls in the same dying run change nothing.
            if (_stallAbort is not null) return;

            var pid = stalled.Worker.ProcessId;
            var where = $"lane {stalled.Worker.Lane}" + (pid is { } p ? $" (pid {p})" : "");

            if (StallAction == StallAction.AbortRun)
            {
                abort = $"{stalled.DisplayName} was in flight {(int)stalled.InFlight.TotalSeconds}s, past its " +
                        $"stall threshold, on {where}, and StallAction is AbortRun — stopping the run rather " +
                        "than producing misleading downstream failures";
            }
            else if (_stallKills.Count >= MaxStallKills)
            {
                abort = $"{stalled.DisplayName} stalled after {_stallKills.Count} stall kill(s) already this " +
                        "run — repeated stalls are the shape of dead infrastructure, so the run is aborted " +
                        "rather than killing one worker at a time through it";
            }
            else
            {
                _stallKillsOfTest.TryGetValue(stalled.Uid, out var perTest);
                _stallKillsOfTest[stalled.Uid] = perTest + 1;
                _pendingStallRetry[stalled.Uid] = stalled;

                kill = new StallKill(stalled.Uid, stalled.DisplayName, stalled.InFlight,
                    stalled.Worker.Purpose == WorkerPurpose.Lane ? stalled.Worker.Lane : null, pid);
                _stallKills.Add(kill);

                if (stalled.Worker.Purpose == WorkerPurpose.Lane) _stallKilledLanes.Add(stalled.Worker.Lane);
                else _aloneStallKilled = true;
            }

            if (abort is not null) _stallAbort = abort;
        }

        if (abort is not null)
        {
            Log?.Invoke($"ABORTING: {abort}");
            killLiveWorkers($"the run is aborting: {abort}");
            return;
        }

        Log?.Invoke($"KILLING the worker running {stalled.DisplayName} to clear the stall");
        notify(observer => observer.StallKilled(kill!));

        if (liveWorkerFor(stalled.Worker) is { } worker)
        {
            // Fire and forget: the kill's effect arrives as the worker's Run call returning
            // with a fault, on the run's own flow — the ticker must not block on it.
            _ = worker.Kill(
                    $"{stalled.DisplayName} stalled ({(int)stalled.InFlight.TotalSeconds}s in flight) " +
                    "and StallAction is KillAndRetry")
                .AsTask();
        }
        else
        {
            // The worker finished (or was replaced) between detection and now. The pending
            // books self-correct: a real verdict recorded for the test clears its entry.
            Log?.Invoke("the stalled worker was no longer live; nothing to kill");
        }
    }

    /// <summary>The live client for the worker a stall was detected in, when it still exists.</summary>
    private IWorkerClient? liveWorkerFor(WorkerLaunchContext worker)
    {
        if (worker.Purpose == WorkerPurpose.Lane)
        {
            lock (_gate) return worker.Lane < _lanes.Count ? _lanes[worker.Lane] : null;
        }

        return Volatile.Read(ref _aloneWorker);
    }

    private void killLiveWorkers(string reason)
    {
        List<IWorkerClient> live = [];
        lock (_gate)
        {
            foreach (var worker in _lanes)
            {
                if (worker is not null) live.Add(worker);
            }
        }

        if (Volatile.Read(ref _aloneWorker) is { } alone) live.Add(alone);

        foreach (var worker in live) _ = worker.Kill(reason).AsTask();
    }

    /// <summary>
    /// Whether the just-returned result came from a worker this run killed itself — over a stall
    /// or to heal — consumed exactly once, on the run's own flow, right before the result is
    /// recorded. A heal wins where both are booked: it is the broader response, and the stall's
    /// own retry is inside it.
    /// </summary>
    private InducedKill? consumeKill(int? lane)
    {
        lock (_recordGate)
        {
            if (lane is { } index)
            {
                var heal = _healKilledLanes.Remove(index);
                var stall = _stallKilledLanes.Remove(index);
                return heal ? InducedKill.Heal : stall ? InducedKill.Stall : null;
            }

            var aloneHeal = _aloneHealKilled;
            var aloneStall = _aloneStallKilled;
            _aloneHealKilled = false;
            _aloneStallKilled = false;
            return aloneHeal ? InducedKill.Heal : aloneStall ? InducedKill.Stall : null;
        }
    }

    /// <summary>
    /// The run degraded (bobcat#824). Always reported — logged, announced, collected. When
    /// <see cref="OnDegraded"/> is set, also acted on: every live worker is killed so nothing is
    /// mid-test while the service is recreated, and the heal is booked for the run's own flow
    /// (<see cref="healIfPending"/>). Returns true when the heal path owns the response, so a
    /// stall's escalation stands down.
    /// </summary>
    /// <remarks>
    /// Runs on whichever thread read the signal — a worker's I/O thread or the ticker — so, like
    /// <see cref="escalate"/>, it writes its books under <c>_recordGate</c> and does nothing that
    /// waits. A second signal while a heal is pending is swallowed: the tests finishing now ran
    /// against the degraded service, and the detector is suspended until the heal resumes it.
    /// </remarks>
    private bool degrade(RunDegradation degradation)
    {
        var heal = false;
        List<string> inFlight = [];

        lock (_recordGate)
        {
            if (OnDegraded is not null && (_pendingHeal is not null || _healing)) return true;

            _degradations.Add(degradation);

            if (OnDegraded is not null)
            {
                heal = true;
                _pendingHeal = degradation;
                _degradation?.Suspend();

                // The tests in flight right now are the ones the kill lands on; they are retried
                // alone once the track is healed. Everything else a dying lane never reached
                // resumes in its lane.
                if (_ledger is { } ledger)
                {
                    foreach (var test in ledger.Snapshot().InFlight)
                    {
                        _healInFlight.Add(test.Uid);
                        inFlight.Add(test.DisplayName);
                    }
                }

                lock (_gate)
                {
                    for (var index = 0; index < _lanes.Count; index++)
                    {
                        if (_lanes[index] is not null) _healKilledLanes.Add(index);
                    }
                }

                if (Volatile.Read(ref _aloneWorker) is not null) _aloneHealKilled = true;
            }
        }

        Log?.Invoke($"DEGRADED: {degradation.Reason}");
        notify(observer => observer.Degraded(degradation));

        if (!heal) return false;

        Log?.Invoke("PAUSING the run to heal: killing its worker(s)" +
                    (inFlight.Count > 0 ? $" — in flight: {string.Join(", ", inFlight)}" : ""));
        killLiveWorkers($"the run degraded and its track is being healed ({degradation.Reason})");
        return true;
    }

    /// <summary>
    /// Run the heal a <see cref="degrade"/> booked, on the run's own flow, with nothing in flight:
    /// every lane is torn down first (a worker that survived the kill still holds connections to
    /// the service about to be recreated), then <see cref="OnDegraded"/> is awaited. Returns the
    /// abort reason when the handler refused or threw; null when the run may resume.
    /// </summary>
    private async Task<string?> healIfPending(CancellationToken ct)
    {
        RunDegradation? degradation;
        lock (_recordGate)
        {
            degradation = _pendingHeal;
            _pendingHeal = null;
            if (degradation is null) return null;

            _healing = true;
            // Every result the kill produced has been recorded by the time a sync point is
            // reached, so a lane the kill never reached (its Run had already returned) must not
            // carry the mark into its next retry.
            _healKilledLanes.Clear();
            _aloneHealKilled = false;
        }

        try
        {
            await disposeLanes();

            Log?.Invoke($"HEALING: {degradation.Reason}");

            DegradationResponse response;
            try
            {
                response = await OnDegraded!(degradation, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // An abort rather than a throw, so everything learned so far survives — the
                // same manners as a failed recycle.
                var failed = $"Healing the run after it degraded failed: {e.Message} ({degradation.Reason})";
                Log?.Invoke($"ABORTING: {failed}");
                return failed;
            }

            if (response.AbortReason is { } refused)
            {
                Log?.Invoke($"ABORTING: {refused}");
                return refused;
            }

            var at = DateTimeOffset.UtcNow;
            lock (_recordGate)
            {
                foreach (var healed in response.Healed)
                {
                    _trackHeals.Add(new TrackHeal(healed.Track, healed.Number, degradation.Cause, degradation.Reason, degradation.Pace, at));
                }

                _healInFlight.Clear();
            }

            foreach (var healed in response.Healed)
            {
                Log?.Invoke($"HEALED track {healed.Track} (heal {healed.Number}); resuming on fresh workers");
            }

            if (response.Healed.Count == 0) Log?.Invoke("nothing was healed; resuming on fresh workers");

            return null;
        }
        finally
        {
            lock (_recordGate) _healing = false;
            _degradation?.Resume();
        }
    }

    /// <summary>
    /// Stamp the after-heal pace on every heal still waiting for one and announce them — through
    /// <see cref="ISupervisorObserver.TrackHealed"/>, which is where <c>track_healed</c> comes
    /// from. Deferred to this moment because the after pace is the evidence the heal worked, and
    /// an event without it would say only that something was restarted.
    /// </summary>
    private void announceHeals(Pace? after)
    {
        List<TrackHeal> announce = [];
        lock (_recordGate)
        {
            for (var i = 0; i < _trackHeals.Count; i++)
            {
                var heal = _trackHeals[i];
                if (_announcedHeals.Contains(heal)) continue;

                var stamped = heal with { PaceAfter = after };
                _trackHeals[i] = stamped;
                _announcedHeals.Add(stamped);
                announce.Add(stamped);
            }
        }

        foreach (var heal in announce)
        {
            Log?.Invoke($"track {heal.Track} after heal {heal.Number}: " +
                        (heal.PaceAfter is { } pace ? $"pace {pace}" : "no test with a known duration finished"));
            notify(observer => observer.TrackHealed(heal));
        }
    }

    /// <summary>
    /// The disposition for an outcome the supervisor manufactured by killing its worker to heal
    /// a degraded track (bobcat#824). Same rule as <see cref="stallDisposition"/>: the policy and
    /// the retry budget have no say, because the kill was the supervisor's own act and the
    /// service, not the test, was the problem.
    /// </summary>
    private Disposition healDisposition(WorkerOutcome outcome)
    {
        lock (_recordGate)
        {
            if (_healInFlight.Remove(outcome.Uid))
            {
                return Disposition.RetryInFreshProcess(
                    "was in flight when the run degraded and its worker was killed so the track could " +
                    "be healed — retried alone in a fresh process against the healed service (not " +
                    "charged to the retry budget)");
            }

            return Disposition.RetryInProcess(
                "its worker was killed to heal the degraded track before it ran; resuming in its lane " +
                "on a fresh worker (not charged to the retry budget)");
        }
    }

    /// <summary>
    /// The disposition for an outcome the supervisor manufactured by killing its worker. The
    /// policy and the retry budget have no say here — the failure is the supervisor's own act,
    /// a wedge is not a flake, and spending the operator's retry budget on it would conflate
    /// the two ledgers the issue says must stay apart.
    /// </summary>
    private Disposition stallDisposition(WorkerOutcome outcome)
    {
        lock (_recordGate)
        {
            if (_pendingStallRetry.Remove(outcome.Uid, out var stalled))
            {
                _stallKillsOfTest.TryGetValue(outcome.Uid, out var kills);

                return kills <= 1
                    ? Disposition.RetryInFreshProcess(
                        $"stalled: {(int)stalled.InFlight.TotalSeconds}s in flight, past its stall " +
                        "threshold — the supervisor killed its worker and is retrying it alone in a " +
                        "fresh process (StallAction.KillAndRetry; not charged to the retry budget)")
                    : Disposition.FailAndContinue(
                        $"stalled again on its own solo retry ({(int)stalled.InFlight.TotalSeconds}s in " +
                        "flight) — a deterministic hang or dead infrastructure, not retried again");
            }

            // A batch-mate that died alongside the stalled test. It was innocent, so it goes
            // back to its lane — the same slot, necessarily a fresh process — rather than being
            // reported indeterminate for the supervisor's own kill.
            return Disposition.RetryInProcess(
                "its worker was killed to clear a stalled batch-mate; resuming in its lane " +
                "(not charged to the retry budget)");
        }
    }

    /// <summary>
    /// Fans one callback out to every watcher. An observer that throws is logged and stepped
    /// over: a dashboard, a log sink or a metrics push must not be able to fail a test run.
    /// </summary>
    private void notify(Action<ISupervisorObserver> callback)
    {
        foreach (var observer in _watching)
        {
            try
            {
                callback(observer);
            }
            catch (Exception e)
            {
                Log?.Invoke($"a supervisor observer threw and was ignored: {e.Message}");
            }
        }
    }

    /// <summary>One finished test, fed to the degradation detector; fires the signal or the after pace.</summary>
    private void observeCompleted(string uid, string displayName, TimeSpan inFlight)
    {
        if (_degradation is not { } detector) return;

        var (degraded, after) = detector.Observe(uid, displayName, inFlight, DateTimeOffset.UtcNow);
        if (after is not null) announceHeals(after);
        if (degraded is not null) degrade(degraded);
    }

    /// <summary>Runs one lane's tests in that lane's own long-lived worker.</summary>
    private async Task<(int Index, WorkerRunResult Result, TimeSpan Elapsed)> runLane(
        int index, IReadOnlyList<string> uids, CancellationToken ct)
    {
        var worker = await laneWorker(index, ct);

        notify(observer => observer.LaneStarted(index, uids));

        WorkerRunResult result;
        var started = Stopwatch.GetTimestamp();
        TimeSpan elapsed;
        try
        {
            result = Order == RunOrder.Random
                ? await runPartitionsInOrder(worker, uids, ct)
                : await worker.Run(uids, ct);
        }
        finally
        {
            // Busy time, not lifetime: what the lanes ran side by side is what lane concurrency
            // is measured against (bobcat#664).
            elapsed = Stopwatch.GetElapsedTime(started);
            Interlocked.Add(ref _busyTicks, elapsed.Ticks);
        }

        notify(observer => observer.LaneFinished(index, result));

        return (index, result, elapsed);
    }

    /// <summary>
    /// A random order's lane (bobcat#578): one <c>testing/runTests</c> request per class partition,
    /// in the order the seed dealt them, into the lane's one long-lived worker.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One request holding every partition would leave the order inside it to the test framework —
    /// xUnit runs a filtered set in its own collection order — so a single-lane random run would
    /// shuffle nothing at all. The request is the only unit whose order the supervisor owns.
    /// </para>
    /// <para>
    /// A worker that dies (or is killed to clear a stall or heal a track) mid-lane ends the lane
    /// there: the partitions it never got to are completed as <see cref="WorkerTestState.Indeterminate"/>
    /// with the same fault, exactly as the tests of the one request a crash cut short already are
    /// (<see cref="MtpWorkerClient.Complete"/>), so the recording that follows reads a lane the same
    /// way whichever shape it ran in — a stall kill's innocent batch-mates included.
    /// </para>
    /// </remarks>
    private async Task<WorkerRunResult> runPartitionsInOrder(IWorkerClient worker, IReadOnlyList<string> uids, CancellationToken ct)
    {
        List<IReadOnlyList<string>> requests;
        lock (_gate)
        {
            requests = uids
                .GroupBy(uid => _partitionOfTest.TryGetValue(uid, out var key) ? key : uid, StringComparer.Ordinal)
                .OrderBy(g => _partitionRank.TryGetValue(g.Key, out var rank) ? rank : int.MaxValue)
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (IReadOnlyList<string>)g.ToList())
                .ToList();
        }

        if (requests.Count == 1) return await worker.Run(requests[0], ct);

        Log?.Invoke($"{requests.Count} class(es) in {uids.Count} test(s), one request each, in the seed's order: " +
                    string.Join(", ", requests.Select(r => _partitionOfTest.TryGetValue(r[0], out var key) ? key : r[0])));

        var outcomes = new List<WorkerOutcome>();
        for (var i = 0; i < requests.Count; i++)
        {
            var result = await worker.Run(requests[i], ct);
            outcomes.AddRange(result.Outcomes);

            if (!result.Crashed) continue;

            var unreached = requests.Skip(i + 1).SelectMany(r => r).ToList();
            outcomes.AddRange(MtpWorkerClient.Complete(unreached, [], result.Fault));
            return result with { Outcomes = outcomes };
        }

        return new WorkerRunResult(outcomes) { ProcessId = worker.ProcessId };
    }

    private IReadOnlyDictionary<int, TimeSpan> laneElapsed()
    {
        lock (_recordGate) return new Dictionary<int, TimeSpan>(_laneElapsed);
    }

    private async Task<IWorkerClient> laneWorker(int index, CancellationToken ct)
    {
        lock (_gate)
        {
            while (_lanes.Count <= index) _lanes.Add(null);
            if (_lanes[index] is { } existing) return existing;
        }

        // Launched outside the lock — starting a process is slow, and every lane launches its
        // own at the same moment. Only this lane's task reaches this line for this index, so
        // there is no race to lose.
        var worker = await launchWorker(new WorkerLaunchContext(index, WorkerPurpose.Lane), ct);

        lock (_gate) _lanes[index] = worker;
        return worker;
    }

    /// <summary>
    /// Drops a lane's worker after it died, so the next retry in that lane gets a live process
    /// instead of failing against a corpse.
    /// </summary>
    private void invalidateLane(int index, string fault)
    {
        Log?.Invoke($"worker for lane {index} died ({fault}); a replacement will be launched if needed");

        IWorkerClient? dead;
        lock (_gate)
        {
            dead = index < _lanes.Count ? _lanes[index] : null;
            if (index < _lanes.Count) _lanes[index] = null;
        }

        if (dead is not null) _ = dead.DisposeAsync().AsTask();
    }

    private async Task disposeLanes()
    {
        IWorkerClient?[] workers;
        lock (_gate)
        {
            workers = _lanes.ToArray();
            _lanes.Clear();
        }

        foreach (var worker in workers)
        {
            if (worker is not null) await worker.DisposeAsync();
        }
    }

    private async Task<IWorkerClient> launchWorker(WorkerLaunchContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref _workersLaunched);

        if (_monitorEnvironment is not null)
        {
            // Merged rather than replaced: the discovery worker also carries the manifest request,
            // and the monitor grouping must not wipe it out (or the other way round).
            var merged = new Dictionary<string, string>(_monitorEnvironment, StringComparer.Ordinal);
            if (context.Environment is not null)
            {
                foreach (var (name, value) in context.Environment) merged[name] = value;
            }

            context = context with { Environment = merged };
        }

        // Timed because it is the harness's own cost, and the harness is what decides how many
        // processes a run starts. Accumulated rather than measured as a span: lanes launch at the
        // same moment, so there is no single interval to measure.
        var started = Stopwatch.GetTimestamp();
        try
        {
            var worker = await _factory.Launch(context, ct);

            // Stamped after the launch because only the client knows its own pid (issue #146).
            // Every callback that carries this context — WorkerStarted and TestUpdated alike —
            // then names the process, so a consumer never has to guess which one to diagnose.
            if (worker.ProcessId is { } pid) context = context with { ProcessId = pid };
            var launch = context;

            // Discovery included: it never reports test progress, but it is still a process.
            notify(observer => observer.WorkerStarted(launch));

            // The live tap (issue #99): a running worker's per-test state changes reach the
            // observers as they happen, stamped with the launch they came from. Discovery is
            // left out — it enumerates, it does not run, and "discovered" is not progress.
            if (context.Purpose != WorkerPurpose.Discovery)
            {
                // Discovery workers are excluded from sampling too: they enumerate and die,
                // and their working set is not the story #149 is telling.
                _sampler?.Track(worker, launch);

                worker.OnTestUpdate(update =>
                {
                    // The in-flight table folds every update in before anyone is notified, so
                    // an observer reacting to an update always sees a ledger that includes it.
                    var inFlight = _ledger?.Apply(launch, update);

                    // Boundary samples: the attempt's start and verdict bracket its RSS delta.
                    _sampler?.Apply(worker, update);

                    notify(observer => observer.TestUpdated(launch, update));

                    // The degradation signal (bobcat#824) reads the finished test's time in
                    // flight on the supervisor's own clock — the one measurement every front-end
                    // supports, since TUnit erases durations on the wire — against its known
                    // duration. Indeterminate is absence of evidence and measures nothing.
                    if (inFlight is { } measured && update.State is { } state && state != WorkerTestState.Indeterminate)
                    {
                        observeCompleted(update.Uid, update.DisplayName, measured);
                    }
                });
            }

            return worker;
        }
        finally
        {
            Interlocked.Add(ref _launchTicks, Stopwatch.GetElapsedTime(started).Ticks);
        }
    }
}
