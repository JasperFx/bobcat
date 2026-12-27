using System.Text.Json;
using Bobcat.Ui.Contracts;

namespace Bobcat.Ui.Runs;

/// <summary>
/// The monitor's memory: every ingested event is folded into a per-run
/// <see cref="RunProjection"/> AND appended verbatim to a per-run NDJSON file, so a run can be
/// exported (CTRF/JUnit), replayed for debugging, or inspected after the monitor restarts.
/// The raw event stream is the source of truth; the projection is a cache over it — which is
/// exactly why a restarted monitor can rebuild itself by replaying the archives (see the
/// constructor).
/// </summary>
/// <remarks>
/// Ejecting a run (<see cref="Remove"/>) drops it from memory and moves its archive into the
/// <c>ejected/</c> subfolder — never deleted, but excluded from boot rehydration so an eject
/// survives a monitor restart. Data location: <c>Monitor:DataPath</c> configuration, then the
/// <c>BOBCAT_MONITOR_DATA</c> environment variable, then <c>~/.bobcat/monitor/runs</c>.
/// </remarks>
/// <remarks>
/// Two independent retention knobs, because the board and the archive are retained for
/// different reasons (issue #198). <see cref="SweepAging"/> bounds the ARCHIVE by age —
/// <c>Monitor:RetentionDays</c>, then <c>BOBCAT_MONITOR_RETENTION_DAYS</c>, then 14 days — and
/// is the only thing here that ever deletes a file. <see cref="SweepRetainedRuns"/> bounds the
/// BOARD by count — <c>Monitor:RetentionRuns</c>, then <c>BOBCAT_MONITOR_RETENTION_RUNS</c>,
/// then 5 — and only ever ejects, so a run evicted from the dashboard keeps its archive on
/// disk under the age policy for as long as that policy says. Zero or negative disables
/// either one.
/// </remarks>
public sealed class MonitorRunRegistry : IDisposable
{
    public const string DataPathVariable = "BOBCAT_MONITOR_DATA";
    public const string RetentionVariable = "BOBCAT_MONITOR_RETENTION_DAYS";
    public const string RetainedRunsVariable = "BOBCAT_MONITOR_RETENTION_RUNS";
    public const string EjectedFolder = "ejected";

    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(14);

    /// <summary>
    /// How many finished runs of one suite the board keeps by default. Counted per suite rather
    /// than per box — see <see cref="SweepRetainedRuns"/> for why a global cap is the wrong
    /// shape — and small on purpose: the console is a live dashboard, and the sixth-most-recent
    /// run of a suite is already something you would go to the archive for. It was 10 until
    /// bobcat#783, when the group became the repository rather than the checkout path: every
    /// worktree of a repository now shares the one allowance, so it holds fewer.
    /// </summary>
    public const int DefaultRetainedRuns = 5;

    /// <summary>
    /// <c>BOBCAT_MONITOR_ORPHAN_SECONDS</c>: how long a live run may go silent before it is orphaned
    /// (bobcat#784). Zero or negative turns live orphan detection off.
    /// </summary>
    public const string OrphanSecondsVariable = "BOBCAT_MONITOR_ORPHAN_SECONDS";

    /// <summary>
    /// How long a live run may go without an event before the console gives up on its publisher:
    /// three of the publisher's heartbeats (<c>MarkerStepRun.HeartbeatInterval</c> and the
    /// supervisor's are both ten seconds), so one dropped under backpressure costs nothing and a
    /// dead publisher shows within half a minute. Small, because the cost of a false orphan is one
    /// card flickering until its next event un-orphans it, and the cost of a late one is a progress
    /// bar on a run that died.
    /// </summary>
    public static readonly TimeSpan DefaultOrphanAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// <c>BOBCAT_MONITOR_SETTLE_SECONDS</c> (bobcat#886): how long a finished or orphaned run stays quiet before the
    /// registry keeps only its <see cref="RunProjection.Outcomes"/> and reads its detail from its archive. Zero or
    /// negative never settles, which keeps every run's detail in memory as 1.2.8 did.
    /// </summary>
    public const string SettleSecondsVariable = "BOBCAT_MONITOR_SETTLE_SECONDS";

    /// <summary>
    /// The grace period <c>AddBobcatUi</c> settles with (bobcat#886, the default for a composing host since bobcat#911): one <see cref="DefaultOrphanAfter"/>, so the
    /// straggler a worker publishes after the supervisor's <c>run_finished</c> usually lands before the run settles.
    /// </summary>
    public static readonly TimeSpan DefaultSettleAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The grace period that never settles: every run's detail stays in memory, as in 1.2.8. A registry constructed
    /// directly settles nothing unless told to; <c>AddBobcatUi</c>, and so <c>bobcat ui</c>, settles after
    /// <see cref="DefaultSettleAfter"/> unless <c>Monitor:SettleSeconds</c> or <c>BOBCAT_MONITOR_SETTLE_SECONDS</c>
    /// says otherwise (bobcat#911).
    /// </summary>
    public static readonly TimeSpan NeverSettle = TimeSpan.Zero;

