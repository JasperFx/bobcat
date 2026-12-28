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
/// </remarks>
public sealed class Soak
{
    private readonly IWorkerFactory _factory;
    private readonly object _gate = new();
    private Dictionary<string, Tally> _tallies = new(StringComparer.Ordinal);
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

        var startedAt = Time.GetUtcNow();
        _started = Time.GetTimestamp();
        _tallies = new Dictionary<string, Tally>(StringComparer.Ordinal);
        _abort = null;
        _outOfTime = false;

        var interrupted = false;
        try
        {
            var tests = await discover(ct);
            foreach (var test in tests) _tallies[test.Uid] = new Tally(test);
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

        return new SoakResults
        {
            Tests = [.. _tallies.Values.Select(t => t.ToTest(StopAfterFailures))],
            Times = Times,
            Workers = Math.Max(1, MaxParallelWorkers),
            FreshProcesses = FreshProcesses,
            StartedAt = startedAt,
            Elapsed = Time.GetElapsedTime(_started),
            Commit = Commit,
            OutOfTime = _outOfTime,
            Interrupted = interrupted,
            AbortReason = _abort
        };
    }

    private async Task<IReadOnlyList<WorkerTest>> discover(CancellationToken ct)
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

            if (Specifications.NarrowsAnything)
            {
                if (!File.Exists(path))
                {
                    _abort = "Specifications were selected by identity, but the worker wrote no spec manifest to join "
                             + "them to its tests (is it a Bobcat spec suite?)";
                    return [];
                }

                var (selected, missing) = SpecUidJoin.Select(SpecManifest.Read(path), tests, Specifications);
                if (missing is not null) _abort = missing;
                tests = selected;
            }

            return Filter is null ? tests : [.. tests.Where(Filter)];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _abort = $"The worker's tests could not be listed: {e.Message}";
            return [];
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
                        worker ??= new LiveWorker(await _factory.Launch(new WorkerLaunchContext(lane, purpose), ct), Time);
                        var (result, stalled) = await run(worker, next.Uids, ct);

                        // A worker that took the same Ctrl+C as this process did not crash.
                        ct.ThrowIfCancellationRequested();
                        record(next.Repetition, result, stalled);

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

    /// <summary>One repetition, killing the worker when a test has been in flight too long.</summary>
    private async Task<(WorkerRunResult Result, IReadOnlyDictionary<string, TimeSpan> Stalled)> run(
        LiveWorker worker, IReadOnlyList<string> uids, CancellationToken ct)
    {
        worker.InFlight.Clear();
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

    private void record(int repetition, WorkerRunResult result, IReadOnlyDictionary<string, TimeSpan> stalled)
    {
        lock (_gate)
        {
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

                        tally.Fail(repetition, outcome.ErrorType, outcome.ErrorMessage, outcome.StackTrace);
                        tally.Time(repetition, outcome.Duration);
                        break;

                    default:
                        if (stalled.TryGetValue(outcome.Uid, out var elapsed))
                        {
                            tally.Fail(repetition, null,
                                FormattableString.Invariant($"Stalled: no verdict after {elapsed.TotalSeconds:0.#}s, so its worker was killed"), null);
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
    }

    /// <summary>A worker and what it is running now.</summary>
    private sealed class LiveWorker : IAsyncDisposable
    {
        public LiveWorker(IWorkerClient client, TimeProvider time)
        {
            Client = client;
            client.OnTestUpdate(update =>
            {
                if (update.InProgress) InFlight.TryAdd(update.Uid, time.GetTimestamp());
                else InFlight.TryRemove(update.Uid, out _);
            });
        }

        public IWorkerClient Client { get; }
        public ConcurrentDictionary<string, long> InFlight { get; } = new(StringComparer.Ordinal);

        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    /// <summary>The running count for one test. Every access is under <see cref="_gate"/>.</summary>
    private sealed class Tally(WorkerTest test)
    {
        private readonly List<(int Repetition, TimeSpan Duration)> _durations = [];
        private readonly Dictionary<(string? Type, string Shape), (string? Example, string? Stack, List<int> Repetitions)> _failures = new();

        public WorkerTest Test { get; } = test;
        public int Passed { get; set; }
        public int Failed { get; private set; }
        public int Skipped { get; set; }
        public int NoVerdict { get; set; }
        public string? NoVerdictReason { get; set; }

        public void Time(int repetition, TimeSpan? duration)
        {
            if (duration is { } measured) _durations.Add((repetition, measured));
        }

        public void Fail(int repetition, string? type, string? message, string? stackTrace)
        {
            Failed++;

            var key = (type, SoakResults.ShapeOf(message));
            if (!_failures.TryGetValue(key, out var group))
            {
                _failures[key] = group = (message, FailureStack.Excerpt(stackTrace), []);
            }

            group.Repetitions.Add(repetition);
        }

        public SoakTest ToTest(int? stopAfter) => new(Test.Uid, Test.DisplayName)
        {
            Passed = Passed,
            Failed = Failed,
            Skipped = Skipped,
            NoVerdict = NoVerdict,
            NoVerdictReason = NoVerdictReason,
            Isolated = Supervisor.IsIsolated(Test.Traits),
            StoppedEarly = stopAfter is { } limit && Failed >= limit,
            Failures =
            [
                .. _failures
                    .Select(x => new SoakFailure(x.Key.Type, x.Key.Shape, x.Value.Example, x.Value.Stack,
                        [.. x.Value.Repetitions.Order()]))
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
