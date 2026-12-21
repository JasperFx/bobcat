namespace Bobcat.Supervisor;

/// <summary>How a worker reported one test.</summary>
public enum WorkerTestState
{
    Passed,
    Failed,
    Error,
    Skipped,
    Timeout,
    Cancelled,

    /// <summary>
    /// The supervisor asked for this test but never heard an answer — almost always because the
    /// worker died mid-run. Deliberately NOT "failed": the #43 spike found that how much
    /// completed work reaches the parent before a crash is not guaranteed, so treating silence
    /// as failure would invent results.
    /// </summary>
    Indeterminate
}

/// <summary>A test as the worker described it at discovery.</summary>
public sealed record WorkerTest(string Uid, string DisplayName)
{
    /// <summary>
    /// The class the test is declared on, namespace-qualified, when the worker said so — MTP's
    /// <c>location.type</c>. Null for a front-end that reports no location.
    /// </summary>
    /// <remarks>
    /// Carried so a declaration made in code can be joined to the uid the platform runs the test
    /// by (issue #469): a recovery hint declared on a class arrives from the worker's manifest
    /// naming the class, and on xUnit the uid is a hash that names nothing.
    /// </remarks>
    public string? TestClass { get; init; }

    /// <summary>The test's method name, when the worker said so — MTP's <c>location.method</c>.</summary>
    public string? TestMethod { get; init; }

    /// <summary>
    /// Framework metadata — xUnit <c>[Trait]</c>, tUnit <c>[Property]</c>, Bobcat tags. The #43
    /// spike established this is the only metadata channel that survives every front-end intact,
    /// so retry policy keys off these rather than exception types.
    /// </summary>
    public IReadOnlyDictionary<string, string> Traits { get; init; }
        = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One test's outcome from one attempt.</summary>
public sealed record WorkerOutcome(string Uid, string DisplayName, WorkerTestState State)
{
    /// <summary>See <see cref="WorkerTest.TestClass"/>.</summary>
    public string? TestClass { get; init; }

    /// <summary>See <see cref="WorkerTest.TestMethod"/>.</summary>
    public string? TestMethod { get; init; }

    public string? ErrorType { get; init; }
    public string? ErrorMessage { get; init; }
    public string? StackTrace { get; init; }
    public TimeSpan? Duration { get; init; }

    public IReadOnlyDictionary<string, string> Traits { get; init; }
        = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool Succeeded => State is WorkerTestState.Passed or WorkerTestState.Skipped;

    /// <summary>
    /// The display name of every result the worker reported under this one uid, in arrival
    /// order, when it reported results under more than one (bobcat#649). Null for an ordinary
    /// test.
    /// </summary>
    /// <remarks>
    /// The case is a theory whose data the framework cannot serialize (xUnit and a
    /// <c>DBNull.Value</c> row): discovery sees ONE test, and every row reports its verdict under
    /// that one uid. Keeping only the last verdict let an earlier row's failure vanish behind a
    /// later row's pass, so the results are folded worst-first instead
    /// (<see cref="MtpWorkerClient.FoldTerminal"/>) and the report names the collapse, because
    /// the fix belongs in the suite.
    /// </remarks>
    public IReadOnlyList<string>? CollapsedDisplayNames { get; init; }

    /// <summary>True when several rows reported under this uid — see <see cref="CollapsedDisplayNames"/>.</summary>
    public bool IsCollapsed => CollapsedDisplayNames is { Count: > 1 };

    /// <summary>
    /// True when the framework said an assertion disagreed rather than an exception escaping.
    /// Both xUnit and tUnit make this distinction natively; it is the primary classification
    /// signal available to a policy.
    /// </summary>
    public bool IsAssertionFailure => State == WorkerTestState.Failed;
}

/// <summary>
/// One live per-test state change from a worker mid-run — the tap on MTP's
/// <c>testing/testUpdates/tests</c> stream that <see cref="MtpWorkerClient"/> used to discard
/// (issue #99). A worker reports each test at least twice: in progress when it starts, then its
/// verdict. The terminal update is the same fact <see cref="WorkerRunResult.Outcomes"/> carries
/// at the end; the in-progress one is what only this stream has.
/// </summary>
public sealed record WorkerTestUpdate(string Uid, string DisplayName, string ExecutionState)
{
    /// <summary>True while the worker is running this test, before it has a verdict.</summary>
    public bool InProgress => ExecutionState == "in-progress";