    /// <summary>The settled runs whose detail is kept folded at once (bobcat#886).</summary>
    public const int DefaultDetailCacheRuns = 8;

    /// <summary>The scenarios the detail cache holds across its runs (bobcat#886), about 20 to 25 MB.</summary>
    public const int DefaultDetailCacheScenarios = 50_000;

    /// <summary>How long a folded run stays in the detail cache unread (bobcat#886).</summary>
    public static readonly TimeSpan DefaultDetailCacheIdle = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions serializerOptions = new(JsonSerializerDefaults.Web);

    private readonly string _dataPath;
    private readonly TimeSpan _retention;
    private readonly int _retainedRuns;
    private readonly TimeSpan _orphanAfter;
    private readonly TimeSpan _settleAfter;
    private readonly RunDetailCache _detail;
    private readonly TimeProvider _time;
    private readonly Dictionary<Guid, Entry> _entries = new();
    private readonly Lock _gate = new();

    private sealed class Entry
    {
        /// <summary>Replaced, not mutated, when a late event folds a settled run's archive back (bobcat#886).</summary>
        public required RunProjection Projection { get; set; }

        /// <summary>
        /// Opened lazily on the first NEW event — boot rehydration must not hold an open
        /// append handle for every historical run that will never publish again.
        /// </summary>
        public StreamWriter? Writer { get; set; }
    }

    private readonly Repositories.IRepositoryIdentity _identity;

    /// <summary>
    /// The 1.2.8 constructor, kept for a host compiled against it. Its runs never settle unless
    /// <c>BOBCAT_MONITOR_SETTLE_SECONDS</c> says so (bobcat#886).
    /// </summary>
    public MonitorRunRegistry(
        string? dataPath, TimeSpan? retention, int? retainedRuns,
        Repositories.IRepositoryIdentity? identity, TimeSpan? orphanAfter, TimeProvider? time)
        : this(dataPath, retention, retainedRuns, identity, orphanAfter, time, settleAfter: null)
    {
    }

    /// <param name="settleAfter">
    /// How long a finished or orphaned run stays quiet before only its summary is kept (bobcat#886); then
    /// <c>BOBCAT_MONITOR_SETTLE_SECONDS</c>, then <see cref="NeverSettle"/>. Zero or negative never settles.
    /// </param>
    /// <param name="detailCacheRuns">The settled runs whose folded detail is kept at once.</param>
    /// <param name="detailCacheScenarios">The scenarios the detail cache holds across its runs.</param>
    /// <param name="detailCacheIdle">How long a folded run stays in the detail cache unread.</param>
    public MonitorRunRegistry(
        string? dataPath = null, TimeSpan? retention = null, int? retainedRuns = null,
        Repositories.IRepositoryIdentity? identity = null, TimeSpan? orphanAfter = null, TimeProvider? time = null,
        TimeSpan? settleAfter = null, int detailCacheRuns = DefaultDetailCacheRuns,
        int detailCacheScenarios = DefaultDetailCacheScenarios, TimeSpan? detailCacheIdle = null)
    {
        _identity = identity ?? new Repositories.GitRepositoryIdentity();
        _time = time ?? TimeProvider.System;
        _dataPath = dataPath
                    ?? Environment.GetEnvironmentVariable(DataPathVariable)
                    ?? Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        ".bobcat", "monitor", "runs");

        // Zero or negative disables aging; the on/off switch and the length are one knob.
        _retention = retention
                     ?? retentionFromEnvironment()
                     ?? DefaultRetention;

        _retainedRuns = retainedRuns
                        ?? retainedRunsFromEnvironment()
                        ?? DefaultRetainedRuns;

        // Same knob shape: zero or negative means a silent run stays live until a restart orphans it.
        _orphanAfter = orphanAfter
                       ?? orphanAfterFromEnvironment()
                       ?? DefaultOrphanAfter;

        _settleAfter = settleAfter
                       ?? settleAfterFromEnvironment()
                       ?? NeverSettle;

        _detail = new RunDetailCache(detailCacheRuns, detailCacheScenarios, detailCacheIdle ?? DefaultDetailCacheIdle, _time);

