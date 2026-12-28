using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Bobcat.Supervisor;

/// <summary>
/// Launches a Microsoft.Testing.Platform test host and drives it over server mode.
/// </summary>
/// <remarks>
/// Works against any MTP host — xUnit v3, TUnit, NUnit or MSTest — which is what makes the
/// supervisor a <c>dotnet test</c> alternative.
/// </remarks>
public sealed class MtpWorkerClient : IWorkerClient
{
    /// <summary>Stderr lines kept for diagnostics. Bounded — a chatty worker must not grow this forever.</summary>
    private const int standardErrorLinesKept = 20;

    /// <summary>How long a consumer's before-kill hook may run before the kill proceeds anyway.</summary>
    internal static readonly TimeSpan DefaultBeforeKillTimeout = TimeSpan.FromSeconds(30);

    private readonly Process _process;
    private readonly JsonRpcConnection _rpc;
    private readonly ServerModeListener _listener;
    private readonly Dictionary<string, WorkerOutcome> _outcomes = new();
    private readonly Queue<string> _standardError;
    private readonly object _lock = new();
    private readonly List<Action<WorkerTestUpdate>> _testUpdateHandlers = new();
    private readonly WorkerLaunchContext? _launch;
    private readonly Func<WorkerKillContext, Task>? _onBeforeKill;
    private readonly TimeSpan _beforeKillTimeout;

    private MtpWorkerClient(
        Process process, JsonRpcConnection rpc, ServerModeListener listener, Queue<string> standardError,
        WorkerLaunchContext? launch, Func<WorkerKillContext, Task>? onBeforeKill, TimeSpan beforeKillTimeout)
    {
        _process = process;
        _launch = launch;
        _onBeforeKill = onBeforeKill;
        _beforeKillTimeout = beforeKillTimeout;
        // Read once, up front: Process.Id throws after Dispose, and the pid is wanted precisely
        // when the process is in trouble.
        ProcessId = process.Id;
        _rpc = rpc;
        _listener = listener;
        _standardError = standardError;
        _rpc.OnNotification(handleNotification);
    }

    /// <summary>
    /// The worker's OS process id (issue #146) — the handle every external diagnostic of this
    /// process has to be pointed at.
    /// </summary>
    public int? ProcessId { get; }

    /// <summary>
    /// The worker's current resident set (issue #149). <c>Process.WorkingSet64</c> on the
    /// handle already held — every platform, no new dependency. Null once the process is gone:
    /// unmeasured is never reported as zero.
    /// </summary>
    public long? SampleWorkingSet()
    {
        try
        {
            if (_process.HasExited) return null;
            _process.Refresh();
            return _process.WorkingSet64;
        }
        catch
        {
            // Disposed or inaccessible — unmeasured.
            return null;
        }
    }

    /// <summary>How long to wait for a launched host to dial back.</summary>
    public static TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long to wait for a dying worker to actually exit before reporting its code. The
    /// socket usually closes a moment before the process does, so reading the exit code
    /// immediately would almost always miss it.
    /// </summary>
    public static TimeSpan ExitCodeGracePeriod { get; set; } = TimeSpan.FromSeconds(5);

    /// <param name="launch">
    /// What this worker is being launched for, when a supervisor is doing the launching — it
    /// rides onto <see cref="WorkerKillContext"/> so a before-kill hook knows which lane it is
    /// looking at.
    /// </param>
    /// <param name="onBeforeKill">
    /// Invoked with a live worker immediately before it is forcibly killed — see
    /// <see cref="MtpWorkerFactory.OnBeforeKill"/> for the contract (issue #147).
    /// </param>
    /// <param name="beforeKillTimeout">
    /// How long <paramref name="onBeforeKill"/> may run before the kill proceeds anyway.
    /// Defaults to 30 seconds.
    /// </param>
    public static async Task<MtpWorkerClient> Launch(
        string executable,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken ct = default,
        WorkerLaunchContext? launch = null,
        Func<WorkerKillContext, Task>? onBeforeKill = null,
        TimeSpan? beforeKillTimeout = null)
    {
        var listener = new ServerModeListener();

        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!
        };