    /// <summary>
    /// The verdict when this update is terminal; null while in progress (or for a state this
    /// supervisor does not classify, which <see cref="WorkerOutcome"/> would call indeterminate).
    /// </summary>
    public WorkerTestState? State { get; init; }

    /// <summary>Framework metadata on the node — same channel as <see cref="WorkerOutcome.Traits"/>.</summary>
    public IReadOnlyDictionary<string, string> Traits { get; init; }
        = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The exception type of a non-passing verdict, when the framework's message carries one
    /// (<see cref="WorkerOutcome.ErrorType"/>'s convention). Null while in progress, on a pass
    /// or a skip, and for a framework that erases it.
    /// </summary>
    public string? ErrorType { get; init; }

    /// <summary>
    /// Why the test did not pass (bobcat#825): the terminal node's own <c>error.message</c>, and
    /// the folded <see cref="WorkerOutcome.ErrorMessage"/> when the node carries none. Null while
    /// in progress and on a pass or a skip — a reason is only ever stamped on a verdict that
    /// needs one.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>The failure's stack trace, uncapped — the publisher bounds it before the wire.</summary>
    public string? StackTrace { get; init; }
}

/// <summary>The result of asking a worker to run a set of tests.</summary>
public sealed record WorkerRunResult(IReadOnlyList<WorkerOutcome> Outcomes)
{
    /// <summary>
    /// Set when the worker process died or the connection broke mid-run. Written to be read by
    /// a human at 2am: it names the exit code and the worker's last words, not just
    /// "the connection closed".
    /// </summary>
    public string? Fault { get; init; }

    /// <summary>The worker's exit code, when it had exited by the time we looked.</summary>
    public int? ExitCode { get; init; }

    /// <summary>The tail of the worker's standard error — where an unhandled exception lands.</summary>
    public string? StandardError { get; init; }

    /// <summary>
    /// The OS process id of the worker that produced this result, when the client drives one —
    /// see <see cref="IWorkerClient.ProcessId"/>. This is how a fault names the process that
    /// died (issue #146).
    /// </summary>
    public int? ProcessId { get; init; }

    public bool Crashed => Fault is not null;
}

/// <summary>
/// The supervisor's entire view of a worker. Every wire detail — JSON-RPC framing, MTP node
/// shapes, parameter names — lives behind this interface.
/// </summary>
/// <remarks>
/// The #43 spike's top-listed risk was that MTP's server mode is undocumented and has shifted
/// between versions. This seam is the mitigation: if the protocol moves, or we ever need the
/// native-protocol fallback, it is one implementation rather than a refactor.
/// </remarks>
public interface IWorkerClient : IAsyncDisposable
{
    /// <summary>Enumerate without executing.</summary>
    Task<IReadOnlyList<WorkerTest>> Discover(CancellationToken ct = default);

    /// <summary>
    /// Run the given tests, or everything when <paramref name="uids"/> is null.
    /// </summary>
    /// <remarks>
    /// Implementations MUST verify that a filtered request actually filtered. The spike found
    /// that MTP silently ignores an unrecognised subset parameter and runs the entire suite,
    /// which a parent cannot distinguish from a filter matching everything — and a retry that
    /// silently re-runs everything would launder unrelated failures into the attempt.
    /// </remarks>
    Task<WorkerRunResult> Run(IReadOnlyList<string>? uids = null, CancellationToken ct = default);

    /// <summary>
    /// The worker's OS process id, when the client drives a separate process. Null for an
    /// in-process client. This is the fact every external diagnosis of a misbehaving worker —
    /// a dump, a stack capture, an RSS sample — has to be pointed at; without it a consumer is
    /// left guessing, and the first guess observed in the wild latched onto a database
    /// container instead of the test host (issue #146).
    /// </summary>
    int? ProcessId => null;

    /// <summary>
    /// The worker's current resident set in bytes, when the client can measure one — null for
    /// an in-process client, or once the process is gone. Null means unmeasured, never zero:
    /// a report must be able to tell "no memory" from "nobody looked" (issue #149).
    /// </summary>
    long? SampleWorkingSet() => null;

    /// <summary>
    /// Subscribe to live per-test state changes while <see cref="Run"/> is in flight. Default is
    /// a no-op — a client that cannot observe its worker mid-run simply never calls back, and
    /// the supervisor learns the outcomes from <see cref="Run"/>'s result as before. Handlers
    /// may be invoked from the client's I/O thread and must not throw.
    /// </summary>
    void OnTestUpdate(Action<WorkerTestUpdate> handler)
    {
    }