        Directory.CreateDirectory(_dataPath);
        // Age before rehydrating, so a long-dead archive is never loaded just to be swept.
        SweepAging();
        rehydrate();
        // And bound the board after: a restart must not restore the 46 cards the policy had
        // already evicted, which is what makes the eviction stick the way a manual eject does.
        SweepRetainedRuns();
    }

    private static TimeSpan? retentionFromEnvironment()
        => double.TryParse(Environment.GetEnvironmentVariable(RetentionVariable), out var days)
            ? TimeSpan.FromDays(days)
            : null;

    private static int? retainedRunsFromEnvironment()
        => int.TryParse(Environment.GetEnvironmentVariable(RetainedRunsVariable), out var runs)
            ? runs
            : null;

    private static TimeSpan? orphanAfterFromEnvironment()
        => double.TryParse(Environment.GetEnvironmentVariable(OrphanSecondsVariable), out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;

    private static TimeSpan? settleAfterFromEnvironment()
        => double.TryParse(Environment.GetEnvironmentVariable(SettleSecondsVariable), out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;

    /// <summary>
    /// Replays every non-ejected archive back into a projection, so a monitor restart forgets
    /// nothing. A rehydrated run with no terminal RunFinished is marked
    /// <see cref="RunProjection.Orphaned"/> — its publisher is gone, and rendering it as
    /// "still running" forever would be a lie. Any new event for the run un-orphans it (the
    /// publisher survived the monitor's restart).
    /// </summary>
    /// <remarks>
    /// When runs settle (bobcat#886), a run whose sidecar still matches its archive is restored from the sidecar and
    /// its archive is never opened; any other is replayed and settled at once, so start-up holds one run's detail at a
    /// time rather than the board's.
    /// </remarks>
    private void rehydrate()
    {
        foreach (var file in Directory.EnumerateFiles(_dataPath, "*.ndjson"))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var runId)) continue;

            if (SettlingEnabled
                && RunSummaryFile.TryRead(RunSummaryFile.PathFor(_dataPath, runId), new FileInfo(file).Length) is { } summary)
            {
                var restored = RunProjection.FromSummaryFile(runId, summary);
                if (restored.Announced) restored.RepositorySlug = _identity.SlugFor(restored.Repository);
                restored.Orphaned = !restored.Finished;
                _entries[runId] = new Entry { Projection = restored };
                continue;
            }

            var projection = fold(runId, file);
            if (projection == null) continue;

            projection.Orphaned = !projection.Finished;
            var entry = new Entry { Projection = projection };
            _entries[runId] = entry;

            if (SettlingEnabled) settle(runId, entry)?.Write(RunSummaryFile.PathFor(_dataPath, runId));
        }
    }

    /// <summary>
    /// Replay one archive into a fresh projection: start-up, a settled run's detail read and a settled run woken by a
    /// late event all use this one fold, so they cannot disagree. Null when the archive holds no event.
    /// </summary>
    private RunProjection? fold(Guid runId, string file)
    {
        var projection = new RunProjection(runId);
        var replayed = 0;

        // ReadWrite sharing: a reader must not fail because a writer for the run has just been opened
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var @event = JsonSerializer.Deserialize<MonitorEvent>(line, serializerOptions);
                if (@event == null) continue;
                // The event's own stamp, not the restart's clock (bobcat#784): a replayed run
                // was last heard from when its publisher last spoke. An event with no stamp
                // of its own (a step) leaves the previous one standing.
                projection.Apply(@event, MonitorEventTime.Of(@event) ?? projection.LastEventAt);
                attribute(projection, @event);
                replayed++;
            }
            catch
            {
                // A torn tail line (monitor killed mid-write) must not sink the whole run.
            }
        }

        return replayed == 0 ? null : projection;
    }

    public string DataPath => _dataPath;

    /// <summary>Zero or negative means aging is disabled.</summary>
    public TimeSpan Retention => _retention;

    /// <summary>
    /// How many finished runs of one job the board keeps. Zero or negative means unbounded.
    /// </summary>
    public int RetainedRuns => _retainedRuns;

    /// <summary>
    /// Age the archive directory: any archive whose last write is older than the retention
    /// period is retired. A stale live archive is ejected exactly like a manual
    /// <see cref="Remove"/> (dropped from the dashboard, moved to <c>ejected/</c>); a stale
    /// ejected archive is deleted. Moving preserves the file's timestamp, so a run aged out
    /// of the live folder falls to the delete pass in the same sweep — the grace period in
    /// <c>ejected/</c> exists for runs ejected by hand, not as a second countdown. The mtime
    /// is the aging clock on purpose: every ingested event (heartbeats included) appends to
    /// the archive, so a file untouched for the whole retention period has had a dead
    /// publisher for exactly that long. Runs on construction (before rehydrate, so a
    /// long-dead archive is never loaded just to be swept) and periodically from
    /// <see cref="ArchiveRetentionService"/>.
    /// </summary>
    public (int Ejected, int Deleted) SweepAging()
    {
        if (_retention <= TimeSpan.Zero) return (0, 0);

        var cutoff = DateTime.UtcNow - _retention;
        var ejected = 0;
        var deleted = 0;

        lock (_gate)
        {
            foreach (var file in Directory.EnumerateFiles(_dataPath, "*.ndjson"))
            {
                if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;

                if (Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var runId)
                    && _entries.ContainsKey(runId))
                {
                    // System.Threading.Lock is reentrant, so reusing the one eject code path
                    // from under the sweep's own lock is safe.
                    if (Remove(runId)) ejected++;
                }
                else
                {
                    // Boot-time sweep (nothing rehydrated yet) or a file nobody tracks.
                    try
                    {
                        Directory.CreateDirectory(Path.Combine(_dataPath, EjectedFolder));
                        File.Move(file, Path.Combine(_dataPath, EjectedFolder, Path.GetFileName(file)), overwrite: true);
                        ejected++;
                    }
                    catch
                    {
                        // A file that can't be moved right now ages again on the next sweep.
                    }
                }
            }

            // A sidecar whose archive has gone, by the sweep above or by hand, summarizes nothing (bobcat#886)
            foreach (var sidecar in Directory.EnumerateFiles(_dataPath, "*" + RunSummaryFile.Suffix))
            {
                var stem = Path.GetFileName(sidecar)[..^RunSummaryFile.Suffix.Length];
                if (!File.Exists(Path.Combine(_dataPath, stem + ".ndjson"))) RunSummaryFile.Delete(sidecar);
            }

            var ejectedDir = Path.Combine(_dataPath, EjectedFolder);
            if (Directory.Exists(ejectedDir))
            {
                foreach (var file in Directory.EnumerateFiles(ejectedDir, "*.ndjson"))
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;

                    try
                    {
                        File.Delete(file);
                        deleted++;
                    }
                    catch
                    {
                        // Same rule: failure to delete now is retried by the next sweep.
                    }
                }
            }
        }

        return (ejected, deleted);
    }

    /// <summary>
    /// Bound the BOARD: keep the most recent <see cref="RetainedRuns"/> finished runs of each
    /// suite and eject the rest (issue #198). Ejecting, never deleting — the archive stays on
    /// disk under the age policy, which is the same promise the manual Eject button makes and
    /// the whole reason an automatic policy is reasonable at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <strong>A suite's identity is its repository and its name</strong>, not the box. A global
    /// cap is the wrong shape for a shared console: the board observed on this machine carried
    /// four repositories' worktrees at once, and a global 20 would have let the busiest of them
    /// evict every card the quiet ones had — the opposite of what someone watching their own
    /// gate wants. Per suite is also the familiar shape ("the last N builds of this job"), and it
    /// is the identity the card is already named by.
    /// </para>
    /// <para>
    /// <strong>The repository is the slug, not the checkout path</strong> (bobcat#783).
    /// <c>RunStarted.Repository</c> is the directory the suite ran in, worktrees included, so a
    /// group keyed on it gave every worktree its own allowance: one development box held 824 runs
    /// across 213 (path, suite) groups and 74 paths, while the board's repository filter grouped
    /// the same runs by slug. The group is <see cref="RunProjection.RepositorySlug"/> when the
    /// registry could resolve one, so every branch and worktree of a repository shares the one
    /// allowance — the branch is a property of the run, not part of the group. A run with no slug
    /// (a path that is not a checkout on this machine) keeps its path, as before: unattributed is
    /// an answer, and folding every unattributed run into one group would be a guess.
    /// </para>
    /// <para>
    /// <strong>A run that is not finished is never evicted</strong>, however old the board
    /// thinks it is. Gate runs here are 20 to 50 minutes and the person watching one must not
    /// have it disappear because the suite ran nine more times; an orphan (publisher gone, no
    /// terminal event) is the case that lingers, and it is evictable exactly because nobody is
    /// watching it finish. Live runs do not count against the cap either — being at capacity is
    /// a statement about history, not about how many suites may run at once.
    /// </para>
    /// <para>
    /// Ordering is by start, and a run with no <c>run_started</c> at all sorts oldest: it has
    /// no claim to a slot ahead of one that announced itself.
    /// </para>
    /// <para>
    /// <strong>The suite's last whole run is kept beside them</strong>, when the runs inside the cap
    /// are all re-runs of a part of it. Five one-spec re-runs used to eject the run whose failures
    /// they were re-running, and the board then had nothing that said how the suite stood. A whole
    /// run is one within a tenth of the largest on the board, so a suite that lost a few tests since
    /// does not hold on to its old, larger run. At most one run over the cap.
    /// </para>
    /// </remarks>
    public IReadOnlyList<Guid> SweepRetainedRuns()
    {
        if (_retainedRuns <= 0) return [];

        lock (_gate)
        {
            var doomed = _entries.Values
                .Select(e => e.Projection)
                .Where(p => p.Finished || p.Orphaned)
                .GroupBy(p => (p.RepositorySlug ?? p.Repository, p.Suite))
                .SelectMany(job =>
                {
                    var newestFirst = job.OrderByDescending(p => p.StartedAt ?? DateTimeOffset.MinValue).ToList();
                    var whole = lastWholeRun(newestFirst);
                    return newestFirst.Skip(_retainedRuns).Where(p => p != whole);
                })
                .Select(p => p.RunId)
                .ToList();

            return doomed.Where(Remove).ToList();
        }
    }

    private static RunProjection? lastWholeRun(IReadOnlyList<RunProjection> newestFirst)
    {
        var finished = newestFirst.Where(p => p.Finished && p.ScenarioCount > 0).ToList();
        if (finished.Count == 0) return null;

        var largest = finished.Max(p => p.ScenarioCount);
        return finished.First(p => p.ScenarioCount * 10 >= largest * 9);
    }

    public string ArchiveFileFor(Guid runId) => Path.Combine(_dataPath, $"{runId}.ndjson");

    public string EjectedFileFor(Guid runId) => Path.Combine(_dataPath, EjectedFolder, $"{runId}.ndjson");

    /// <summary>
    /// Where a run is (bobcat#646): on the board, ejected from it with its archive kept, or unknown —
    /// so a page open on a run the board evicted can say so instead of reading as a run that never was.
    /// </summary>
    public RunWhereabouts WhereIs(Guid runId)
    {
        lock (_gate)
        {
            if (_entries.ContainsKey(runId)) return new RunWhereabouts(RunWhereabouts.OnBoard, ArchiveFileFor(runId), _retainedRuns);
        }

        var ejected = EjectedFileFor(runId);
        return File.Exists(ejected)
            ? new RunWhereabouts(RunWhereabouts.Ejected, ejected, _retainedRuns)
            : new RunWhereabouts(RunWhereabouts.Unknown, null, _retainedRuns);
    }

    /// <summary>Fold a batch into the projections and append each event to its run's archive.</summary>
    /// <summary>
    /// Resolve the run's canonical repository once, when it announces where it runs (stoat#64) —
    /// on live ingest and on archive replay alike, so a restarted host attributes the same runs.
    /// </summary>
    private void attribute(RunProjection projection, MonitorEvent @event)
    {
        if (@event is RunStarted) projection.RepositorySlug = _identity.SlugFor(projection.Repository);
    }

    public void Record(IReadOnlyList<MonitorEvent> events)
    {
        RunChanges change;
        lock (_gate)
        {
            var touched = new HashSet<Guid>();
            var order = new List<Guid>();
            var wasFinished = new Dictionary<Guid, bool>();
            // One reading of the clock for the batch: what the orphan sweep compares against is
            // when THIS console heard the run, never the publisher's own stamp (RunProjection.LastEventAt).
            var now = _time.GetUtcNow();

            foreach (var @event in events)
            {
                var entry = ensureEntry(@event.RunId);
                // bobcat#886: a late event for a settled run (a straggler after run_finished, a publisher back after
                // an orphan) folds the archive back first. File IO under the lock, on a rare path: that is what the
                // grace period before settling is for.
                if (!entry.Projection.HasDetail) wake(@event.RunId, entry);
                wasFinished.TryAdd(@event.RunId, entry.Projection.Finished);
                entry.Projection.Apply(@event, now);
                attribute(entry.Projection, @event);
                // A live event means a live publisher — a rehydrated or silent run is orphaned no more.
                entry.Projection.Orphaned = false;

                entry.Writer ??= openWriter(@event.RunId);
                // Declared type MonitorEvent keeps the polymorphic "type" discriminator on the
                // line, so an archived line is byte-for-byte re-ingestable.
                entry.Writer.WriteLine(JsonSerializer.Serialize(@event, serializerOptions));
                if (touched.Add(@event.RunId)) order.Add(@event.RunId);
            }

            foreach (var runId in touched)
            {
                _entries[runId].Writer?.Flush();
            }

            var finished = order.Where(x => !wasFinished[x] && _entries[x].Projection.Finished).ToList();

            // A run finishing is the only moment the finished-run pool grows, so it is the only
            // moment the board can go over its cap. Reentrant lock, one eject code path.
            IReadOnlyList<Guid> removed = events.Any(e => e is RunFinished) ? SweepRetainedRuns() : [];

            change = new RunChanges(order, finished, [], removed);
        }

        // Outside the gate on purpose: a handler runs arbitrary code, and holding the lock across
        // it would let a subscriber deadlock ingestion. Raised after the fold, so anyone who reads
        // the registry in response sees the events that caused the notification.
        Changed?.Invoke();
        RunsChanged?.Invoke(change);
    }

    /// <summary>
    /// Raised beside <see cref="Changed"/>, at the same moments and after it, saying which runs the change touched
    /// (bobcat#887), so a host keeping something derived from the runs can do work proportional to the change rather
    /// than to the board: read just those runs, with <see cref="ReadRuns{T}"/> or <see cref="Read{T}"/>.
    /// </summary>
    /// <remarks>
    /// The same rules as <see cref="Changed"/>: raised outside the registry's lock, and a subscriber must be cheap
    /// and must not throw. Ejecting a run by hand (<see cref="Remove"/>, <see cref="RemoveWhere"/>) and the archive's
    /// age sweep raise neither event, as before.
    /// </remarks>
    public event Action<RunChanges>? RunsChanged;

    /// <summary>
    /// Shape the named runs into a result under the registry's gate, as <see cref="ReadAll{T}"/> does for every run
    /// (bobcat#887). A run the board does not have is left out, so the list may be shorter than
    /// <paramref name="runIds"/>; it keeps their order.
    /// </summary>
    public T ReadRuns<T>(IEnumerable<Guid> runIds, Func<IReadOnlyList<RunProjection>, T> reader)
    {
        lock (_gate)
        {
            var runs = runIds.Distinct()
                .Select(x => _entries.TryGetValue(x, out var entry) ? entry.Projection : null)
                .OfType<RunProjection>()
                .ToList();
            return reader(runs);
        }
    }

    /// <summary>
    /// Raised after a batch has been folded in. Deliberately a bare <c>Action</c> and not a typed
    /// signal: this project must not learn about anything in the host that composes it.
    /// </summary>
    /// <remarks>
    /// It exists so run observation can be driven by ingestion instead of by a clock. Stoat used
    /// to discover new runs by asking <c>GET /api/runs</c> over HTTP every 15 seconds — including,
    /// after the fold, over localhost to its own process. Subscribers must be cheap and must not
    /// throw; an exception here would surface on the ingestion path. <see cref="RunsChanged"/> is raised right
    /// after it and says which runs changed (bobcat#887).
    /// </remarks>
    public event Action? Changed;

    /// <summary>
    /// How long a live run may go silent before <see cref="SweepOrphans"/> orphans it. Zero or
    /// negative means never: only a restart orphans a run then.
    /// </summary>
    public TimeSpan OrphanAfter => _orphanAfter;

    /// <summary>
    /// Orphan every live run nothing has been heard from for <see cref="OrphanAfter"/> (bobcat#784):
    /// its publisher died while the console was up, and without this the card kept a progress bar,
    /// could not be ejected and was never evicted. Returns what was orphaned by this sweep, with when
    /// each was last heard from; a run already orphaned, or finished, is never in it. The next event
    /// for an orphaned run un-orphans it exactly as it does after a restart. <see cref="Changed"/> is
    /// raised when anything was orphaned, since the runs' states changed without a batch.
    /// </summary>
    public IReadOnlyList<(Guid RunId, DateTimeOffset LastEventAt)> SweepOrphans()
    {
        if (_orphanAfter <= TimeSpan.Zero) return [];

        var orphaned = new List<(Guid, DateTimeOffset)>();
        lock (_gate)
        {
            var cutoff = _time.GetUtcNow() - _orphanAfter;
            foreach (var projection in _entries.Values.Select(e => e.Projection))
            {
                if (projection.Finished || projection.Orphaned || projection.LastEventAt > cutoff) continue;
                projection.Orphaned = true;
                orphaned.Add((projection.RunId, projection.LastEventAt));
            }
        }

        if (orphaned.Count > 0)
        {
            Changed?.Invoke();
            var ids = orphaned.Select(x => x.Item1).ToList();
            RunsChanged?.Invoke(new RunChanges(ids, [], ids, []));
        }

        return orphaned;
    }

    public IReadOnlyList<RunProjection> All()
    {
        lock (_gate) return _entries.Values.Select(e => e.Projection).ToList();
    }

    public RunProjection? Find(Guid runId)
    {
        lock (_gate) return _entries.TryGetValue(runId, out var entry) ? entry.Projection : null;
    }

    /// <summary>
    /// Shape one run into a result UNDER the registry's gate. Projections mutate while
    /// ingestion runs, so a reader enumerating scenarios outside the lock can see a torn
    /// collection — exports and MCP tools read through here instead.
    /// </summary>
    public T? Read<T>(Guid runId, Func<RunProjection, T> reader) where T : class
    {
        lock (_gate)
        {
            return _entries.TryGetValue(runId, out var entry) ? reader(entry.Projection) : null;
        }
    }

    /// <summary>All-runs variant of <see cref="Read{T}"/> — same torn-read rationale.</summary>
    public T ReadAll<T>(Func<IReadOnlyList<RunProjection>, T> reader)
    {
        lock (_gate)
        {
            return reader(_entries.Values.Select(e => e.Projection).ToList());
        }
    }

    /// <summary>
    /// Eject: forget the run and move its archive to <c>ejected/</c>. The data survives on
    /// disk, but boot rehydration skips it — an eject would otherwise silently undo itself on
    /// the next monitor restart.
    /// </summary>
    public bool Remove(Guid runId)
    {
        lock (_gate)
        {
            if (!_entries.Remove(runId, out var entry)) return false;
            entry.Writer?.Dispose();
            // An ejected run is never restored from a sidecar, so the sidecar goes rather than moves (bobcat#886)
            RunSummaryFile.Delete(RunSummaryFile.PathFor(_dataPath, runId));
            _detail.Evict(runId);

            try
            {
                var archive = ArchiveFileFor(runId);
                if (File.Exists(archive))
                {
                    Directory.CreateDirectory(Path.Combine(_dataPath, EjectedFolder));
                    File.Move(archive, EjectedFileFor(runId), overwrite: true);
                }
            }
            catch
            {
                // Losing the move is not worth failing the eject over; worst case the run
                // rehydrates once more on the next restart.
            }

            return true;
        }
    }

    /// <summary>
    /// Eject every run matching <paramref name="predicate"/>, on exactly the terms
    /// <see cref="Remove"/> ejects one — the archives move to <c>ejected/</c> and stay on disk.
    /// This is the server half of the dashboard's bulk controls (issue #197); the count is what
    /// the UI already told the user it would take.
    /// </summary>
    /// <remarks>
    /// A run that is still live is never ejected here, whatever the predicate says. Not out of
    /// caution: it does not work. The next event from a publisher that is still running
    /// recreates the entry, so ejecting a live run buys a card that reappears seconds later and
    /// a count that lied. A run the registry has marked <see cref="RunProjection.Orphaned"/> is
    /// fair game — that publisher is gone by definition.
    /// </remarks>
    public IReadOnlyList<Guid> RemoveWhere(Func<RunProjection, bool> predicate)
    {
        lock (_gate)
        {
            var doomed = _entries.Values
                .Select(e => e.Projection)
                .Where(p => p.Finished || p.Orphaned)
                .Where(predicate)
                .Select(p => p.RunId)
                .ToList();

            return doomed.Where(Remove).ToList();
        }
    }

    /// <summary>Raw archive bytes for the NDJSON export. Flushes first so the tail is current.</summary>
    public byte[]? ReadArchive(Guid runId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(runId, out var entry)) entry.Writer?.Flush();
        }

        var file = ArchiveFileFor(runId);
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }

    /// <summary>Whether runs settle at all (bobcat#886).</summary>
    public bool SettlingEnabled => _settleAfter > TimeSpan.Zero;

    /// <summary>
    /// How long a finished or orphaned run stays quiet before it settles (bobcat#886). Zero or negative means never.
    /// </summary>
    public TimeSpan SettleAfter => _settleAfter;

    /// <summary>
    /// Settle every finished or orphaned run nothing has been heard from for <see cref="SettleAfter"/> (bobcat#886):
    /// keep its <see cref="RunProjection.Outcomes"/>, drop its scenario detail, close its archive writer, and write the
    /// sidecar start-up reads instead of the archive. The detail stays readable through
    /// <see cref="ReadDetailAsync{T}"/>. Raises neither <see cref="Changed"/> nor <see cref="RunsChanged"/>, since no
    /// value a board reader sees has moved. Returns the runs settled by this sweep.
    /// </summary>
    public IReadOnlyList<Guid> SettleQuietRuns()
    {
        if (!SettlingEnabled) return [];

        var settled = new List<(Guid RunId, RunSummaryFile Summary)>();
        lock (_gate)
        {
            var cutoff = _time.GetUtcNow() - _settleAfter;
            foreach (var (runId, entry) in _entries)
            {
                var run = entry.Projection;
                if (!run.HasDetail || !(run.Finished || run.Orphaned) || run.LastEventAt > cutoff) continue;
                if (settle(runId, entry) is { } summary) settled.Add((runId, summary));
            }
        }

        // Outside the lock: a slow disk must not hold up ingestion. A sidecar that fails to write only costs the next
        // start-up a replay of that archive, and one a late event made stale fails its length check.
        foreach (var (runId, summary) in settled)
        {
            try
            {
                summary.Write(RunSummaryFile.PathFor(_dataPath, runId));
            }
            catch
            {
                // See above: the archive stays the source of truth
            }
        }

        return settled.Select(x => x.RunId).ToList();
    }

    /// <summary>Settle one run under the lock; the sidecar to write, or null when the run has no archive to read back.</summary>
    private RunSummaryFile? settle(Guid runId, Entry entry)
    {
        entry.Writer?.Dispose();
        entry.Writer = null;

        var archive = new FileInfo(ArchiveFileFor(runId));
        // Nothing to read the detail back from: keep it
        if (!archive.Exists) return null;

        entry.Projection.Settle();
        return entry.Projection.ToSummaryFile(archive.Length);
    }

    /// <summary>Fold a settled run's archive back into a live projection, because an event has arrived for it.</summary>
    private void wake(Guid runId, Entry entry)
    {
        var settled = entry.Projection;
        var archive = ArchiveFileFor(runId);
        var folded = (File.Exists(archive) ? fold(runId, archive) : null) ?? new RunProjection(runId);
        folded.AdoptBoardFacts(settled);
        entry.Projection = folded;

        // Stale the moment the archive grows, which it is about to
        RunSummaryFile.Delete(RunSummaryFile.PathFor(_dataPath, runId));
        _detail.Evict(runId);
    }

    /// <summary>
    /// Shape one run's full detail (steps, cells, exceptions, prior attempts, lanes' uids) into a result, whether the
    /// run is live or settled (bobcat#886). A live run is read under the registry's lock, exactly as
    /// <see cref="Read{T}"/> reads it. A settled run is folded from its archive outside that lock, into a small cache
    /// shared by every reader, so ingestion never waits on a fold. <paramref name="reader"/> must not keep the
    /// projection it is handed.
    /// </summary>
    public Task<RunDetailRead<T>> ReadDetailAsync<T>(
        Guid runId, Func<RunProjection, T> reader, CancellationToken cancellation = default)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(runId, out var entry)) return Task.FromResult(notOnBoard<T>(runId));
            if (entry.Projection.HasDetail) return Task.FromResult(new RunDetailRead<T>(RunDetailState.Read, reader(entry.Projection)));
        }

        return Task.Run(() => ReadDetail(runId, reader), cancellation);
    }

    /// <summary>
    /// The synchronous form of <see cref="ReadDetailAsync{T}"/>, for a caller that is synchronous already. A settled
    /// run's fold runs on the calling thread.
    /// </summary>
    public RunDetailRead<T> ReadDetail<T>(Guid runId, Func<RunProjection, T> reader)
    {
        RunProjection board;
        lock (_gate)
        {
            if (!_entries.TryGetValue(runId, out var entry)) return notOnBoard<T>(runId);
            if (entry.Projection.HasDetail) return new RunDetailRead<T>(RunDetailState.Read, reader(entry.Projection));
            board = entry.Projection;
        }

        var archive = new FileInfo(ArchiveFileFor(runId));
        if (!archive.Exists)
        {
            return new RunDetailRead<T>(RunDetailState.ArchiveMissing, default)
            {
                Problem = $"run {runId} has settled and its archive {archive.FullName} is gone, so only its summary is known"
            };
        }

        RunProjection detail;
        try
        {
            detail = _detail.Get(runId, archive.Length, board.Outcomes.Counts.Scenarios, () =>
            {
                var folded = fold(runId, archive.FullName) ?? new RunProjection(runId);
                folded.AdoptBoardFacts(board);
                return folded;
            });
        }
        catch (Exception e)
        {
            return new RunDetailRead<T>(RunDetailState.ArchiveUnreadable, default)
            {
                Problem = $"run {runId} has settled and its archive {archive.FullName} could not be read: {e.Message}"
            };
        }

        return new RunDetailRead<T>(RunDetailState.Read, reader(detail));
    }

    private static RunDetailRead<T> notOnBoard<T>(Guid runId)
        => new(RunDetailState.NotOnBoard, default) { Problem = $"run {runId} is not known to this monitor" };

    /// <summary>The settled runs whose detail is folded in memory now (bobcat#886).</summary>
    internal IReadOnlyList<Guid> DetailCached => _detail.Held;

    /// <summary>How many archive folds detail reads have cost (bobcat#886): the seam single-flight is tested by.</summary>
    internal int DetailFolds => _detail.Folds;

    private Entry ensureEntry(Guid runId)
    {
        if (!_entries.TryGetValue(runId, out var entry))
        {
            entry = new Entry { Projection = new RunProjection(runId) };
            _entries[runId] = entry;
        }

        return entry;
    }

    private FileStream openStream(Guid runId)
        // Append mode: a run continuing after a monitor restart (or re-appearing after an
        // eject) extends its archive rather than truncating it.
        => new(ArchiveFileFor(runId), FileMode.Append, FileAccess.Write, FileShare.Read);

    private StreamWriter openWriter(Guid runId) => new(openStream(runId));

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var entry in _entries.Values)
            {
                try { entry.Writer?.Dispose(); }
                catch { }
            }

            _entries.Clear();
        }
    }
}

