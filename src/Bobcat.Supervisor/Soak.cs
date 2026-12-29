using System.Collections.Concurrent;
using Bobcat.Runtime;

namespace Bobcat.Supervisor;

/// <summary>
/// Runs selected tests many times with retries off, to measure how often each one fails and how
/// (bobcat#984) — the evidence for or against a <c>Retry</c> trait.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately not a mode of <see cref="Supervisor"/>, for <see cref="IsolationSweep"/>'s reason: a
/// supervised run asks "did this suite pass", spends a retry budget to answer and keeps a test class
/// in one process. A soak asks "how often does this test fail", so a retry would destroy the
/// evidence, and several copies of a test at once is the instrument rather than an accident.
/// </para>
/// <para>
/// One <b>repetition</b> is one request running every selected test once. <see cref="Times"/>
/// repetitions are shared between <see cref="MaxParallelWorkers"/> workers, so each test runs
/// <see cref="Times"/> times however many workers there are. Parallel workers run a test against
/// copies of itself, so a test whose copies share a database can fail from that alone: give each
/// lane its own (<see cref="LaneDatabases"/>, <see cref="MtpWorkerFactory.ConnectionStrings"/>, or the
/// suite's own from <see cref="WorkerLane.Current"/>) before reading anything into a failure only a
/// parallel soak finds.
/// </para>
/// <para>
/// A test marked <c>Isolated</c> does not tolerate company, so it is soaked after the others, by
/// itself, serially and in a fresh process each time.
/// </para>
/// <para>
/// <see cref="Neighbours"/> turns on interleaved mode: every repetition also runs a sample of the suite's
/// other tests in the same process, drawn from <see cref="Seed"/>, so a test that fails only after another
/// one ran can be caught. Only the selected tests' verdicts count. A failure that a neighbour's failure
/// came just before names that neighbour.
/// </para>
/// </remarks>
public sealed class Soak
{
    private readonly IWorkerFactory _factory;
    private readonly object _gate = new();
    private Dictionary<string, Tally> _tallies = new(StringComparer.Ordinal);
    private Dictionary<string, string> _identityByUid = new(StringComparer.Ordinal);
    private IReadOnlyList<WorkerTest> _pool = [];
    private int _seed;
    private string? _abort;
    private bool _outOfTime;
    private long _started;

    public Soak(IWorkerFactory factory) => _factory = factory;

    /// <summary>How many times to run each test.</summary>
    public int Times { get; set; } = 100;

    /// <summary>One, the default, is a serial soak.</summary>
    public int MaxParallelWorkers { get; set; } = 1;

    /// <summary>
    /// A new process for every repetition. Off by default: one process running a test over and over
    /// is quicker, and is what finds a test that its own leftovers break.
    /// </summary>
    public bool FreshProcesses { get; set; }

    /// <summary>
    /// Start no further repetition after this long. Whatever is running finishes, and every test
    /// gets one repetition however short the budget. Null, the default, is no limit.
    /// </summary>
    public TimeSpan? TimeBudget { get; set; }

    /// <summary>
    /// Stop repeating a test that has failed this often. Null, the default, runs them all. Stopping
    /// on a failure makes the measured rate read a little high.
    /// </summary>
    public int? StopAfterFailures { get; set; }