    /// <summary>
    /// Forcibly kill the worker right now, because <paramref name="reason"/> — the stall
    /// escalation's verb (issue #173). Unlike <see cref="IAsyncDisposable.DisposeAsync"/> there
    /// is no polite exit request and no grace period: this is called for a worker presumed
    /// wedged, and asking a wedged process nicely is how a kill hangs. An in-flight
    /// <see cref="Run"/> is expected to complete afterwards with a
    /// <see cref="WorkerRunResult.Fault"/> and synthesized indeterminate outcomes, exactly as a
    /// crash would. The default falls back to disposal, which is the closest thing a client
    /// without a process has.
    /// </summary>
    ValueTask Kill(string reason) => DisposeAsync();
}

/// <summary>What the supervisor is about to launch a worker for.</summary>
public enum WorkerPurpose
{
    /// <summary>Enumerating tests without running them. Throwaway.</summary>
    Discovery,

    /// <summary>One lane of the parallel pool, running a share of the batched tests.</summary>
    Lane,

    /// <summary>A dedicated process running one test alone.</summary>
    Isolated,

    /// <summary>A dedicated process for a test whose resources were just recycled.</summary>
    Recycled
}

/// <summary>
/// Which worker is being launched, so a caller can shape its environment.
/// </summary>
/// <remarks>
/// <para>
/// This is the seam <c>CLAUDE.md</c> (now <c>docs/agents/resilience-and-supervisor.md</c>) deferred under the name <c>IWorkerLauncher</c>. The
/// requirement it was waiting for — pointing each parallel worker at its own database — turned
/// out to need a launch <em>context</em> rather than a launcher abstraction, so the parameter is
/// all that was added.
/// </para>
/// <para>
/// <see cref="Lane"/> is bounded by <c>MaxParallelWorkers</c> and is the slot number to key
/// per-worker resources off — a database name, a schema prefix, a port. Discovery, isolated and
/// recycled launches all report lane 0: they never run while the pool is running, so reusing the
/// first slot cannot collide, and it keeps the number of databases a suite needs equal to the
/// number of workers it asked for rather than the number of processes it happened to start.
/// </para>
/// </remarks>
public sealed record WorkerLaunchContext(int Lane, WorkerPurpose Purpose)
{
    public static readonly WorkerLaunchContext Discovery = new(0, WorkerPurpose.Discovery);

    /// <summary>
    /// The launched worker's OS process id, stamped by the supervisor once the factory has
    /// returned the client — null while the launch is being shaped, and afterwards when the
    /// client is in-process (issue #146). An observer correlates a lane to a pid through this,
    /// which is what lets external diagnostics target the right process instead of guessing.
    /// </summary>
    public int? ProcessId { get; init; }

    /// <summary>
    /// Run-scoped environment the supervisor wants every worker to inherit — today the
    /// monitor grouping pair (<c>BOBCAT_RUN_ID</c> + <c>BOBCAT_RUN_OWNER</c>). The lowest
    /// layer of the environment stack: a factory's shared environment and its per-worker
    /// <c>EnvironmentFor</c> both override it, so the supervisor proposes and the factory
    /// disposes.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }
}

/// <summary>
/// A live worker that is about to be forcibly killed (issue #147): the pid an external
/// diagnostic must target, which launch the worker was, and why it is being killed.
/// </summary>
/// <param name="Lane">The lane whose worker is being killed; null when the process ran alone.</param>
/// <param name="Purpose">
/// What the worker was launched for; null when it was launched directly rather than through a
/// supervisor's <see cref="WorkerLaunchContext"/>.
/// </param>
public sealed record WorkerKillContext(int? ProcessId, int? Lane, WorkerPurpose? Purpose, string Reason);

/// <summary>Creates worker processes. One call, one fresh process.</summary>
public interface IWorkerFactory
{
    /// <summary>A short name for the worker, used in reporting.</summary>
    string Description { get; }

    /// <summary>
    /// How this front-end's tests group into the partitions that must stay in one process, when
    /// <see cref="WorkPlan.ClassOf"/>'s reading of the display name is wrong for it. Null, the
    /// default, keeps <see cref="WorkPlan.ClassOf"/>; a supervisor's own
    /// <see cref="Supervisor.PartitionKey"/> wins over either (bobcat#982).
    /// </summary>
    Func<WorkerTest, string>? PartitionKey => null;

    Task<IWorkerClient> Launch(WorkerLaunchContext context, CancellationToken ct = default);
}
