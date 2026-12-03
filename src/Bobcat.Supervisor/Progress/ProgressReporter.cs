using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Bobcat.Monitoring;

namespace Bobcat.Supervisor.Progress;

/// <summary>
/// Reports a build script's whole procedure to critterstack's progress routes (bobcat#905,
/// critterstack#51, contract version 1): its steps declared up front, each marked running, done,
/// failed or skipped as it goes, with a count inside a step, an exit code or a note. "PushGate 6/19 ·
/// EventStoreExplorerTests 37/120", not only a card per suite.
/// </summary>
/// <remarks>
/// <para>
/// <b>Any script, not one build tool.</b> A Nuke target, a console app, a test fixture: create one
/// with <see cref="Start"/>, report, and dispose it (or <see cref="Finish"/>). A step whose
/// <see cref="ProgressStep.RunTag"/> is a Bobcat run's tag needs no reporting at all: the console follows
/// the run. A <see cref="GateDeclaration.Progress"/> reports its units that way.
/// </para>
/// <para>
/// <b>It never fails a build.</b> No method throws, and none waits on the network except
/// <see cref="Finish"/> and <see cref="FlushAsync"/>, each under a ceiling. Calls are queued in order
/// and sent one at a time per console, as the contract applies them in arrival order. A console that
/// does not answer the start, answers it 404 (a plain <c>bobcat ui</c>, which has no progress routes)
/// or 409, or stops answering, is dropped for the rest of the progress, and the reporter says so once
/// through <see cref="ProgressOptions.Log"/>.
/// </para>
/// <para>
/// <b>Bobcat depends on no critterstack package</b>: this speaks the documented HTTP wire only, the way
/// a run is published to whatever console answers.
/// </para>
/// </remarks>
public sealed class ProgressReporter : IAsyncDisposable
{
    /// <summary>The contract version this client speaks.</summary>
    public const int ContractVersion = 1;

    private static readonly TimeSpan defaultDrain = TimeSpan.FromSeconds(5);

    private readonly List<Target> _targets;
    private readonly object _gate = new();
    private bool _finished;

    private ProgressReporter(string name, string id, IReadOnlyList<Target> targets)
    {
        Name = name;
        Id = id;
        _targets = targets.ToList();
    }

    /// <summary>The progress id, the client's own unless one was given.</summary>
    public string Id { get; }

    /// <summary>What a person reads.</summary>
    public string Name { get; }

    /// <summary>Whether any console is still taking reports. False with none configured, or once every one refused.</summary>
    public bool IsReporting => _targets.Any(t => !t.Dead);

    /// <summary>
    /// Start a progress named <paramref name="name"/>, with the steps in <paramref name="options"/>.
    /// Returns at once: the start is queued, and so is every report after it.
    /// </summary>
    public static ProgressReporter Start(string name, ProgressOptions? options = null)
    {
        options ??= new ProgressOptions();
        if (string.IsNullOrWhiteSpace(name)) name = "progress";

        var id = options.Id is { Length: > 0 } given ? ProgressIdFor(given) : MintId(name);

        var urls = options.Urls ?? (MonitorPublisher.Disabled ? [] : MonitorPublisher.ResolveUrls());
        var targets = urls
            .Select(url => Target.TryCreate(url, options))
            .OfType<Target>()
            .ToList();

        var reporter = new ProgressReporter(name, id, targets);

        var start = new JsonObject
        {
            ["v"] = ContractVersion,
            ["name"] = name,
            ["id"] = id
        };
        setIf(start, "session", options.Session);
        if (options is { Plan.Length: > 0, Node.Length: > 0 })
        {
            start["plan"] = options.Plan;
            start["node"] = options.Node;
        }

        setIf(start, "repository", options.Repository ?? repositoryHere());
        setIf(start, "by", options.By);
        if (options.Steps.Count > 0) start["steps"] = stepsJson(options.Steps);

        reporter.send("/api/progress", start, isStart: true);
        return reporter;
    }

