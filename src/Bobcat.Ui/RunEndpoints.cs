using System.Text;
using Bobcat.Ui.Runs;
using Wolverine.Http;

namespace Bobcat.Ui;

/// <summary>
/// One run as an external consumer sees it. This is a PUBLIC wire contract, not just the
/// dashboard's list model: an outside tool correlating its own work to a suite (by
/// <c>BOBCAT_RUN_TAG</c>) has no other way in, so the summary carries enough to render a
/// verdict without a second call — outcome counts and scenario progress included.
/// </summary>
public record RunSummary(
    Guid RunId,
    string Suite,
    string Repository,
    string? Branch,
    string Mode,
    bool Finished,
    bool Orphaned,
    int? ExitCode,
    int Scenarios,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt)
{
    /// <summary>The opaque BOBCAT_RUN_TAG this run was launched with, if any.</summary>
    public string? Tag { get; init; }

    /// <summary>
    /// The canonical <c>owner/name</c> behind <see cref="Repository"/>'s local path (stoat#64), or
    /// null when that path is not a checkout on this box. Additive.
    /// </summary>
    public string? RepositorySlug { get; init; }

    /// <summary>The Claude Code session that started the run (bobcat#389, stoat#76), or null. Additive.</summary>
    public string? Session { get; init; }

    /// <summary>The monitor command that caused the run (stoat#77), or null. Additive.</summary>
    public string? Command { get; init; }

    /// <summary>Declared scenario total, when the publisher knew it up front.</summary>
    public int? TotalScenarios { get; init; }

    /// <summary>Scenarios that have reported an outcome — live progress for a running suite.</summary>
    public int ScenariosFinished { get; init; }

    // Final counts, present once RunFinished arrives. Indeterminate stays separate from Failed
    // for the same reason exit 2 is not exit 1 — "we don't know" is not a red build.
    public int? Passed { get; init; }
    public int? Failed { get; init; }
    public int? PassedOnRetry { get; init; }
    public int? Indeterminate { get; init; }

    /// <summary>Skipped tests (bobcat#655): neither passed nor failed. Null when the publisher did not say.</summary>
    public int? Skipped { get; init; }

    /// <summary>
    /// Acceptance specs that failed outside strict mode (bobcat#545), the publisher's own count (bobcat#878):
    /// neither passed nor failed. Null when the publisher did not say. Additive.
    /// </summary>
    public int? AcceptanceFailing { get; init; }

    /// <summary>
    /// Events the publisher dropped on the way to this console (bobcat#767, #878): when set, the scenario
    /// list may be short while the counts are complete. Null when nothing was dropped. Additive.
    /// </summary>
    public int? DroppedEvents { get; init; }

    /// <summary>
    /// When this console last heard from the run (bobcat#784): the console's clock at the last event's
    /// arrival, or the last event's own stamp for a run replayed from its archive. What live orphan
    /// detection reads. Additive.
    /// </summary>
    public DateTimeOffset? LastEventAt { get; init; }
}

/// <summary>
/// One run in full: the summary plus every scenario's current state. Same wire-contract status
/// as <see cref="RunSummary"/> — the per-scenario view is how an outside consumer (or the
/// viewer's own end-to-end suite, <c>Bobcat.Ui.Specs</c>) verifies an outcome without
/// replaying the NDJSON archive.
/// </summary>
public record RunDetail(RunSummary Run, ScenarioResult[] Scenarios)
{
    // The supervisor's topology (issue #84). All three are empty for an in-process run —
    // nothing is inferred for a run that never announced a lane. Additive, so a consumer
    // written against the two-member shape keeps deserializing.

    /// <summary>Supervisor lanes in lane order, each with what it was handed and what it is running now.</summary>
    public LaneResult[] Lanes { get; init; } = [];

    /// <summary>Resources the supervisor recycled before a retry, in order.</summary>
    public RecycleResult[] Recycles { get; init; } = [];

    /// <summary>Worker processes that died, with lane, exit code and last standard error.</summary>
    public WorkerFaultResult[] WorkerFaults { get; init; } = [];