        info.ArgumentList.Add("--server");
        info.ArgumentList.Add("jsonrpc");
        info.ArgumentList.Add("--client-port");
        info.ArgumentList.Add(listener.Port.ToString());

        // A worker must not outlive the supervisor that owns it.
        info.ArgumentList.Add("--exit-on-process-exit");
        info.ArgumentList.Add(Environment.ProcessId.ToString());

        info.Environment["TESTINGPLATFORM_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        if (environment is not null)
        {
            foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        }

        var process = Process.Start(info)
            ?? throw new InvalidOperationException($"Could not start the worker '{executable}'.");

        // Both pipes must be drained or a full buffer deadlocks the worker. Stderr is also kept:
        // it is where an unhandled exception lands, and it is the only explanation a crashed
        // worker ever gives us.
        var standardError = new Queue<string>();

        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (standardError)
            {
                standardError.Enqueue(e.Data);
                while (standardError.Count > standardErrorLinesKept) standardError.Dequeue();
            }
        };

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connect.CancelAfter(ConnectTimeout);

            var stream = await listener.Accept(connect.Token);
            var rpc = new JsonRpcConnection(stream);
            rpc.Start();

            var client = new MtpWorkerClient(
                process, rpc, listener, standardError,
                launch, onBeforeKill, beforeKillTimeout ?? DefaultBeforeKillTimeout);

            await rpc.Request("initialize", new
            {
                processId = Environment.ProcessId,
                clientInfo = new { name = "Bobcat.Supervisor", version = "1.0.0" },
                capabilities = new { testing = new { debuggerProvider = false } }
            }, ct);