    /// <summary>Add steps after the existing ones, under <paramref name="parent"/> or at the top level.</summary>
    public void AddSteps(string? parent, params ProgressStep[] steps)
    {
        if (steps.Length == 0) return;

        var body = new JsonObject { ["v"] = ContractVersion, ["steps"] = stepsJson(steps) };
        if (parent is { Length: > 0 }) body["parent"] = StepIdFor(parent);
        send($"/api/progress/{Id}/steps", body);
    }

    /// <summary>The step is under way.</summary>
    public void Running(string step, string? note = null) => Report(step, ProgressStepState.Running, note: note);

    /// <summary>The step finished well.</summary>
    public void Done(string step, int? exitCode = null, string? note = null)
        => Report(step, ProgressStepState.Done, exitCode: exitCode, note: note);

    /// <summary>The step finished badly.</summary>
    public void Failed(string step, int? exitCode = null, string? note = null)
        => Report(step, ProgressStepState.Failed, exitCode: exitCode, note: note);

    /// <summary>The step will not run. Counts as finished.</summary>
    public void Skipped(string step, string? note = null) => Report(step, ProgressStepState.Skipped, note: note);

    /// <summary>Progress inside a step: "37 of 120 tests". A null <paramref name="total"/> is unknown.</summary>
    public void Count(string step, int done, int? total, string? unit = null)
    {
        var body = new JsonObject
        {
            ["v"] = ContractVersion,
            ["step"] = StepIdFor(step),
            ["done"] = Math.Max(0, done),
            // Sent even when null: on this wire a null total means "unknown", where a missing one keeps the last.
            ["total"] = total is { } t ? Math.Max(Math.Max(0, done), t) : null
        };
        setIf(body, "unit", unit);
        send($"/api/progress/{Id}/report", body);
    }

    /// <summary>A line for the whole progress, kept as its latest message; <paramref name="speak"/> asks a page to read it aloud.</summary>
    public void Message(string message, bool speak = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var body = new JsonObject { ["v"] = ContractVersion, ["message"] = message };
        if (speak) body["speak"] = true;
        send($"/api/progress/{Id}/report", body);
    }

    /// <summary>
    /// One report about one step, in full. A step the progress does not have is added under
    /// <paramref name="parent"/>, titled <paramref name="title"/>.
    /// </summary>
    public void Report(
        string step,
        ProgressStepState? state = null,
        int? exitCode = null,
        string? note = null,
        string? message = null,
        string? title = null,
        string? parent = null,
        string? runTag = null)
    {
        var body = new JsonObject { ["v"] = ContractVersion, ["step"] = StepIdFor(step) };
        if (state is { } s) body["state"] = wireOf(s);
        if (exitCode is { } code) body["exitCode"] = code;
        setIf(body, "note", note);
        setIf(body, "message", message);
        setIf(body, "title", title);
        if (parent is { Length: > 0 }) body["parent"] = StepIdFor(parent);
        setIf(body, "runTag", runTag);
        send($"/api/progress/{Id}/report", body);
    }

    /// <summary>
    /// Run one of the script's own steps: running, then done, or failed with the exception's message
    /// (which is rethrown — the script's failure is its own; only the reporting is tolerant).
    /// </summary>
    public async Task Step(string step, Func<Task> body)
    {
        Running(step);
        try
        {
            await body();
        }
        catch (Exception e)
        {
            Failed(step, note: $"{e.GetType().Name}: {e.Message}");
            throw;
        }

        Done(step);
    }

    /// <summary>
    /// Run a step that ends in an exit code: done on 0, failed with the code otherwise. Returns the code.
    /// </summary>
    public async Task<int> Step(string step, Func<Task<int>> command)
    {
        Running(step);
        int exitCode;
        try
        {
            exitCode = await command();
        }
        catch (Exception e)
        {
            Failed(step, note: $"{e.GetType().Name}: {e.Message}");
            throw;
        }

        if (exitCode == 0) Done(step, exitCode);
        else Failed(step, exitCode);
        return exitCode;
    }