    /// <summary>Tests the supervisor reported as stalled (issue #145), in detection order. Additive.</summary>
    public StallResult[] Stalls { get; init; } = [];

    /// <summary>
    /// The supervisor's latest progress heartbeat (issue #148), when the run publishes one —
    /// the only live progress a foreign-framework worker gives. Null otherwise. Additive.
    /// </summary>
    public RunProgressResult? Progress { get; init; }
}

/// <summary>
/// One supervisor lane. <c>Status</c> is running / finished / crashed. <c>Uids</c> is what the
/// lane was handed on its latest pass (a same-process retry hands the lane only the retried
/// tests, so this is "working through now", not everything it ever ran); <c>Running</c> is the
/// subset of those uids whose scenario has no outcome yet; <c>Passes</c> counts how many times the
/// lane was handed work. <c>Outcomes</c> is how many results the worker reported when it finished.
/// </summary>
public record LaneResult(
    int Lane,
    string Status,
    int Passes,
    string[] Uids,
    string[] Running,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    int? Outcomes)
{
    /// <summary>The OS pid of the lane's worker process (issue #146), when known. Additive.</summary>
    public int? ProcessId { get; init; }
}

public record RecycleResult(string Resource, DateTimeOffset At);

/// <summary>A stalled test (issue #145): in flight past its threshold, named.</summary>
public record StallResult(string Uid, string DisplayName, long InFlightMs, int? Lane, DateTimeOffset At);

/// <summary>The supervisor's latest progress heartbeat (issue #148); see RunProgressProjection.</summary>
public record RunProgressResult(
    long ElapsedMs,
    int Completed,
    int Total,
    int InFlight,
    string? LongestRunningUid,
    string? LongestRunningDisplayName,
    long? LongestRunningMs,
    long? PeakWorkerRssBytes,
    DateTimeOffset At,
    // The verdict split (bobcat#767); null from a publisher that predates it.
    int? Passed = null,
    int? Failed = null,
    int? Retried = null,
    int? WorkersBusy = null);

/// <summary>
/// A dead worker. <c>Lane</c> is null for a one-test isolated or recycled process; <c>Fault</c> is
/// the sentence the supervisor's own report collects, so report and viewer agree.
/// </summary>
public record WorkerFaultResult(int? Lane, string Fault, int? ExitCode, string? StandardError, DateTimeOffset At);