            return client;
        }
        catch
        {
            listener.Dispose();

            // A process that started but never became usable — it did not dial back, or refused
            // to initialize — may well be alive, and about to be killed. That is a kill worth
            // capturing too: "the worker never connected" is a wedge with a different timestamp.
            await invokeBeforeKillIfAlive(
                process, onBeforeKill, beforeKillTimeout ?? DefaultBeforeKillTimeout, launch,
                "the worker was launched but never became usable, and is being killed");

            tryKill(process);
            process.Dispose();
            throw;
        }
    }

    public async Task<IReadOnlyList<WorkerTest>> Discover(CancellationToken ct = default)
    {
        reset();
        await _rpc.Request("testing/discoverTests", new { runId = Guid.NewGuid() }, ct);

        return snapshot()
            .Select(o => new WorkerTest(o.Uid, o.DisplayName)
            {
                Traits = o.Traits,
                TestClass = o.TestClass,
                TestMethod = o.TestMethod
            })
            .ToList();
    }

    public async Task<WorkerRunResult> Run(IReadOnlyList<string>? uids = null, CancellationToken ct = default)
    {
        reset();

        // The subset parameter is `tests`. Getting this name wrong is NOT an error — the platform
        // silently ignores an unknown property and runs the whole suite. Hence the guard below.
        object parameters = uids is null
            ? new { runId = Guid.NewGuid() }
            : new
            {
                runId = Guid.NewGuid(),
                tests = uids.Select(uid => new JsonObject
                {
                    ["uid"] = uid,
                    ["display-name"] = uid,
                    ["node-type"] = "action"
                }).ToArray()
            };

        try
        {
            await _rpc.Request("testing/runTests", parameters, ct);
        }
        catch (Exception e) when (e is IOException or WorkerProtocolException or ObjectDisposedException)
        {
            var (fault, exitCode, standardError) = await describeFault(e);
            return new WorkerRunResult(Complete(uids, snapshot(), fault))
            {
                Fault = fault,
                ExitCode = exitCode,
                StandardError = standardError,
                ProcessId = ProcessId
            };
        }

        var outcomes = snapshot();

        if (uids is not null) GuardAgainstAnUnfilteredRun(uids, outcomes);

        return new WorkerRunResult(Complete(uids, outcomes, fault: null)) { ProcessId = ProcessId };
    }

    /// <summary>
    /// Fails loudly if a filtered request came back with tests we did not ask for.
    /// </summary>
    /// <remarks>
    /// The #43 spike found MTP silently ignores an unrecognised subset parameter and runs
    /// everything, which is indistinguishable from a filter that matched everything. Left
    /// unchecked, a single-test retry could quietly re-run the whole suite and fold unrelated
    /// failures into the attempt — a correctness bug, not a performance one. Cheap to assert,
    /// so assert it every time.
    /// </remarks>
    internal static void GuardAgainstAnUnfilteredRun(IReadOnlyList<string> requested, IReadOnlyList<WorkerOutcome> outcomes)
    {
        var asked = requested.ToHashSet(StringComparer.Ordinal);
        var unexpected = outcomes.Where(o => !asked.Contains(o.Uid)).Select(o => o.Uid).Take(5).ToList();

        if (unexpected.Count == 0) return;

        throw new WorkerProtocolException(
            $"asked it to run {requested.Count} test(s) but it reported {outcomes.Count}, including " +
            $"[{string.Join(", ", unexpected)}]. The run was not filtered — treating this as a " +
            "protocol fault rather than trusting the results.");
    }

    /// <summary>
    /// Anything requested but unreported becomes <see cref="WorkerTestState.Indeterminate"/> —
    /// never "failed". A crashed worker loses results it had already produced, so silence is
    /// an absence of evidence, not evidence of failure.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The worker's fault is stamped onto each synthesized outcome, so a report can say *why*
    /// a specific test has no result. "Indeterminate" on its own tells a user nothing they can
    /// act on.
    /// </para>
    /// <para>
    /// <b>An outcome already in the table can need the same stamp.</b> Nodes arrive at least
    /// twice — in-progress, then final — and the in-progress update is recorded, so a test the
    /// worker was executing when it died HAS an entry: Indeterminate, with no
    /// <c>error.message</c> because an in-progress node carries none. The "missing" pass below
    /// skips it for having an entry, and it used to reach a report as an indeterminate with no
    /// explanation — the one test a reader most wants explained, since it is the one that was
    /// running when the process died. It is also where a caller dereferencing
    /// <c>ErrorMessage</c> met a null.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<WorkerOutcome> Complete(
        IReadOnlyList<string>? requested, IReadOnlyList<WorkerOutcome> outcomes, string? fault)
    {
        if (requested is null) return outcomes;

        var reported = outcomes.Select(o => o.Uid).ToHashSet(StringComparer.Ordinal);
        var explanation = fault ?? "the worker finished without reporting a result for this test";

        // Never overwrite something the worker did say — only fill a silence.
        var reconciled = outcomes.Select(outcome =>
            isTerminal(outcome.State) || !string.IsNullOrWhiteSpace(outcome.ErrorMessage)
                ? outcome
                : outcome with { ErrorMessage = explanation });

        var missing = requested
            .Where(uid => !reported.Contains(uid))
            .Select(uid => new WorkerOutcome(uid, uid, WorkerTestState.Indeterminate)
            {
                ErrorMessage = explanation
            });

        return reconciled.Concat(missing).ToList();
    }

    /// <summary>
    /// Builds an account of a dead worker worth reading: the exit code and its last words,
    /// rather than a bare "the connection closed".
    /// </summary>
    private async Task<(string Fault, int? ExitCode, string? StandardError)> describeFault(Exception cause)
    {
        // The socket usually closes just before the process does, so give it a moment — reading
        // the exit code immediately would nearly always miss it.
        try
        {
            await _process.WaitForExitAsync(new CancellationTokenSource(ExitCodeGracePeriod).Token);
        }
        catch (OperationCanceledException)
        {
            // Still running: the connection broke without the process dying. Also worth saying.
        }

        int? exitCode = null;
        try
        {
            if (_process.HasExited) exitCode = _process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            // Process was disposed underneath us; the exit code is simply unavailable.
        }

        var standardError = recentStandardError();

        var description = exitCode is null
            ? $"the worker stopped responding but is still running ({cause.Message})"
            : $"the worker exited with code {exitCode}";

        if (!string.IsNullOrWhiteSpace(standardError))
        {
            description += $". Last standard error:{Environment.NewLine}{standardError}";
        }

        return (description, exitCode, standardError);
    }

    private string? recentStandardError()
    {
        lock (_standardError)
        {
            return _standardError.Count == 0 ? null : string.Join(Environment.NewLine, _standardError);
        }
    }

    /// <summary>
    /// The live tap. Every node change the worker streams is relayed to the handlers as it
    /// arrives — in-progress updates included, which is the part the outcome table below
    /// deliberately ignores. Handlers run on the RPC reader thread, so one that throws is
    /// swallowed here rather than allowed to take the connection down with it.
    /// </summary>
    public void OnTestUpdate(Action<WorkerTestUpdate> handler)
    {
        lock (_lock) _testUpdateHandlers.Add(handler);
    }

    private void handleNotification(string method, JsonNode? parameters)
    {
        if (method != "testing/testUpdates/tests" || parameters?["changes"] is not JsonArray changes) return;

        foreach (var change in changes)
        {
            if (change?["node"] is not JsonObject node) continue;
            if (node["uid"]?.ToString() is not { } uid) continue;

            var reported = readNode(uid, node);
            var outcome = reported;
            var executionState = node["execution-state"]?.ToString() ?? "";

            lock (_lock)
            {
                // Nodes arrive at least twice — in-progress, then final. Never let a
                // non-terminal update overwrite a decided one.
                if (_outcomes.TryGetValue(uid, out var existing) && isTerminal(existing.State))
                {
                    if (!isTerminal(outcome.State)) continue;

                    // A second verdict under one uid: a collapsed theory (bobcat#649). Fold it
                    // rather than overwrite it, or a later row's pass hides an earlier failure.
                    outcome = FoldTerminal(existing, outcome);
                }

                _outcomes[uid] = outcome;
            }

            var state = executionState == "in-progress" ? (WorkerTestState?)null : outcome.State;

            // The reason rides the terminal update (bobcat#825), and only a verdict that needs one
            // gets it: the node's own error.message / error.stacktrace first, the folded outcome's
            // when this node carries none (a collapsed theory's later row, which folds worst-first).
            var failed = state is not (null or WorkerTestState.Passed or WorkerTestState.Skipped or WorkerTestState.Indeterminate);

            relayTestUpdate(new WorkerTestUpdate(uid, outcome.DisplayName, executionState)
            {
                State = state,
                Traits = outcome.Traits,
                ErrorType = failed ? reported.ErrorType ?? outcome.ErrorType : null,
                ErrorMessage = failed ? reported.ErrorMessage ?? outcome.ErrorMessage : null,
                StackTrace = failed ? reported.StackTrace ?? outcome.StackTrace : null
            });
        }
    }

    private void relayTestUpdate(WorkerTestUpdate update)
    {
        Action<WorkerTestUpdate>[] handlers;
        lock (_lock) handlers = _testUpdateHandlers.ToArray();

        foreach (var handler in handlers)
        {
            try
            {
                handler(update);
            }
            catch
            {
                // A watcher must never be able to break the wire it is watching.
            }
        }
    }

    /// <summary>
    /// A test node is a flat object of dotted keys — <c>execution-state</c>, <c>error.message</c>,
    /// <c>time.duration-ms</c>, <c>traits</c> — not the property bag the in-process model uses.
    /// </summary>
    private static WorkerOutcome readNode(string uid, JsonObject node)
    {
        var traits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (node["traits"] is JsonArray traitArray)
        {
            // Each entry is a single-key object: [{"Isolated":"true"},{"RecycleOnRetry":"rabbit"}]
            foreach (var entry in traitArray)
            {
                if (entry is not JsonObject pair) continue;
                foreach (var kvp in pair) traits[kvp.Key] = kvp.Value?.ToString() ?? "";
            }
        }

        var message = node["error.message"]?.ToString();

        return new WorkerOutcome(uid, node["display-name"]?.ToString() ?? uid, stateFrom(node["execution-state"]?.ToString()))
        {
            ErrorMessage = message,
            ErrorType = exceptionTypeFrom(message),
            StackTrace = node["error.stacktrace"]?.ToString(),
            Duration = node["time.duration-ms"] is { } ms && double.TryParse(ms.ToString(), out var value)
                ? TimeSpan.FromMilliseconds(value)
                : null,
            Traits = traits,
            TestClass = node["location.type"]?.ToString() is { Length: > 0 } type ? type : null,
            TestMethod = methodNameFrom(node["location.method"]?.ToString())
        };
    }

    /// <summary>
    /// <c>location.method</c> may carry the parameter list after the name; a declaration is
    /// joined on the name alone, so everything from the first parenthesis is dropped.
    /// </summary>
    private static string? methodNameFrom(string? method)
    {
        if (string.IsNullOrWhiteSpace(method)) return null;

        var openParen = method.IndexOf('(');
        var name = (openParen > 0 ? method[..openParen] : method).Trim();
        return name.Length > 0 ? name : null;
    }

    private static WorkerTestState stateFrom(string? state) => state switch
    {
        "passed" => WorkerTestState.Passed,
        "failed" => WorkerTestState.Failed,
        "error" => WorkerTestState.Error,
        "skipped" => WorkerTestState.Skipped,
        "timeout" => WorkerTestState.Timeout,
        "cancelled" => WorkerTestState.Cancelled,
        _ => WorkerTestState.Indeterminate
    };

    /// <summary>
    /// There is no <c>error.type</c> on the wire. xUnit formats the message as
    /// "Namespace.ExceptionType : message" so the type is recoverable by convention; tUnit drops
    /// it entirely. Best-effort only — this is exactly why policy keys off traits instead.
    /// </summary>
    private static string? exceptionTypeFrom(string? message)
    {
        if (message is null) return null;

        var separator = message.IndexOf(" : ", StringComparison.Ordinal);
        if (separator <= 0) return null;

        var candidate = message[..separator].Trim();
        return candidate.Contains('.') && !candidate.Contains(' ') ? candidate : null;
    }

    /// <summary>
    /// Folds a second verdict reported under one uid into the first (bobcat#649) — worst wins,
    /// so several results under one id can never collapse to a pass.
    /// </summary>
    /// <remarks>
    /// A failure outranks a pass, and a pass a skip; between two of the same rank the first is
    /// kept, so the failure reported is the first row that failed, message and all. Durations
    /// add up, because every row ran. Each distinct display name is remembered, and two or more
    /// is what marks the outcome <see cref="WorkerOutcome.IsCollapsed"/> — a repeated final
    /// update for the same row folds without claiming a collapse that did not happen.
    /// </remarks>
    internal static WorkerOutcome FoldTerminal(WorkerOutcome existing, WorkerOutcome incoming)
    {
        var names = (existing.CollapsedDisplayNames ?? [existing.DisplayName]).ToList();
        if (!names.Contains(incoming.DisplayName, StringComparer.Ordinal)) names.Add(incoming.DisplayName);

        var worst = severity(incoming.State) > severity(existing.State) ? incoming : existing;

        return worst with
        {
            Duration = existing.Duration is null && incoming.Duration is null
                ? null
                : (existing.Duration ?? TimeSpan.Zero) + (incoming.Duration ?? TimeSpan.Zero),
            CollapsedDisplayNames = names
        };
    }

    private static int severity(WorkerTestState state) => state switch
    {
        WorkerTestState.Skipped => 0,
        WorkerTestState.Passed => 1,
        _ => 2
    };

    private static bool isTerminal(WorkerTestState state)
        => state is not (WorkerTestState.Indeterminate);

    private void reset()
    {
        lock (_lock) _outcomes.Clear();
    }

    private IReadOnlyList<WorkerOutcome> snapshot()
    {
        lock (_lock) return _outcomes.Values.ToList();
    }

    private static void tryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch { /* already gone */ }
    }

    /// <summary>
    /// The stall escalation's kill (issue #173): straight to the process-tree kill, through the
    /// #147 diagnostics hook with the stall's own reason — this is exactly the moment a
    /// consumer's <c>dotnet-dump collect</c> wants, and the reason tells it why. No polite exit
    /// and no grace period on purpose: the worker is presumed wedged, and DisposeAsync's ask-
    /// then-wait is how a kill would hang behind the very hang it exists to clear. Connection
    /// teardown is left to the later DisposeAsync, which tolerates an already-dead process;
    /// the in-flight Run completes with a fault and synthesized indeterminate outcomes, the
    /// same way a crash does.
    /// </summary>
    public async ValueTask Kill(string reason)
    {
        await invokeBeforeKillIfAlive(_process, _onBeforeKill, _beforeKillTimeout, _launch, reason);
        tryKill(_process);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                await _rpc.Notify("exit");
                await Task.WhenAny(_process.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(5)));
            }
        }
        catch { /* the worker may already be gone — a valid observation, not an error */ }

        // A process still running here was asked to exit and did not — the wedged worker issue
        // #147 exists for. Everything inside it is about to stop existing, so this is the one
        // moment a consumer can point dotnet-dump (or anything else) at it. A healthy worker
        // exits within the grace period above and never reaches the hook.
        await invokeBeforeKillIfAlive(
            _process, _onBeforeKill, _beforeKillTimeout, _launch,
            "the worker did not exit when asked, and is being killed");

        await _rpc.DisposeAsync();
        _listener.Dispose();
        tryKill(_process);
        _process.Dispose();
    }

    /// <summary>
    /// Offers a live process to the consumer's diagnostic hook before it is killed. Never
    /// invoked for a process that already exited — a dead worker has an exit code and stderr,
    /// which <see cref="WorkerRunResult"/> already reports; this exists for the wedged one.
    /// </summary>
    private static async Task invokeBeforeKillIfAlive(
        Process process,
        Func<WorkerKillContext, Task>? hook,
        TimeSpan timeout,
        WorkerLaunchContext? launch,
        string reason)
    {
        if (hook is null || !isAlive(process)) return;

        var context = new WorkerKillContext(
            process.Id,
            launch?.Purpose == WorkerPurpose.Lane ? launch.Lane : null,
            launch?.Purpose,
            reason);

        await InvokeBounded(hook, context, timeout);
    }

    /// <summary>
    /// Runs the hook, bounded. The kill proceeds whatever happens in here: an exception, an
    /// overrun, even a hook that blocks synchronously — this is the one callback the run
    /// genuinely waits on, which is exactly why the wait has a hard ceiling.
    /// </summary>
    internal static async Task InvokeBounded(
        Func<WorkerKillContext, Task> hook, WorkerKillContext context, TimeSpan timeout)
    {
        try
        {
            // Task.Run so a hook that blocks before returning its task still cannot hold the
            // kill past the deadline.
            var capture = Task.Run(() => hook(context));
            await Task.WhenAny(capture, Task.Delay(timeout));

            // Observe a completed hook's exception rather than leaving it unobserved; an
            // abandoned overrun stays abandoned.
            if (capture.IsCompleted) await capture;
        }
        catch
        {
            // The hook is diagnostics; the kill is correctness. Diagnostics never win.
        }
    }

    private static bool isAlive(Process process)
    {
        try
        {
            return !process.HasExited;
        }
        catch
        {
            // Disposed or inaccessible — nothing left to capture.
            return false;
        }
    }
}