    /// <summary>
    /// How long a test may be in flight before its worker is killed and the repetition counted as a
    /// failure, so that one hang cannot hold a soak forever. Zero never kills.
    /// </summary>
    public TimeSpan StallThreshold { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The specifications to soak, by identity. Everything the worker has by default.</summary>
    public SpecSelection Specifications { get; set; } = SpecSelection.Everything;

    /// <summary>Narrows further by the discovered test, for a suite with no specification identities.</summary>
    public Func<WorkerTest, bool>? Filter { get; set; }

    /// <summary>The commit the tests were built from, carried onto the results.</summary>
    public string? Commit { get; set; }

    /// <summary>
    /// Interleaved mode (bobcat#984): how many of the suite's other tests to run beside the selected ones in
    /// every repetition, a shuffled sample drawn afresh each time. Their verdicts are not counted. Null, the
    /// default, runs the selected tests alone. A test marked <c>Isolated</c> never gets neighbours.
    /// </summary>
    public int? Neighbours { get; set; }

    /// <summary>
    /// The seed the neighbours are drawn from. Null picks one; <see cref="SoakResults.Seed"/> reports it, so
    /// the same seed, suite and selection draw the same neighbours for every repetition again.
    /// </summary>
    public int? Seed { get; set; }

    /// <summary>
    /// Captures evidence after a soaked test's attempt failed and before its next one (bobcat#1029), from this
    /// process: what it writes goes under <see cref="CaptureDirectory"/> and is linked from the test's
    /// <see cref="SoakTest.Captures"/>. Null, the default, captures nothing here. A spec suite registers its own
    /// with <see cref="SoakCaptures.Register(ISoakCapture)"/>, and those run in the worker.
    /// </summary>
    public ISoakCapture? Capture { get; set; }

    /// <summary>
    /// Where captures are written: <see cref="Capture"/>'s, and the suite's own, which run only when this is set.
    /// Each capture gets a directory of its own, <c>{test}/{repetition}-{host|suite}</c>, made only when
    /// something is written. Null, the default, runs no suite capture and refuses a <see cref="Capture"/>.
    /// </summary>
    public string? CaptureDirectory { get; set; }

    /// <summary>How long <see cref="Capture"/> may run before it is abandoned and the attempt says so. 30 seconds.</summary>
    public TimeSpan CaptureTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The caps on what <see cref="Capture"/> writes.</summary>
    public SoakCaptureLimits CaptureLimits { get; set; } = SoakCaptureLimits.Default;

    /// <summary>
    /// How many failed attempts of one test are captured, from each source; later ones are counted in
    /// <see cref="SoakTest.CapturesSkipped"/>. 10 by default, so a test failing every time does not fill a disk.
    /// </summary>
    public int MaxCapturesPerTest { get; set; } = 10;

    /// <summary>Called after each repetition with how many have finished and how many were asked for.</summary>
    public Action<int, int>? Progress { get; set; }

    public Action<string>? Log { get; set; }

    /// <summary>The clock behind <see cref="TimeBudget"/> and <see cref="StallThreshold"/>.</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>
    /// Soak. A cancelled soak returns what it had learned (<see cref="SoakResults.Interrupted"/>)
    /// rather than throwing it away.
    /// </summary>
    public async Task<SoakResults> Run(CancellationToken ct = default)
    {
        if (Times < 1) throw new InvalidOperationException("A soak needs to run each test at least once.");
        if (Capture is not null && string.IsNullOrWhiteSpace(CaptureDirectory))
        {
            throw new InvalidOperationException("A soak with a Capture needs a CaptureDirectory to write it to.");
        }

        var startedAt = Time.GetUtcNow();
        _started = Time.GetTimestamp();
        _tallies = new Dictionary<string, Tally>(StringComparer.Ordinal);
        _identityByUid = new Dictionary<string, string>(StringComparer.Ordinal);
        _abort = null;
        _outOfTime = false;
        _pool = [];
        _seed = Seed ?? Random.Shared.Next();

        var interrupted = false;
        try
        {
            var (tests, all) = await discover(ct);
            foreach (var test in tests) _tallies[test.Uid] = new Tally(test);

            if (Neighbours is not null)
            {
                // Sorted, so a seed draws the same neighbours on any machine that discovers the same tests
                _pool =
                [
                    .. all.Where(t => !_tallies.ContainsKey(t.Uid) && !Supervisor.IsIsolated(t.Traits))
                        .OrderBy(t => t.DisplayName, StringComparer.Ordinal).ThenBy(t => t.Uid, StringComparer.Ordinal)
                ];
                Log?.Invoke($"Interleaving with {Math.Min(Neighbours.Value, _pool.Count)} of {_pool.Count} other test(s), seed {_seed}");
            }

            Log?.Invoke($"Soaking {tests.Count} test(s), {Times} time(s) each");

            var together = tests.Where(t => !Supervisor.IsIsolated(t.Traits)).Select(t => t.Uid).ToList();
            if (together.Count > 0) await repeat(together, Math.Max(1, MaxParallelWorkers), FreshProcesses, WorkerPurpose.Lane, ct);

            foreach (var alone in tests.Where(t => Supervisor.IsIsolated(t.Traits)))
            {
                await repeat([alone.Uid], 1, fresh: true, WorkerPurpose.Isolated, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            interrupted = true;
        }

        removeIncoming();

        return new SoakResults
        {
            Tests = [.. _tallies.Values.Select(t => t.ToTest(StopAfterFailures, _identityByUid.GetValueOrDefault(t.Test.Uid)))],
            Times = Times,
            Workers = Math.Max(1, MaxParallelWorkers),
            FreshProcesses = FreshProcesses,
            StartedAt = startedAt,
            Elapsed = Time.GetElapsedTime(_started),
            Commit = Commit,
            OutOfTime = _outOfTime,
            Interrupted = interrupted,
            AbortReason = _abort,
            Neighbours = Neighbours,
            NeighbourPool = Neighbours is null ? 0 : _pool.Count,
            Seed = Neighbours is null ? null : _seed
        };
    }

    /// <summary>The selected tests, and everything the worker has, which is where neighbours come from.</summary>
    private async Task<(IReadOnlyList<WorkerTest> Selected, IReadOnlyList<WorkerTest> All)> discover(CancellationToken ct)
    {
        // The same listing the supervisor asks its discovery worker for: a suite writes its manifest
        // as its assembly loads, and that is what joins an identity to the uids that run it.
        var path = Path.Combine(Path.GetTempPath(), $"bobcat-soak-{Guid.NewGuid():N}.specs.json");
        var context = WorkerLaunchContext.Discovery with
        {
            Environment = new Dictionary<string, string> { [SpecManifest.PathVariable] = path }
        };

        try
        {
            IReadOnlyList<WorkerTest> tests;
            await using (var worker = await _factory.Launch(context, ct)) tests = await worker.Discover(ct);
            var all = tests;

            // Joins a suite's capture, which knows its specification by identity, to the test that failed
            if (File.Exists(path)) _identityByUid = SpecUidJoin.IdentityByUid(SpecManifest.Read(path), tests);

            if (Specifications.NarrowsAnything)
            {
                if (!File.Exists(path))
                {
                    _abort = "Specifications were selected by identity, but the worker wrote no spec manifest to join "
                             + "them to its tests (is it a Bobcat spec suite?)";
                    return ([], all);
                }

                var (selected, missing) = SpecUidJoin.Select(SpecManifest.Read(path), tests, Specifications);
                if (missing is not null) _abort = missing;
                tests = selected;
            }

            return (Filter is null ? tests : [.. tests.Where(Filter)], all);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _abort = $"The worker's tests could not be listed: {e.Message}";
            return ([], []);
        }
        finally
        {
            try { File.Delete(path); }
            catch { /* a leftover listing in a temp directory is not worth a failure */ }
        }
    }

    /// <summary>Share <see cref="Times"/> repetitions of <paramref name="uids"/> between the lanes.</summary>
    private Task repeat(IReadOnlyList<string> uids, int lanes, bool fresh, WorkerPurpose purpose, CancellationToken ct)
    {
        var claimed = 0;
        var finished = 0;

        return Task.WhenAll(Enumerable.Range(0, Math.Min(lanes, Times)).Select(async lane =>
        {
            LiveWorker? worker = null;
            try
            {
                while (claim() is { } next)
                {
                    try
                    {
                        worker ??= new LiveWorker(await _factory.Launch(launchContext(lane, purpose), ct), Time);
                        var uids = purpose == WorkerPurpose.Lane ? interleave(next.Repetition, next.Uids) : next.Uids;
                        var (result, stalled) = await run(worker, uids, ct);

                        // A worker that took the same Ctrl+C as this process did not crash.
                        ct.ThrowIfCancellationRequested();
                        var failed = record(next.Repetition, result, stalled, worker.FinishedInOrder());

                        // Before this lane claims another repetition, so before the failed test's next attempt
                        await capture(next.Repetition, lane, purpose, failed);

                        if (fresh || result.Crashed || stalled.Count > 0)
                        {
                            var done = worker;
                            worker = null;
                            await done.DisposeAsync();
                        }
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        lock (_gate) _abort ??= $"Repetition {next.Repetition} could not be run: {e.Message}";
                        return;
                    }

                    Progress?.Invoke(Interlocked.Increment(ref finished), Times);
                }
            }
            finally
            {
                if (worker is not null) await worker.DisposeAsync();
            }
        }));

        (int Repetition, IReadOnlyList<string> Uids)? claim()
        {
            ct.ThrowIfCancellationRequested();

            lock (_gate)
            {
                if (_abort is not null || claimed >= Times) return null;

                var remaining = uids
                    .Where(uid => StopAfterFailures is not { } limit || _tallies[uid].Failed < limit).ToList();
                if (remaining.Count == 0) return null;

                if (claimed > 0 && TimeBudget is { } budget && Time.GetElapsedTime(_started) >= budget)
                {
                    _outOfTime = true;
                    return null;
                }

                return (++claimed, remaining);
            }
        }
    }

    /// <summary>
    /// The repetition's request in interleaved mode: the selected tests and a sample of the pool, shuffled
    /// together. Drawn from the seed and the repetition number alone, so a replay draws the same whichever lane
    /// claims the repetition.
    /// </summary>
    private IReadOnlyList<string> interleave(int repetition, IReadOnlyList<string> selected)
    {
        if (Neighbours is not { } wanted || _pool.Count == 0) return selected;

        var random = new Random(unchecked(_seed * 7919 + repetition));
        var pool = _pool.Select(t => t.Uid).ToArray();
        var count = Math.Min(wanted, pool.Length);

        // A partial Fisher-Yates: the first `count` of the pool, drawn without repeats
        for (var i = 0; i < count; i++)
        {
            var j = random.Next(i, pool.Length);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        var request = selected.Concat(pool.Take(count)).ToArray();
        random.Shuffle(request);
        return request;
    }

    /// <summary>One repetition, killing the worker when a test has been in flight too long.</summary>
    private async Task<(WorkerRunResult Result, IReadOnlyDictionary<string, TimeSpan> Stalled)> run(
        LiveWorker worker, IReadOnlyList<string> uids, CancellationToken ct)
    {
        worker.InFlight.Clear();
        worker.ClearFinished();
        var running = worker.Client.Run(uids, ct);
        IReadOnlyDictionary<string, TimeSpan> stalled = new Dictionary<string, TimeSpan>();

        if (StallThreshold > TimeSpan.Zero)
        {
            var period = TimeSpan.FromMilliseconds(Math.Clamp(StallThreshold.TotalMilliseconds / 4, 10, 1000));
            using var finished = new CancellationTokenSource();

            while (!running.IsCompleted && stalled.Count == 0)
            {
                await Task.WhenAny(running, Task.Delay(period, Time, finished.Token));
                if (running.IsCompleted) break;

                stalled = worker.InFlight
                    .Select(x => (x.Key, Elapsed: Time.GetElapsedTime(x.Value)))
                    .Where(x => x.Elapsed >= StallThreshold)
                    .ToDictionary(x => x.Key, x => x.Elapsed, StringComparer.Ordinal);
            }

            await finished.CancelAsync();
        }

        if (stalled.Count > 0)
        {
            Log?.Invoke($"Killing a worker: {stalled.Count} test(s) in flight for more than {StallThreshold}");
            await worker.Client.Kill($"a soaked test was in flight for more than {StallThreshold}");
        }

        return (await running, stalled);
    }

    /// <returns>The selected tests that failed in this repetition, with what they failed of.</returns>
    private List<(string Uid, string? Message)> record(int repetition, WorkerRunResult result,
        IReadOnlyDictionary<string, TimeSpan> stalled, IReadOnlyList<string> finished)
    {
        var failed = new List<(string Uid, string? Message)>();
        lock (_gate)
        {
            // The order verdicts arrived in, so a failure can name the neighbour that failed just before it.
            // Anything the update stream missed goes at the end, in the order the result lists it.
            var outcomes = new Dictionary<string, WorkerOutcome>(StringComparer.Ordinal);
            foreach (var outcome in result.Outcomes) outcomes[outcome.Uid] = outcome;
            var order = finished.Where(outcomes.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
            order.AddRange(result.Outcomes.Select(o => o.Uid).Where(uid => !order.Contains(uid, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal));

            string? failedNeighbourBefore(string uid)
            {
                if (Neighbours is null) return null;

                for (var i = order.IndexOf(uid) - 1; i >= 0; i--)
                {
                    if (_tallies.ContainsKey(order[i])) continue;
                    if (outcomes[order[i]].State is WorkerTestState.Failed or WorkerTestState.Error or WorkerTestState.Timeout)
                    {
                        return outcomes[order[i]].DisplayName;
                    }
                }

                return null;
            }

            foreach (var outcome in result.Outcomes)
            {
                if (!_tallies.TryGetValue(outcome.Uid, out var tally)) continue;

                switch (outcome.State)
                {
                    case WorkerTestState.Passed:
                        tally.Passed++;
                        tally.Time(repetition, outcome.Duration);
                        break;

                    case WorkerTestState.Skipped:
                        tally.Skipped++;
                        break;

                    case WorkerTestState.Failed or WorkerTestState.Error or WorkerTestState.Timeout:
                        // Every later run in a process whose environment is gone fails too. Counting
                        // those would report a dead broker as a test that fails 90% of the time.
                        if (Supervisor.IsCatastrophic(outcome.ErrorType))
                        {
                            _abort ??= $"The environment was lost in repetition {repetition}, in {tally.Test.DisplayName}: {outcome.ErrorMessage}";
                            break;
                        }

                        tally.Fail(repetition, outcome.ErrorType, outcome.ErrorMessage, outcome.StackTrace,
                            failedNeighbourBefore(outcome.Uid));
                        tally.Time(repetition, outcome.Duration);
                        failed.Add((outcome.Uid, outcome.ErrorMessage));
                        break;

                    default:
                        if (stalled.TryGetValue(outcome.Uid, out var elapsed))
                        {
                            var message = FormattableString.Invariant($"Stalled: no verdict after {elapsed.TotalSeconds:0.#}s, so its worker was killed");
                            tally.Fail(repetition, null, message, null, failedNeighbourBefore(outcome.Uid));
                            failed.Add((outcome.Uid, message));
                        }
                        else if (stalled.Count == 0)
                        {
                            tally.NoVerdict++;
                            tally.NoVerdictReason = outcome.ErrorMessage;
                        }

                        // Otherwise it was cut short by our own kill, which says nothing about it.
                        break;
                }
            }
        }

        return failed;
    }

    /// <summary>
    /// The launch for a lane: with a capture directory, the worker is told where the suite's own captures go,
    /// one directory per lane so this lane's are found after each of its repetitions.
    /// </summary>
    private WorkerLaunchContext launchContext(int lane, WorkerPurpose purpose)
    {
        var context = new WorkerLaunchContext(lane, purpose);
        return incomingFor(lane, purpose) is { } incoming
            ? context with { Environment = new Dictionary<string, string> { [SoakCaptures.DirectoryVariable] = incoming } }
            : context;
    }

    private string? incomingFor(int lane, WorkerPurpose purpose)
        => string.IsNullOrWhiteSpace(CaptureDirectory)
            ? null
            : Path.Combine(Path.GetFullPath(CaptureDirectory), "incoming", $"{purpose.ToString().ToLowerInvariant()}-{lane}");

    /// <summary>
    /// After a repetition: the suite's captures of it, moved under the test they followed, then
    /// <see cref="Capture"/> for each test that failed. A capture never fails the soak.
    /// </summary>
    private async Task capture(int repetition, int lane, WorkerPurpose purpose, List<(string Uid, string? Message)> failed)
    {
        if (string.IsNullOrWhiteSpace(CaptureDirectory)) return;
        var root = Path.GetFullPath(CaptureDirectory);

        if (incomingFor(lane, purpose) is { } incoming) claimSuiteCaptures(root, incoming, repetition, failed);

        if (Capture is not { } hook) return;

        foreach (var (uid, message) in failed)
        {
            Tally tally;
            lock (_gate)
            {
                tally = _tallies[uid];
                if (tally.HostCaptures >= MaxCapturesPerTest)
                {
                    tally.CapturesSkipped++;
                    continue;
                }

                tally.HostCaptures++;
            }

            var directory = uniqueDirectory(root, tally.Test, repetition, "host");
            var context = new SoakCaptureContext(directory, tally.Test.DisplayName, _identityByUid.GetValueOrDefault(uid),
                repetition, lane, message, CaptureLimits);
            var record = await SoakCaptures.Run([hook], context, "host", CaptureTimeout);
            if (record.Error is not null) Log?.Invoke($"The capture after repetition {repetition} of {tally.Test.DisplayName} failed: {record.Error}");

            lock (_gate) tally.Captures.Add(new SoakCaptureLink(repetition, "host", directory, record.Files, record.Error));
        }
    }

    /// <summary>
    /// The suite's captures in a lane's incoming directory, each moved to the test it followed: the one its
    /// identity names, or the only test that failed in the repetition when it names none this soak knows.
    /// </summary>
    private void claimSuiteCaptures(string root, string incoming, int repetition, List<(string Uid, string? Message)> failed)
    {
        if (!Directory.Exists(incoming)) return;

        foreach (var directory in Directory.GetDirectories(incoming).Order(StringComparer.Ordinal))
        {
            try
            {
                // A capture.json is written last, so a directory without one is not finished, or not a capture
                if (SoakCaptures.Read(directory) is not { } captured) continue;

                var uid = failed.Select(f => f.Uid)
                    .FirstOrDefault(u => captured.Identity is not null && _identityByUid.GetValueOrDefault(u) == captured.Identity);
                var known = captured.Identity is not null && _identityByUid.ContainsValue(captured.Identity);
                if (uid is null && !known && failed.Count == 1) uid = failed[0].Uid;

                Tally? tally = null;
                lock (_gate)
                {
                    if (uid is not null) tally = _tallies[uid];
                    if (tally is not null && tally.SuiteCaptures >= MaxCapturesPerTest)
                    {
                        tally.CapturesSkipped++;
                        tally = null;
                    }
                    else if (tally is not null)
                    {
                        tally.SuiteCaptures++;
                    }
                }

                if (tally is null)
                {
                    // Over the cap, or following a test this soak does not count (a neighbour): not kept
                    Directory.Delete(directory, recursive: true);
                    continue;
                }

                var target = uniqueDirectory(root, tally.Test, repetition, "suite");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(directory, target);
                if (captured.Error is not null) Log?.Invoke($"The suite's capture after repetition {repetition} of {tally.Test.DisplayName} failed: {captured.Error}");

                lock (_gate) tally.Captures.Add(new SoakCaptureLink(repetition, "suite", target, captured.Files, captured.Error));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log?.Invoke($"A capture in {directory} could not be kept: {e.Message}");
            }
        }
    }

    /// <summary>What no repetition claimed (a neighbour's capture, or one that never finished) goes with the soak.</summary>
    private void removeIncoming()
    {
        if (string.IsNullOrWhiteSpace(CaptureDirectory)) return;

        try
        {
            var incoming = Path.Combine(Path.GetFullPath(CaptureDirectory), "incoming");
            if (Directory.Exists(incoming)) Directory.Delete(incoming, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke($"The soak's unclaimed captures could not be removed: {e.Message}");
        }
    }

    private static string uniqueDirectory(string root, WorkerTest test, int repetition, string source)
    {
        var folder = Path.Combine(root, SoakCaptureLink.FolderFor(test.DisplayName, test.Uid));
        var name = $"{repetition:0000}-{source}";
        var path = Path.Combine(folder, name);
        for (var i = 2; Directory.Exists(path); i++) path = Path.Combine(folder, $"{name}-{i}");
        return path;
    }

    /// <summary>A worker and what it is running now.</summary>
    private sealed class LiveWorker : IAsyncDisposable
    {
        private readonly List<string> _finished = [];

        public LiveWorker(IWorkerClient client, TimeProvider time)
        {
            Client = client;
            client.OnTestUpdate(update =>
            {
                if (update.InProgress)
                {
                    InFlight.TryAdd(update.Uid, time.GetTimestamp());
                }
                else
                {
                    InFlight.TryRemove(update.Uid, out _);
                    lock (_finished) _finished.Add(update.Uid);
                }
            });
        }

        public IWorkerClient Client { get; }
        public ConcurrentDictionary<string, long> InFlight { get; } = new(StringComparer.Ordinal);

        public void ClearFinished()
        {
            lock (_finished) _finished.Clear();
        }

        /// <summary>The tests that reached a verdict in this repetition, in the order they did.</summary>
        public IReadOnlyList<string> FinishedInOrder()
        {
            lock (_finished) return [.. _finished];
        }

        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    /// <summary>The running count for one test. Every access is under <see cref="_gate"/>.</summary>
    private sealed class Tally(WorkerTest test)
    {
        private readonly List<(int Repetition, TimeSpan Duration)> _durations = [];
        private readonly Dictionary<(string? Type, string Shape), (string? Example, string? Stack, List<int> Repetitions, Dictionary<string, int> Neighbours)> _failures = new();

        public WorkerTest Test { get; } = test;
        public int Passed { get; set; }
        public int Failed { get; private set; }
        public int Skipped { get; set; }
        public int NoVerdict { get; set; }
        public string? NoVerdictReason { get; set; }
        public List<SoakCaptureLink> Captures { get; } = [];
        public int HostCaptures { get; set; }
        public int SuiteCaptures { get; set; }
        public int CapturesSkipped { get; set; }

        public void Time(int repetition, TimeSpan? duration)
        {
            if (duration is { } measured) _durations.Add((repetition, measured));
        }

        public void Fail(int repetition, string? type, string? message, string? stackTrace, string? failedNeighbour)
        {
            Failed++;

            var key = (type, SoakResults.ShapeOf(message));
            if (!_failures.TryGetValue(key, out var group))
            {
                _failures[key] = group = (message, FailureStack.Excerpt(stackTrace), [], new Dictionary<string, int>(StringComparer.Ordinal));
            }

            group.Repetitions.Add(repetition);
            if (failedNeighbour is not null) group.Neighbours[failedNeighbour] = group.Neighbours.GetValueOrDefault(failedNeighbour) + 1;
        }

        public SoakTest ToTest(int? stopAfter, string? identity) => new(Test.Uid, Test.DisplayName)
        {
            Identity = identity,
            Passed = Passed,
            Failed = Failed,
            Skipped = Skipped,
            NoVerdict = NoVerdict,
            NoVerdictReason = NoVerdictReason,
            Isolated = Supervisor.IsIsolated(Test.Traits),
            StoppedEarly = stopAfter is { } limit && Failed >= limit,
            Captures = [.. Captures.OrderBy(c => c.Repetition).ThenBy(c => c.Source, StringComparer.Ordinal)],
            CapturesSkipped = CapturesSkipped,
            Failures =
            [
                .. _failures
                    .Select(x => new SoakFailure(x.Key.Type, x.Key.Shape, x.Value.Example, x.Value.Stack,
                        [.. x.Value.Repetitions.Order()])
                    {
                        FailedNeighbours =
                        [
                            .. x.Value.Neighbours
                                .OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal)
                                .Select(n => new SoakNeighbour(n.Key, n.Value))
                        ]
                    })
                    .OrderByDescending(x => x.Count).ThenBy(x => x.Repetitions[0])
            ],
            Durations = spread()
        };

        private SoakDurations? spread()
        {
            if (_durations.Count == 0) return null;

            var sorted = _durations.OrderBy(x => x.Duration).ThenByDescending(x => x.Repetition).ToList();
            return new SoakDurations(sorted[0].Duration, at(0.5), at(0.95), sorted[^1].Duration, sorted[^1].Repetition);

            TimeSpan at(double fraction) => sorted[(int)Math.Ceiling(fraction * sorted.Count) - 1].Duration;
        }
    }
}