/// <summary>
/// One scenario as the registry currently sees it. <c>Attempt</c> is the attempt running or
/// last run (1-based); <c>Attempts</c> is the total from the terminal event, corrected upward
/// by what the monitor watched start. <c>Outcome</c> mirrors RunOutcome and is null while
/// running — a <c>PassOnRetry</c> is never collapsed into a clean pass here either.
/// </summary>
public record ScenarioResult(
    string Uid,
    string Feature,
    string Scenario,
    string? Outcome,
    int Attempt,
    int? Attempts,
    long? DurationMs,
    string? ErrorMessage,
    string[] RetryReasons,
    StepResult[] Steps)
{
    /// <summary>
    /// The run evidence (issue #107): CLR types the scenario observably touched — commands
    /// dispatched, events emitted, aggregates arranged, messages sent, read models loaded — in
    /// first-touch order. <c>FullName</c> joins against a design-time
    /// <c>SpecificationDescriptor.ResolvedTypes</c>; <c>Uid</c> is the identity both sides key
    /// on. Empty when the publisher recorded nothing. Additive.
    /// </summary>
    public Contracts.TouchedType[] TouchedTypes { get; init; } = [];

    /// <summary>When the scenario finished — evidence is observed, and this is its stamp. Additive.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>
    /// What the scenario DECLARED it does, in order (issue #304): the marker comments of a test,
    /// known at compile time and announced before it ran. Carries no verdict and never gains one —
    /// <see cref="StepResult.DeclaredStepNumber"/> is how a step says which sentence it ran under.
    /// Empty for every other authoring style. Additive.
    /// </summary>
    public Contracts.DeclaredStepInfo[] DeclaredSteps { get; init; } = [];

    /// <summary>
    /// Every step the scenario was GOING to take, in source order (stoat#59) — a projected test's
    /// compile-time plan. <see cref="StepResult.PlannedStepNumber"/> says which one a step came
    /// from; a planned step nothing points at was never reached. Empty with no plan. Additive.
    /// </summary>
    public Contracts.PlannedStepInfo[] PlannedSteps { get; init; } = [];

    /// <summary>
    /// The worker framework's own word for the verdict — Passed / Failed / Error / Skipped /
    /// Timeout / Cancelled — for a test the supervisor forwarded rather than a Bobcat worker
    /// published (issue #195). Null for a Bobcat scenario, whose vocabulary is
    /// <see cref="Outcome"/>'s. Additive.
    /// </summary>
    public string? State { get; init; }

    /// <summary>
    /// The failure's stack trace for a forwarded test (bobcat#825), as the publisher capped it
    /// (a "… (truncated)" last line says when). Its message is in <see cref="ErrorMessage"/>, the
    /// same slot a Bobcat scenario's takes. Null for a Bobcat scenario, whose exceptions ride its
    /// steps, and on a pass. Additive.
    /// </summary>
    public string? StackTrace { get; init; }

    /// <summary>
    /// The method's spec identity when this scenario is one row of a data-driven specification
    /// (bobcat#569, #878); <c>Uid</c> is then the row's. Null for a scenario that is not a row. Additive.
    /// </summary>
    public string? ParentSpecId { get; init; }

    /// <summary>
    /// <c>Acceptance</c> for an Acceptance spec (bobcat#545, #878), null for the default, Regression.
    /// Additive.
    /// </summary>
    public string? Lifecycle { get; init; }
}

public record StepResult(string StepId, string Kind, string Text, string Status, long? DurationMs, string? ErrorMessage)
{
    /// <summary>
    /// 1-based index into <see cref="ScenarioResult.DeclaredSteps"/> of the marker comment this
    /// step ran inside (issue #304). Null for a step under no declared region — which is every
    /// step of every authoring style but marker comments. Additive.
    /// </summary>
    public int? DeclaredStepNumber { get; init; }

    /// <summary>1-based index into <see cref="ScenarioResult.PlannedSteps"/> (stoat#59). Additive.</summary>
    public int? PlannedStepNumber { get; init; }

    /// <summary>Where the input values sit in <see cref="Text"/> (stoat#59). Additive.</summary>
    public Contracts.StepValueSpan[] Values { get; init; } = [];

    /// <summary>The named expected/actual comparisons, each judged on its own (stoat#58). Additive.</summary>
    public Contracts.StepCell[] Cells { get; init; } = [];

    /// <summary>Column order when the cells form a table (stoat#58). Additive.</summary>
    public string[] Columns { get; init; } = [];

    /// <summary>What the step logged, in order (stoat#58). Additive.</summary>
    public string[] Logs { get; init; } = [];