/// <summary>
/// Which runs one change to a <see cref="MonitorRunRegistry"/> touched (bobcat#887), raised by
/// <see cref="MonitorRunRegistry.RunsChanged"/> after an ingested batch is folded in, or after the orphan sweep.
/// </summary>
/// <param name="Runs">Every run whose projection changed, in the order the batch first named it: a run an event was
/// folded into, or one the sweep orphaned. A run ejected by the same change is in <paramref name="Removed"/> too.</param>
/// <param name="Finished">The runs in <paramref name="Runs"/> that finished with this change.</param>
/// <param name="Orphaned">The runs the orphan sweep orphaned; empty for an ingested batch.</param>
/// <param name="Removed">The finished runs the board ejected to stay within its per-suite cap, after this batch.</param>
public sealed record RunChanges(
    IReadOnlyList<Guid> Runs,
    IReadOnlyList<Guid> Finished,
    IReadOnlyList<Guid> Orphaned,
    IReadOnlyList<Guid> Removed);

/// <summary>
/// Where a run is (bobcat#646). <c>board</c>: the board has it. <c>ejected</c>: it was ejected — by
/// hand or because the board keeps only the latest <see cref="RetainedRuns"/> finished runs of each
/// suite — and its archive is kept at <see cref="Archive"/>. <c>unknown</c>: this console never had it.
/// </summary>
public record RunWhereabouts(string State, string? Archive, int RetainedRuns)
{
    public const string OnBoard = "board";
    public const string Ejected = "ejected";
    public const string Unknown = "unknown";
}