    /// <summary>
    /// Finish the progress and wait, at most <paramref name="drain"/> (five seconds by default), for
    /// what is queued to be sent. Left out, the state is the console's to derive: failed when any
    /// step failed, else done. A second call does nothing.
    /// </summary>
    public async Task Finish(ProgressFinish? state = null, string? message = null, int? exitCode = null, TimeSpan? drain = null)
    {
        lock (_gate)
        {
            if (_finished) return;

            var body = new JsonObject { ["v"] = ContractVersion };
            if (state is { } s) body["state"] = s.ToString().ToLowerInvariant();
            setIf(body, "message", message);
            if (exitCode is { } code) body["exitCode"] = code;
            sendLocked($"/api/progress/{Id}/finish", body, isStart: false);

            _finished = true;
            foreach (var target in _targets) target.Complete();
        }

        await drainAll(drain ?? defaultDrain);
    }

    /// <summary>Wait, at most <paramref name="timeout"/>, until everything queued so far has been sent or dropped.</summary>
    public async Task FlushAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? defaultDrain);
        while (_targets.Any(t => t.Pending > 0) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
    }

    /// <summary>Finish (the console derives the state) unless already finished, then let go of the connections.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Finish();
        }
        catch
        {
            // Never: disposal is how a build ends, and reporting must not change how it ends.
        }

        foreach (var target in _targets) target.Dispose();
    }

    private async Task drainAll(TimeSpan drain)
    {
        var all = Task.WhenAll(_targets.Select(t => t.Pump));
        await Task.WhenAny(all, Task.Delay(drain));
    }

    private void send(string path, JsonObject body, bool isStart = false)
    {
        lock (_gate)
        {
            // A finished progress takes no more reports (the console would answer 409).
            if (_finished) return;
            sendLocked(path, body, isStart);
        }
    }

    private void sendLocked(string path, JsonObject body, bool isStart)
    {
        var json = body.ToJsonString();
        foreach (var target in _targets) target.Enqueue(new Request(path, json, isStart));
    }

    // ------------------------------------------------------------------ ids and json

    /// <summary>
    /// A step id the contract accepts: letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, at most 100.
    /// Anything else becomes <c>-</c>, so a unit named <c>Bank.Tests.net10.0</c> is its own id.
    /// </summary>
    public static string StepIdFor(string text)
    {
        var id = new string((text ?? "").Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-').ToArray());
        if (id.Length == 0) id = "step";
        return id.Length > 100 ? id[..100] : id;
    }

    /// <summary>A progress id the contract accepts: a step id, lower-case.</summary>
    public static string ProgressIdFor(string text) => StepIdFor(text).ToLowerInvariant();

    /// <summary>The name, made an id, and eight random hex characters: unique per start, readable in a URL.</summary>
    public static string MintId(string name)
    {
        var stem = ProgressIdFor(name).Trim('-', '.', '_');
        if (stem.Length == 0) stem = "progress";
        if (stem.Length > 90) stem = stem[..90];
        return $"{stem}-{Guid.NewGuid():N}"[..(stem.Length + 9)];
    }

    private static JsonArray stepsJson(IEnumerable<ProgressStep> steps)
    {
        var array = new JsonArray();
        foreach (var step in steps)
        {
            var node = new JsonObject { ["id"] = StepIdFor(step.Id) };
            setIf(node, "title", step.Title);
            setIf(node, "runTag", step.RunTag);
            if (step.Steps is { Count: > 0 } children) node["steps"] = stepsJson(children);
            array.Add(node);
        }

        return array;
    }

    private static string wireOf(ProgressStepState state) => state.ToString().ToLowerInvariant();

    private static void setIf(JsonObject body, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) body[name] = value;
    }

    private static string? repositoryHere()
    {
        try
        {
            return CheckoutProvenance.Discover(Directory.GetCurrentDirectory())?.Repository;
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ one console

    private sealed record Request(string Path, string Json, bool IsStart);

    /// <summary>One console: its own client, its own queue, sent in order, dropped for good on a refusal.</summary>
    private sealed class Target : IDisposable
    {
        private const int consecutiveFailuresBeforeGivingUp = 3;

        private readonly HttpClient _client;
        private readonly Channel<Request> _queue = Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });
        private readonly Action<string>? _log;
        private readonly string _url;
        private int _failures;
        private int _pending;
        private volatile bool _dead;

        private Target(string url, ProgressOptions options)
        {
            _url = url.TrimEnd('/');
            _log = options.Log;
            _client = options.Handler is { } handler ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
            _client.BaseAddress = new Uri(_url + "/");
            _client.Timeout = options.RequestTimeout;
            Pump = Task.Run(pump);
        }

        public static Target? TryCreate(string url, ProgressOptions options)
            => Uri.TryCreate(url?.Trim(), UriKind.Absolute, out _) ? new Target(url!.Trim(), options) : null;

        public Task Pump { get; }
        public bool Dead => _dead;
        public int Pending => Volatile.Read(ref _pending);

        public void Enqueue(Request request)
        {
            if (_dead) return;
            Interlocked.Increment(ref _pending);
            if (!_queue.Writer.TryWrite(request)) Interlocked.Decrement(ref _pending);
        }

        public void Complete() => _queue.Writer.TryComplete();

        private async Task pump()
        {
            await foreach (var request in _queue.Reader.ReadAllAsync())
            {
                try
                {
                    if (!_dead) await sendOne(request);
                }
                catch
                {
                    // sendOne already classifies every failure; nothing may escape the pump.
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }
            }
        }

        private async Task sendOne(Request request)
        {
            HttpResponseMessage response;
            try
            {
                using var content = new StringContent(request.Json, Encoding.UTF8, "application/json");
                response = await _client.PostAsync(request.Path.TrimStart('/'), content);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                // Nothing answered the start: no console here, the ordinary case on a CI box.
                if (request.IsStart || ++_failures >= consecutiveFailuresBeforeGivingUp)
                {
                    giveUp($"nothing answered at {_url} ({e.GetType().Name})");
                }

                return;
            }

            using (response)
            {
                var status = response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    _failures = 0;
                    return;
                }

                switch (status)
                {
                    case HttpStatusCode.NotFound:
                        // On the start, a console without the progress routes (a plain bobcat ui). Later,
                        // the progress is gone from the console (a restart); either way, nobody to tell.
                        giveUp(request.IsStart
                            ? $"{_url} has no progress routes (404)"
                            : $"{_url} no longer knows this progress (404)");
                        return;

                    case HttpStatusCode.Conflict:
                        giveUp($"{_url} refused the progress (409): {await errorOf(response)}");
                        return;

                    case HttpStatusCode.BadRequest:
                        // One malformed report is that report's problem; the rest may be fine. A refused
                        // start means nothing after it can land.
                        if (request.IsStart) giveUp($"{_url} refused the start (400): {await errorOf(response)}");
                        else _log?.Invoke($"Progress: {_url} refused a report (400): {await errorOf(response)}");
                        return;

                    default:
                        if (++_failures >= consecutiveFailuresBeforeGivingUp) giveUp($"{_url} answered {(int)status} {consecutiveFailuresBeforeGivingUp} times");
                        return;
                }
            }
        }

        private static async Task<string> errorOf(HttpResponseMessage response)
        {
            try
            {
                var body = await response.Content.ReadAsStringAsync();
                return JsonNode.Parse(body)?["error"]?.GetValue<string>() ?? body;
            }
            catch
            {
                return "(no reason given)";
            }
        }

        private void giveUp(string why)
        {
            if (_dead) return;
            _dead = true;
            _log?.Invoke($"Progress: not reporting to {_url} — {why}");
        }

        public void Dispose()
        {
            _queue.Writer.TryComplete();
            _client.Dispose();
        }
    }
}
