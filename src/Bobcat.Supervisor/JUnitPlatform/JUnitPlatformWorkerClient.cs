using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bobcat.Supervisor;

/// <summary>
/// Drives one JUnit Platform worker JVM (<c>jvm/worker</c>) over its JSON-lines protocol on stdin and
/// stdout (bobcat#982). The second implementation of <see cref="IWorkerClient"/>, beside
/// <see cref="MtpWorkerClient"/>: the supervisor's lanes, retries, stalls, ledger and reports are the
/// same for a JVM suite as for a .NET one.
/// </summary>
/// <remarks>
/// <para>
/// <b>The protocol is Bobcat's own, versioned with this client</b> rather than an imitation of
/// Microsoft.Testing.Platform's server mode, which is undocumented and has moved between versions.
/// One request a line on stdin (<c>discover</c>, <c>run</c>, <c>exit</c>), one event a line on stdout,
/// each event line prefixed with <c>@@bobcat-junit </c>. The worker points <c>System.out</c> at stderr
/// before a test class loads, and the prefix is found anywhere in a line, so bytes a test writes to
/// file descriptor 1 directly are kept as diagnostics rather than breaking the stream.
/// </para>
/// <para>
/// <b>What a test is.</b> The worker reports a unit the supervisor can select by unique id: a test
/// method, or a parameterized, repeated or factory method whose invocations exist only once it runs.
/// Such a method is retried whole and its verdict is the worst of its invocations, named in the
/// message.
/// </para>
/// </remarks>
public sealed class JUnitPlatformWorkerClient : IWorkerClient
{
    /// <summary>The protocol version this client speaks; the worker announces its own in <c>ready</c>.</summary>
    public const int ProtocolVersion = 1;

    /// <summary>What every protocol line starts with.</summary>
    public const string Prefix = "@@bobcat-junit ";

    /// <summary>The worker's entry point.</summary>
    public const string MainClass = "bobcat.junit.WorkerMainKt";

    private const int standardErrorLinesKept = 20;

    /// <summary>How long a launched JVM has to load the launcher and say it is ready.</summary>
    public static TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(60);

    private readonly Process _process;
    private readonly Queue<string> _standardError;
    private readonly string _argumentFile;
    private readonly WorkerLaunchContext? _launch;
    private readonly Func<WorkerKillContext, Task>? _onBeforeKill;
    private readonly TimeSpan _beforeKillTimeout;

    private readonly object _lock = new();
    private readonly Dictionary<string, WorkerOutcome> _outcomes = new(StringComparer.Ordinal);
    private readonly List<Action<WorkerTestUpdate>> _testUpdateHandlers = [];
    private readonly TaskCompletionSource<JsonObject> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _nextRequest;
    private (int Id, string Event, TaskCompletionSource<JsonObject> Answer)? _pending;
    private string? _runError;

    private JUnitPlatformWorkerClient(
        Process process, Queue<string> standardError, string argumentFile,
        WorkerLaunchContext? launch, Func<WorkerKillContext, Task>? onBeforeKill, TimeSpan beforeKillTimeout)
    {
        _process = process;
        _standardError = standardError;
        _argumentFile = argumentFile;
        _launch = launch;
        _onBeforeKill = onBeforeKill;
        _beforeKillTimeout = beforeKillTimeout;
        ProcessId = process.Id;
    }

    /// <summary>The worker JVM's OS process id.</summary>
    public int? ProcessId { get; }

    /// <summary>What the worker said about itself when it started: its JUnit Platform, engines and JDK.</summary>
    public JsonObject? Ready { get; private set; }

    /// <summary>How long the JVM took from launch to <c>ready</c> — the price of a fresh process.</summary>
    public TimeSpan? StartupTime { get; private set; }