/// <summary>Launches <see cref="MtpWorkerClient"/>s against one test host executable.</summary>
public sealed class MtpWorkerFactory : IWorkerFactory
{
    private readonly string _executable;
    private readonly IReadOnlyDictionary<string, string>? _environment;

    public MtpWorkerFactory(string executable, IReadOnlyDictionary<string, string>? environment = null)
    {
        _executable = executable;
        _environment = environment;
    }

    /// <summary>
    /// Environment for one specific worker, layered over the constructor's shared environment.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is what makes parallelism safe for a suite whose classes share a database. Class-level
    /// partitioning keeps a class in one process, but it cannot stop two <em>different</em> classes
    /// that use the same schema landing in different workers — so the isolation has to be the
    /// database, and the only way to say which database is per-process environment.
    /// </para>
    /// <example>
    /// <code>
    /// new MtpWorkerFactory(path)
    /// {
    ///     EnvironmentFor = worker => new Dictionary&lt;string, string&gt;
    ///     {
    ///         ["POLECAT_TESTING_DATABASE"] = $"...;Initial Catalog=polecat_w{worker.Lane}"
    ///     }
    /// }
    /// </code>
    /// </example>
    /// </remarks>
    public Func<WorkerLaunchContext, IReadOnlyDictionary<string, string>>? EnvironmentFor { get; init; }