    /// <summary>Named diagnostics the step attached (stoat#58). Additive.</summary>
    public IReadOnlyDictionary<string, string> Diagnostics { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The exception the step ended in (stoat#60); null for a pass and for an assertion that merely
    /// disagreed, which threw nothing. Additive.
    /// </summary>
    public Runs.StepException? Exception { get; init; }
}

/// <summary>
/// What a bulk eject took (issue #197). The ids are returned, not just the count, so a caller
/// drops exactly those cards instead of guessing which of its own the server agreed with — a
/// live run the filter matched is deliberately not among them.
/// </summary>
public record EjectedRuns(int Count, Guid[] RunIds);

/// <summary>
/// What the board keeps (bobcat#786): the latest <see cref="Runs"/> finished runs of each suite and
/// the archive for <see cref="Days"/> days, as this console is configured (<c>BOBCAT_MONITOR_RETENTION_RUNS</c>
/// / <c>BOBCAT_MONITOR_RETENTION_DAYS</c>). Zero means that bound is off. The page states it, so a
/// person reading a suite's five cards knows the sixth was evicted, not lost.
/// </summary>
public record RetentionPolicy(int Runs, double Days);

public static class RunEndpoints
{
    /// <summary>The retention this console runs with (bobcat#786), for the board to state.</summary>
    [WolverineGet("/api/retention")]
    public static RetentionPolicy Retention(MonitorRunRegistry registry)
        => new(Math.Max(0, registry.RetainedRuns), Math.Max(0, registry.Retention.TotalDays));

    /// <summary>
    /// Every known run, newest first. <paramref name="tag"/> filters to runs launched with a
    /// matching <c>BOBCAT_RUN_TAG</c> — the correlation hook for an external tool that wants
    /// its own runs and not the whole box's.
    /// </summary>
    /// <remarks>
    /// Kept with this exact signature for a host compiled against an earlier Bobcat.Ui; the endpoint
    /// is the overload below, which adds the session filter (bobcat#881).
    /// </remarks>
    public static RunSummary[] All(MonitorRunRegistry registry, string? tag)
        => All(registry, tag, session: null);

    /// <summary>
    /// Every known run, newest first. <paramref name="tag"/> filters to runs launched with a
    /// matching <c>BOBCAT_RUN_TAG</c>, and <paramref name="session"/> to runs started by that agent
    /// session (<c>BOBCAT_AGENT_SESSION</c>, else <c>CLAUDE_CODE_SESSION_ID</c>, bobcat#881) — the
    /// correlation hooks for an external tool that wants its own runs and not the whole box's. Both
    /// match exactly; given together, a run must match both.
    /// </summary>
    [WolverineGet("/api/runs")]
    public static RunSummary[] All(MonitorRunRegistry registry, string? tag = null, string? session = null)
        => registry.ReadAll(all => all
            .Where(r => tag is null || r.Tag == tag)
            .Where(r => session is null || r.Session == session)
            .OrderByDescending(r => r.StartedAt ?? DateTimeOffset.MinValue)
            .Select(summarize)
            .ToArray());

    /// <summary>
    /// Where a run is (bobcat#646): on the board, ejected with its archive kept, or unknown. A page
    /// open on a run the board evicted asks this, and says so, rather than reading as a run that never
    /// was. Always 200: every answer is an answer.
    /// </summary>
    [WolverineGet("/api/runs/{runId}/whereabouts")]
    public static RunWhereabouts Whereabouts(Guid runId, MonitorRunRegistry registry) => registry.WhereIs(runId);

    /// <summary>
    /// One run with its per-scenario results, or 404 once it has been ejected. Read under the
    /// registry's gate like the exports are — a run mutates under live ingestion. A settled run's
    /// detail is folded from its archive (bobcat#886); a 404 with an <c>error</c> says when that archive is gone.
    /// </summary>
    [WolverineGet("/api/runs/{runId}")]
    public static IResult Find(Guid runId, MonitorRunRegistry registry)
    {
        var read = registry.ReadDetail(runId, run => new RunDetail(
            summarize(run),
            run.DetailScenarios
                .OrderBy(s => s.Feature).ThenBy(s => s.Scenario)
                .Select(s => new ScenarioResult(
                    s.Uid, s.Feature, s.Scenario, s.Outcome, s.Attempt, s.Attempts, s.DurationMs,
                    s.ErrorMessage,
                    s.RetryReasons.ToArray(),
                    s.Steps
                        .Select(step => new StepResult(
                            step.StepId, step.Kind, step.Text, step.Status, step.DurationMs, step.ErrorMessage)
                        {
                            DeclaredStepNumber = step.DeclaredStepNumber,
                            PlannedStepNumber = step.PlannedStepNumber,
                            Values = step.Values.ToArray(),
                            Cells = step.Cells.ToArray(),
                            Columns = step.Columns.ToArray(),
                            Logs = step.Logs.ToArray(),
                            Diagnostics = step.Diagnostics,
                            Exception = step.Exception
                        })
                        .ToArray())
                {
                    TouchedTypes = s.TouchedTypes.ToArray(),
                    FinishedAt = s.FinishedAt,
                    State = s.State,
                    StackTrace = s.StackTrace,
                    ParentSpecId = s.ParentSpecId,
                    Lifecycle = s.Lifecycle,
                    DeclaredSteps = s.DeclaredSteps.ToArray(),
                    PlannedSteps = s.PlannedSteps.ToArray()
                })
                .ToArray())
        {
            Lanes = run.Lanes
                .Select(l => new LaneResult(
                    l.Lane, l.Status, l.Passes, l.Uids.ToArray(),
                    run.RunningIn(l).Select(s => s.Uid).ToArray(),
                    l.StartedAt, l.FinishedAt, l.Outcomes) { ProcessId = l.ProcessId })
                .ToArray(),
            Recycles = run.Recycles.Select(r => new RecycleResult(r.Resource, r.At)).ToArray(),
            WorkerFaults = run.WorkerFaults
                .Select(f => new WorkerFaultResult(f.Lane, f.Fault, f.ExitCode, f.StandardError, f.At))
                .ToArray(),
            Stalls = run.Stalls
                .Select(s => new StallResult(s.Uid, s.DisplayName, s.InFlightMs, s.Lane, s.At))
                .ToArray(),
            Progress = run.Progress is { } progress
                ? new RunProgressResult(
                    progress.ElapsedMs, progress.Completed, progress.Total, progress.InFlight,
                    progress.LongestRunningUid, progress.LongestRunningDisplayName,
                    progress.LongestRunningMs, progress.PeakWorkerRssBytes, progress.At,
                    progress.Passed, progress.Failed, progress.Retried, progress.WorkersBusy)
                : null
        });

        return answer(read, detail => Results.Ok(detail));
    }

    /// <summary>A detail read as a response (bobcat#886): no such run is a bare 404, a lost archive a 404 that says so.</summary>
    private static IResult answer<T>(RunDetailRead<T> read, Func<T, IResult> found) => read.State switch
    {
        RunDetailState.Read => found(read.Value!),
        RunDetailState.NotOnBoard => Results.NotFound(),
        _ => Results.NotFound(new { error = read.Problem })
    };

    private static RunSummary summarize(RunProjection r)
        => new(
            r.RunId, r.Suite, r.Repository, r.Branch, r.Mode,
            r.Finished, r.Orphaned, r.ExitCode, r.Outcomes.Counts.Scenarios, r.StartedAt, r.FinishedAt)
        {
            Tag = r.Tag,
            RepositorySlug = r.RepositorySlug,
            Session = r.Session,
            Command = r.Command,
            TotalScenarios = r.TotalScenarios,
            // From the run's outcomes, never its scenarios: a settled run keeps only those (bobcat#886)
            ScenariosFinished = r.Outcomes.Counts.Finished,
            Passed = r.Passed,
            Failed = r.Failed,
            PassedOnRetry = r.PassedOnRetry,
            Indeterminate = r.Indeterminate,
            Skipped = r.Skipped,
            AcceptanceFailing = r.AcceptanceFailing,
            DroppedEvents = r.DroppedEvents,
            LastEventAt = r.LastEventAt == default ? null : r.LastEventAt
        };

    /// <summary>
    /// The eject download: ctrf (primary), junit (CI compatibility floor), or ndjson (the raw
    /// archived event stream, replayable). Exporting a still-running run is allowed — the
    /// formats mark unfinished scenarios pending/skipped rather than guessing.
    /// </summary>
    [WolverineGet("/api/runs/{runId}/export")]
    public static IResult Export(Guid runId, string? format, MonitorRunRegistry registry)
    {
        var run = registry.Find(runId);

        switch (format?.ToLowerInvariant())
        {
            case "ndjson":
            {
                var archive = registry.ReadArchive(runId);
                return archive == null
                    ? Results.NotFound()
                    : Results.File(archive, "application/x-ndjson", $"{fileStem(run, runId)}.ndjson");
            }

            case "junit":
            {
                // Rendered under the registry's gate — the projection mutates during live
                // ingestion, and a torn scenario enumeration must not corrupt an export.
                // A settled run's detail comes from its archive (bobcat#886).
                return answer(registry.ReadDetail(runId, JUnitExport.Render),
                    xml => file(xml, "application/xml", $"{fileStem(run, runId)}.junit.xml"));
            }

            case null or "ctrf":
            {
                return answer(registry.ReadDetail(runId, CtrfExport.Render),
                    json => file(json, "application/json", $"{fileStem(run, runId)}.ctrf.json"));
            }

            default:
                return Results.BadRequest($"unknown format '{format}' — expected ctrf, junit, or ndjson");
        }
    }

    /// <summary>Eject from the dashboard/registry. The NDJSON archive stays on disk.</summary>
    /// <remarks>
    /// [NotBody] matters: on a bodyless DELETE, Wolverine's binding otherwise assumes the first
    /// complex parameter IS the request body and 400s on the empty payload. GETs never hit this
    /// (no body to bind) and the ingest POST doesn't either (IngestBatch legitimately claims the
    /// body slot first) — found live when the UI's first real eject came back 400.
    /// </remarks>
    [WolverineDelete("/api/runs/{runId}")]
    public static IResult Eject(Guid runId, [NotBody] MonitorRunRegistry registry)
        => registry.Remove(runId) ? Results.NoContent() : Results.NotFound();

    /// <summary>
    /// Bulk eject (issue #197): clear the board in one action rather than one card at a time.
    /// With no parameters it takes every finished or orphaned run; <paramref name="olderThan"/>
    /// narrows to runs that started strictly before an instant — the run the user anchored on
    /// survives its own "older than this" — and <paramref name="exceptRunId"/>
    /// spares one — the three verbs a browser's tab menu already taught everyone (close all,
    /// close to the right, close others). Both narrow the same set, so they compose.
    /// <paramref name="repository"/> (a canonical <c>owner/name</c>, case-insensitive) or
    /// <paramref name="unattributed"/> (runs from a path no checkout resolved) narrow it to what a
    /// board filtered by repository is showing (stoat#83), and compose with the other two.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is eject, not delete: every archive moves to <c>ejected/</c> exactly as the per-run
    /// button does and stays on disk under the age policy. That is what makes a one-click "take
    /// all 43" a reasonable control to offer at all, and it is why the UI says so on the button.
    /// </para>
    /// <para>
    /// A live run is never taken, whatever the filter matched — see
    /// <c>MonitorRunRegistry.RemoveWhere</c>: its publisher recreates the entry with the next
    /// event, so ejecting it would buy a card that reappears and a count that lied.
    /// </para>
    /// <para>
    /// <c>[NotBody]</c> for the same hard-won reason the per-run delete carries it: on a
    /// bodyless DELETE, Wolverine's binding otherwise claims the first complex parameter as the
    /// request body and 400s on the empty payload.
    /// </para>
    /// </remarks>
    [WolverineDelete("/api/runs")]
    public static EjectedRuns EjectMany(
        [NotBody] MonitorRunRegistry registry,
        DateTimeOffset? olderThan = null,
        Guid? exceptRunId = null,
        string? repository = null,
        bool unattributed = false)
    {
        var ejected = registry.RemoveWhere(run =>
            run.RunId != exceptRunId &&
            (olderThan is not { } cutoff || (run.StartedAt ?? DateTimeOffset.MinValue) < cutoff) &&
            (string.IsNullOrWhiteSpace(repository) ||
             string.Equals(run.RepositorySlug, repository.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (!unattributed || run.RepositorySlug is null));

        return new EjectedRuns(ejected.Count, ejected.ToArray());
    }

    private static IResult file(string content, string contentType, string fileName)
        => Results.File(Encoding.UTF8.GetBytes(content), contentType, fileName);

    private static string fileStem(RunProjection? run, Guid runId)
    {
        var suite = run?.Suite ?? "run";
        var safe = new string(suite.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (safe.Length == 0) safe = "run";
        return $"{safe}-{runId.ToString()[..8]}";
    }
}