    /// <summary>The worker JVM's resident set; null once it is gone.</summary>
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
            return null;
        }
    }

    /// <summary>Launches a worker JVM on <paramref name="suite"/>'s classpath and waits for it to be ready.</summary>
    public static async Task<JUnitPlatformWorkerClient> Launch(
        JvmTestSuite suite,
        string workerJar,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken ct = default,
        WorkerLaunchContext? launch = null,
        Func<WorkerKillContext, Task>? onBeforeKill = null,
        TimeSpan? beforeKillTimeout = null)
    {
        var clock = Stopwatch.StartNew();
        var argumentFile = WriteArgumentFile(suite, workerJar);

        var info = new ProcessStartInfo(suite.JavaExecutable())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = suite.WorkingDirectory ?? Path.GetDirectoryName(suite.ClasspathFile)!
        };
        info.ArgumentList.Add("@" + argumentFile);

        if (environment is not null)
        {
            foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        }

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {info.FileName}.");
        }
        catch (Exception e) when (e is not InvalidOperationException)
        {
            tryDelete(argumentFile);
            throw new InvalidOperationException(
                $"Could not start the JVM for '{suite.Name}' with {info.FileName}: {e.Message}. Set JvmTestSuite.JavaHome or JAVA_HOME.", e);
        }

        var standardError = new Queue<string>();
        var client = new JUnitPlatformWorkerClient(
            process, standardError, argumentFile, launch, onBeforeKill, beforeKillTimeout ?? MtpWorkerClient.DefaultBeforeKillTimeout);

        process.OutputDataReceived += (_, e) => client.receive(e.Data);
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) client.keepStandardError(e.Data);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            using var start = CancellationTokenSource.CreateLinkedTokenSource(ct);
            start.CancelAfter(StartTimeout);

            var first = await Task.WhenAny(client._ready.Task, client._closed.Task).WaitAsync(start.Token);
            if (first != client._ready.Task)
            {
                var (fault, _, _) = await client.describeFault("the worker exited before it was ready");
                throw new InvalidOperationException($"The JUnit Platform worker for '{suite.Name}' did not start: {fault}");
            }

            var ready = await client._ready.Task;
            if (ready["protocol"]?.GetValue<int>() is not ProtocolVersion)
            {
                throw new WorkerProtocolException(
                    $"the JUnit Platform worker speaks protocol {ready["protocol"]}, this client {ProtocolVersion}; " +
                    "use the worker jar that ships with this Bobcat.Supervisor.");
            }

            client.Ready = ready;
            client.StartupTime = clock.Elapsed;
            return client;
        }
        catch
        {
            await invokeBeforeKillIfAlive(
                process, onBeforeKill, beforeKillTimeout ?? MtpWorkerClient.DefaultBeforeKillTimeout, launch,
                "the worker was launched but never became ready, and is being killed");
            tryKill(process);
            process.Dispose();
            tryDelete(argumentFile);
            throw;
        }
    }

    /// <summary>
    /// The <c>java @file</c> argument file: the classpath can be far longer than a command line
    /// allows. The suite's classpath comes first and the worker jar last, so a Kotlin suite's own
    /// standard library wins over the copy the worker carries.
    /// </summary>
    internal static string WriteArgumentFile(JvmTestSuite suite, string workerJar)
    {
        var classpath = suite.ReadClasspath().Append(workerJar);

        var lines = new List<string> { "-cp", string.Join(Path.PathSeparator, classpath) };
        lines.Add("-Dfile.encoding=UTF-8");
        lines.AddRange(suite.SystemProperties.Select(p => $"-D{p.Key}={p.Value}"));
        lines.AddRange(suite.JvmArguments);
        lines.Add(MainClass);
        if (suite.ScanRootsFile is { } roots && File.Exists(roots))
        {
            lines.Add("--scan-roots-file");
            lines.Add(roots);
        }

        var directory = Path.Combine(Path.GetTempPath(), "bobcat-jvm", "args");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{suite.Name}-{Guid.NewGuid():N}.args");
        File.WriteAllLines(path, lines.Select(QuoteArgument), new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// One argument-file line, quoted: the launcher reads a backslash inside quotes as an escape, so a
    /// Windows path must have every backslash doubled.
    /// </summary>
    internal static string QuoteArgument(string argument)
        => "\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public async Task<IReadOnlyList<WorkerTest>> Discover(CancellationToken ct = default)
    {
        var answer = await request("discover", new JsonObject(), "discovered", ct);
        if (answer["event"]?.GetValue<string>() == "error")
        {
            throw new WorkerProtocolException($"the JUnit Platform worker could not discover tests: {answer["message"]}");
        }

        return (answer["tests"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(test => new WorkerTest(text(test, "uid")!, text(test, "displayName") ?? text(test, "uid")!)
            {
                TestClass = text(test, "testClass"),
                TestMethod = text(test, "testMethod"),
                Traits = JUnitPlatformTags.TraitsFor(tags(test))
            })
            .ToList();
    }

    public async Task<WorkerRunResult> Run(IReadOnlyList<string>? uids = null, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _outcomes.Clear();
            _runError = null;
        }

        var arguments = new JsonObject();
        if (uids is not null) arguments["uids"] = new JsonArray(uids.Select(u => (JsonNode)JsonValue.Create(u)!).ToArray());

        JsonObject answer;
        try
        {
            answer = await request("run", arguments, "runFinished", ct);
        }
        catch (IOException e)
        {
            var (crash, exitCode, standardError) = await describeFault(e.Message);
            return new WorkerRunResult(MtpWorkerClient.Complete(uids, snapshot(), crash))
            {
                Fault = crash,
                ExitCode = exitCode,
                StandardError = standardError,
                ProcessId = ProcessId
            };
        }

        // A uid that resolved to nothing was renamed or removed since discovery. Said by name, so the
        // report explains the indeterminate instead of leaving a silence.
        foreach (var uid in (answer["unknown"] as JsonArray ?? []).Select(n => n?.GetValue<string>()).OfType<string>())
        {
            lock (_lock)
            {
                _outcomes.TryAdd(uid, new WorkerOutcome(uid, uid, WorkerTestState.Indeterminate)
                {
                    ErrorMessage = "the JUnit Platform worker could not find this test: its unique id resolved to " +
                                   "nothing on the suite's classpath (renamed or removed since discovery?)"
                });
            }
        }

        var outcomes = snapshot();
        if (uids is not null) MtpWorkerClient.GuardAgainstAnUnfilteredRun(uids, outcomes);

        string? runError;
        lock (_lock) runError = _runError;
        var fault = runError is null ? null : $"the JUnit Platform worker could not run the tests: {runError}";

        return new WorkerRunResult(MtpWorkerClient.Complete(uids, outcomes, fault))
        {
            Fault = fault,
            ProcessId = ProcessId
        };
    }

    public void OnTestUpdate(Action<WorkerTestUpdate> handler)
    {
        lock (_lock) _testUpdateHandlers.Add(handler);
    }

    // ------------------------------------------------------------------ the wire

    private async Task<JsonObject> request(string command, JsonObject arguments, string answeredBy, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (_lock)
        {
            if (_pending is not null) throw new InvalidOperationException("The JUnit Platform worker is already serving a request.");
            id = ++_nextRequest;
            _pending = (id, answeredBy, answer);
        }

        try
        {
            arguments["id"] = id;
            arguments["command"] = command;

            try
            {
                await _process.StandardInput.WriteLineAsync(arguments.ToJsonString().AsMemory(), ct);
                await _process.StandardInput.FlushAsync(ct);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                throw new IOException($"the worker's input is closed ({e.Message})", e);
            }

            var first = await Task.WhenAny(answer.Task, _closed.Task).WaitAsync(ct);
            if (first != answer.Task) throw new IOException("the worker's output closed before it answered");
            return await answer.Task;
        }
        finally
        {
            lock (_lock) _pending = null;
        }
    }

    private void receive(string? line)
    {
        if (line is null)
        {
            _closed.TrySetResult();
            return;
        }

        var at = line.IndexOf(Prefix, StringComparison.Ordinal);
        if (at < 0)
        {
            keepStandardError("stdout: " + line);
            return;
        }

        if (at > 0) keepStandardError("stdout: " + line[..at]);

        JsonObject? message;
        try
        {
            message = JsonNode.Parse(line[(at + Prefix.Length)..]) as JsonObject;
        }
        catch (JsonException)
        {
            message = null;
        }

        if (message is null)
        {
            keepStandardError("unreadable protocol line: " + line);
            return;
        }

        try
        {
            handle(message);
        }
        catch (Exception e)
        {
            keepStandardError($"could not handle {message.ToJsonString()}: {e.Message}");
        }
    }

    private void handle(JsonObject message)
    {
        switch (text(message, "event"))
        {
            case "ready":
                _ready.TrySetResult(message);
                break;

            case "started":
                started(message);
                break;

            case "finished":
                finished(message);
                break;

            case "error" when !_ready.Task.IsCompleted:
                // The worker could not even start (no JUnit launcher on the classpath): its own words
                // are the explanation, so they lead the fault.
                keepStandardError(text(message, "message") ?? "the worker reported an error");
                break;

            default:
                answer(message);
                break;
        }
    }

    private void answer(JsonObject message)
    {
        var @event = text(message, "event");
        var id = message["id"] is JsonValue value && value.TryGetValue<int>(out var n) ? n : (int?)null;

        TaskCompletionSource<JsonObject>? answer = null;
        lock (_lock)
        {
            if (_pending is not { } pending || (id is not null && id != pending.Id)) return;

            if (@event == pending.Event)
            {
                answer = pending.Answer;
            }
            else if (@event == "error")
            {
                // During a run the worker still finishes with runFinished; an error is kept to say
                // what went wrong. Anything else waiting on an answer gets the error as its answer.
                if (pending.Event == "runFinished") _runError = text(message, "message");
                else answer = pending.Answer;
            }
        }

        answer?.TrySetResult(message);
    }

    private void started(JsonObject message)
    {
        var uid = text(message, "uid")!;
        var outcome = new WorkerOutcome(uid, text(message, "displayName") ?? uid, WorkerTestState.Indeterminate)
        {
            TestClass = text(message, "testClass"),
            TestMethod = text(message, "testMethod"),
            Traits = JUnitPlatformTags.TraitsFor(tags(message))
        };

        lock (_lock)
        {
            if (_outcomes.TryGetValue(uid, out var existing) && existing.State != WorkerTestState.Indeterminate) return;
            _outcomes[uid] = outcome;
        }

        relay(new WorkerTestUpdate(uid, outcome.DisplayName, "in-progress") { Traits = outcome.Traits });
    }

    private void finished(JsonObject message)
    {
        var uid = text(message, "uid")!;
        var reported = new WorkerOutcome(uid, text(message, "displayName") ?? uid, stateFrom(text(message, "state")))
        {
            TestClass = text(message, "testClass"),
            TestMethod = text(message, "testMethod"),
            Traits = JUnitPlatformTags.TraitsFor(tags(message)),
            ErrorType = text(message, "errorType"),
            ErrorMessage = text(message, "message"),
            StackTrace = text(message, "stackTrace"),
            Duration = message["durationMs"] is JsonValue ms && ms.TryGetValue<double>(out var value)
                ? TimeSpan.FromMilliseconds(value)
                : null
        };

        var outcome = reported;
        lock (_lock)
        {
            if (_outcomes.TryGetValue(uid, out var existing) && existing.State != WorkerTestState.Indeterminate)
            {
                outcome = MtpWorkerClient.FoldTerminal(existing, reported);
            }

            if (outcome.Traits.Count == 0 && existing is not null) outcome = outcome with { Traits = existing.Traits };
            _outcomes[uid] = outcome;
        }

        var failed = outcome.State is not (WorkerTestState.Passed or WorkerTestState.Skipped or WorkerTestState.Indeterminate);
        relay(new WorkerTestUpdate(uid, outcome.DisplayName, text(message, "state") ?? "")
        {
            State = outcome.State,
            Traits = outcome.Traits,
            ErrorType = failed ? outcome.ErrorType : null,
            ErrorMessage = failed ? outcome.ErrorMessage : null,
            StackTrace = failed ? outcome.StackTrace : null
        });
    }

    private void relay(WorkerTestUpdate update)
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

    private static string? text(JsonObject node, string name)
        => node[name] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;

    private static IEnumerable<string> tags(JsonObject node)
        => (node["tags"] as JsonArray ?? []).Select(t => t?.GetValue<string>()).OfType<string>();

    private IReadOnlyList<WorkerOutcome> snapshot()
    {
        lock (_lock) return _outcomes.Values.ToList();
    }

    private void keepStandardError(string line)
    {
        lock (_standardError)
        {
            _standardError.Enqueue(line);
            while (_standardError.Count > standardErrorLinesKept) _standardError.Dequeue();
        }
    }

    private string? recentStandardError()
    {
        lock (_standardError)
        {
            return _standardError.Count == 0 ? null : string.Join(Environment.NewLine, _standardError);
        }
    }

    /// <summary>An account of a dead worker worth reading: its exit code and its last words.</summary>
    private async Task<(string Fault, int? ExitCode, string? StandardError)> describeFault(string cause)
    {
        try
        {
            await _process.WaitForExitAsync(new CancellationTokenSource(MtpWorkerClient.ExitCodeGracePeriod).Token);
        }
        catch (OperationCanceledException)
        {
            // Still running: the stream broke without the process dying. Also worth saying.
        }

        int? exitCode = null;
        try
        {
            if (_process.HasExited) exitCode = _process.ExitCode;
        }
        catch (InvalidOperationException)
        {
        }

        var standardError = recentStandardError();
        var description = exitCode is null
            ? $"the worker JVM stopped answering but is still running ({cause})"
            : $"the worker JVM exited with code {exitCode}";

        if (!string.IsNullOrWhiteSpace(standardError))
        {
            description += $". Last standard error:{Environment.NewLine}{standardError}";
        }

        return (description, exitCode, standardError);
    }

    // ------------------------------------------------------------------ ending it

    /// <summary>The stall escalation's kill: no polite exit, through the before-kill hook with the stall's reason.</summary>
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
                await _process.StandardInput.WriteLineAsync("{\"command\":\"exit\"}");
                await _process.StandardInput.FlushAsync();
                _process.StandardInput.Close();
                await Task.WhenAny(_process.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(5)));
            }
        }
        catch
        {
            // The worker may already be gone — a valid observation, not an error.
        }

        // A JVM still running here was asked to exit and did not: a shutdown hook that hangs, or a
        // non-daemon thread a test left behind. The one moment a consumer can capture it.
        await invokeBeforeKillIfAlive(
            _process, _onBeforeKill, _beforeKillTimeout, _launch,
            "the worker did not exit when asked, and is being killed");

        tryKill(_process);
        _process.Dispose();
        tryDelete(_argumentFile);
    }

    private static async Task invokeBeforeKillIfAlive(
        Process process, Func<WorkerKillContext, Task>? hook, TimeSpan timeout, WorkerLaunchContext? launch, string reason)
    {
        if (hook is null) return;

        int pid;
        try
        {
            if (process.HasExited) return;
            pid = process.Id;
        }
        catch
        {
            return;
        }

        var context = new WorkerKillContext(
            pid, launch?.Purpose == WorkerPurpose.Lane ? launch.Lane : null, launch?.Purpose, reason);
        await MtpWorkerClient.InvokeBounded(hook, context, timeout);
    }

    private static void tryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch { /* already gone */ }
    }

    private static void tryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch { /* a temp file left behind costs nothing */ }
    }
}