    /// <summary>
    /// The infrastructure each worker connects to, as <c>ConnectionStrings__{name}</c> (issue #414):
    /// the Aspire convention, so a suite reads it through <c>IConfiguration.GetConnectionString</c>
    /// whether the supervisor, an Aspire AppHost or a person launched it. Layered over the shared
    /// environment, and under <see cref="EnvironmentFor"/>.
    /// </summary>
    public WorkerConnectionStrings? ConnectionStrings { get; init; }

    /// <summary>
    /// Invoked with a live worker immediately before it is forcibly killed (issue #147). A
    /// seam, not a feature: Bobcat ships no dump logic and takes no dotnet-dump dependency —
    /// the consumer knows what to capture and how long it can afford, the supervisor only
    /// offers the moment, the pid, and a deadline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Fires only for a process that is still alive when the kill is imminent: a worker that
    /// was asked to exit and did not (disposal of a wedged process), or one that launched but
    /// never became usable. A worker that crashed already has an exit code and a stderr tail,
    /// which <see cref="WorkerFault"/> reports — this hook exists for the wedged one, which has
    /// neither, and whose state stops existing the moment the kill lands. A healthy worker
    /// exits when asked and never reaches the hook.
    /// </para>
    /// <para>
    /// Bounded by <see cref="BeforeKillTimeout"/>: an exception, an overrun, or even a hook
    /// that blocks synchronously never changes what the run does. This is the one callback the
    /// run genuinely waits on — the reason the deadline is explicit, and should stay small.
    /// </para>
    /// </remarks>
    public Func<WorkerKillContext, Task>? OnBeforeKill { get; init; }

    /// <summary>How long <see cref="OnBeforeKill"/> may run before the kill proceeds anyway.</summary>
    public TimeSpan BeforeKillTimeout { get; init; } = MtpWorkerClient.DefaultBeforeKillTimeout;

    public string Description => Path.GetFileName(_executable);

    public async Task<IWorkerClient> Launch(WorkerLaunchContext context, CancellationToken ct = default)
        => await MtpWorkerClient.Launch(
            _executable, environmentFor(context), ct, context, OnBeforeKill, BeforeKillTimeout);

    // Internal for the layering test — four layers, most specific wins: the context's run-scoped
    // baseline, the factory's shared environment, the worker's connection strings, then the lane's.
    internal IReadOnlyDictionary<string, string>? environmentFor(WorkerLaunchContext context)
        => WorkerEnvironment.Layer(context, _environment, ConnectionStrings, EnvironmentFor);
}

/// <summary>
/// The environment a worker is launched with, whatever the front-end: one rule for the MTP and the
/// JUnit Platform factories, so a lane's database reaches a JVM worker exactly as it reaches a .NET one.
/// </summary>
internal static class WorkerEnvironment
{
    /// <summary>
    /// Five layers, most specific wins: the lane number (<see cref="Bobcat.Runtime.WorkerLane.Variable"/>,
    /// bobcat#984), the context's run-scoped baseline, the factory's shared environment, the worker's
    /// connection strings, then the lane's own.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Layer(
        WorkerLaunchContext context,
        IReadOnlyDictionary<string, string>? shared,
        WorkerConnectionStrings? connectionStrings,
        Func<WorkerLaunchContext, IReadOnlyDictionary<string, string>>? environmentFor)
    {
        var strings = connectionStrings?.EnvironmentFor(context);
        var perWorker = environmentFor?.Invoke(context);

        // Lowest, so a host that already names its lanes some other way keeps its own value
        var lane = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Bobcat.Runtime.WorkerLane.Variable] = context.Lane.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var layer in new[] { lane, context.Environment, shared, strings, perWorker })
        {
            if (layer is null) continue;
            foreach (var pair in layer) merged[pair.Key] = pair.Value;
        }

        return merged;
    }
}
