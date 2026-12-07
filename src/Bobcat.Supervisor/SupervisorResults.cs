using Bobcat.Resilience;
using Bobcat.Runtime;

namespace Bobcat.Supervisor;

/// <summary>Where an attempt was executed. Reported, because it is what the user asked for.</summary>
public enum AttemptPlacement
{
    /// <summary>Ran alongside other tests in a shared worker.</summary>
    Batched,

    /// <summary>Re-run in the same worker process as the previous attempt.</summary>
    SameProcess,

    /// <summary>Ran alone in a process of its own.</summary>
    IsolatedProcess,

    /// <summary>Ran alone in a fresh process, after the named resources were recycled.</summary>
    RecycledProcess
}

/// <summary>One attempt at one test, and what the supervisor decided afterwards.</summary>
public sealed record SupervisorAttempt(
    int AttemptNumber,
    WorkerOutcome Outcome,
    AttemptPlacement Placement,
    Disposition Disposition)
{
    /// <summary>Set when a disposition could not be acted on, with the reason.</summary>
    public string? Unsupported { get; init; }

    /// <summary>
    /// True when this attempt's outcome was manufactured by the supervisor's own stall kill
    /// (issue #173) — the stalled test's killed attempt, or a batch-mate's that died alongside
    /// it. A wedge is not a flake: attempts marked this way never make a test "passed on
    /// retry" and never put it in <see cref="SupervisorResults.Quarantine"/>, because
    /// conflating the two corrupts the flakiness ledger in both directions.
    /// </summary>
    public bool StallInduced { get; init; }

    /// <summary>
    /// True when this attempt's outcome was manufactured by the supervisor killing its worker to
    /// heal a degraded track (bobcat#824) — the test that was in flight, or a batch-mate the dying
    /// lane never reached. A sibling of <see cref="StallInduced"/> rather than a reuse of it,
    /// because the report says which the supervisor did; the flakiness rule is the same: the
    /// service was the problem, so such an attempt never makes a test "passed on retry" and never
    /// puts it in <see cref="SupervisorResults.Quarantine"/>.
    /// </summary>
    public bool HealInduced { get; init; }

    /// <summary>The supervisor's own act, whichever: a stall kill or a heal.</summary>
    public bool InducedBySupervisor => StallInduced || HealInduced;

    public bool Succeeded => Outcome.Succeeded;
}

/// <summary>Everything the run learned about one test.</summary>
public sealed class TestReport
{
    public required string Uid { get; init; }
    public required string DisplayName { get; init; }
    public required IReadOnlyList<SupervisorAttempt> Attempts { get; init; }

    public SupervisorAttempt Final => Attempts[^1];
    public int AttemptCount => Attempts.Count;
    public bool WasRetried => Attempts.Count > 1;

    /// <summary>
    /// True when some attempt beyond the first was caused by the test's own failure, as opposed
    /// to every extra attempt being the supervisor killing a stalled worker out from under it
    /// (issue #173). This — not the structural <see cref="WasRetried"/> — is what the flakiness
    /// surfaces key off: a test whose only "retry" was a stall kill told us nothing about its
    /// reliability.
    /// </summary>
    public bool WasRetriedForFailure
        => Attempts.Count > 1 && Attempts.Take(Attempts.Count - 1).Any(a => !a.InducedBySupervisor);

    /// <summary>
    /// The honest three-way status. A test that needed retries reports
    /// <see cref="RunOutcome.PassOnRetry"/> and is never counted as a clean pass — collapsing
    /// the two is how a retry feature turns into a way to launder red into green. The one
    /// exception runs the other way: a pass whose only earlier attempt was stall-induced is a
    /// clean pass, because the test passed the only time it actually ran — the stall story is
    /// told by <see cref="SupervisorResults.StalledTests"/> and
    /// <see cref="SupervisorResults.StallKills"/>, not by the flaky ledger.
    /// </summary>
    public RunOutcome Outcome
    {
        get
        {
            if (Attempts.Any(a => a.Disposition.Kind == DispositionKind.AbortRun)) return RunOutcome.Aborted;
            if (!Final.Succeeded) return RunOutcome.Failed;
            if (IsSkipped) return RunOutcome.Skipped;
            return WasRetriedForFailure ? RunOutcome.PassOnRetry : RunOutcome.CleanPass;
        }
    }

    /// <summary>
    /// True when the framework skipped the test on its final attempt (bobcat#655). A skip is
    /// <see cref="WorkerOutcome.Succeeded"/> to the policy, so it is never retried, but it is
    /// reported as its own count: nobody ran it, so it is not a pass.
    /// </summary>
    public bool IsSkipped => Final.Outcome.State == WorkerTestState.Skipped;

    /// <summary>True when the run never established what this test does — a worker died.</summary>
    public bool IsIndeterminate => Final.Outcome.State == WorkerTestState.Indeterminate;

    /// <summary>
    /// True when some attempt reported several rows under this one uid — a theory the framework
    /// could not split into tests (bobcat#649). Its verdict is the worst row's, and the fix is in
    /// the suite: the theory's data has to be serializable.
    /// </summary>
    public bool IsCollapsed => Attempts.Any(a => a.Outcome.IsCollapsed);

    public IEnumerable<string> UnsupportedDispositions
        => Attempts.Where(a => a.Unsupported is not null).Select(a => a.Unsupported!);
}

/// <summary>The whole run.</summary>
/// <summary>
/// A worker the supervisor killed to clear a stalled test (issue #173): who stalled, how far
/// past the threshold it was, and which process died for it.
/// </summary>
/// <param name="Lane">The lane whose worker was killed; null when the process ran one test alone.</param>
public sealed record StallKill(
    string Uid, string DisplayName, TimeSpan InFlight, int? Lane, int? ProcessId);

public sealed class SupervisorResults
{
    public required IReadOnlyList<TestReport> Tests { get; init; }

    /// <summary>Set when a policy aborted the run, or the environment made it impossible.</summary>
    public string? AbortReason { get; init; }

    /// <summary>
    /// True when this view came from <see cref="Supervisor.Snapshot"/> — "the run so far",
    /// not the run's verdict (issue #150). A ledger writer consuming a cancelled run's
    /// snapshot labels it with this rather than passing it off as a finished run; tests the
    /// run never got a verdict for appear as <see cref="WorkerTestState.Indeterminate"/>.
    /// </summary>
    public bool IsPartial { get; init; }

    /// <summary>Worker processes launched. Surfaced because isolation is not free.</summary>
    public int WorkersLaunched { get; init; }

    /// <summary>
    /// Wall clock for the whole run, preflight and discovery included. Stamped by the supervisor
    /// itself, so it is the one number that accounts for everything the run did rather than just
    /// the part inside a test.
    /// </summary>
    public TimeSpan Duration { get; internal set; }

    /// <summary>
    /// Total time spent launching worker processes — the harness's own cost, made visible.
    /// </summary>
    /// <remarks>
    /// A sum across launches, not a wall-clock span: lanes launch concurrently, so on a parallel
    /// run this exceeds the wall clock the launches actually occupied. It is the right number for
    /// "what does a process cost us", which is what decides whether more isolation is affordable.
    /// </remarks>
    public TimeSpan WorkerLaunchTime { get; internal set; }

    /// <summary>
    /// Time workers spent inside a run request, summed across workers (bobcat#664) — the
    /// denominator that separates the supervisor's lanes running side by side from a test
    /// framework's own parallelism inside one worker. Zero when nothing measured it.
    /// </summary>
    public TimeSpan WorkerBusyTime { get; internal set; }

    /// <summary>How many lanes the run's first pass planned; zero when nothing was batched (bobcat#664).</summary>
    public int Lanes { get; internal set; }

    /// <summary>
    /// Every worker death, with its exit code and last standard error. Without these,
    /// <see cref="Indeterminate"/> tells a user that something went wrong but nothing about what.
    /// </summary>
    public IReadOnlyList<string> WorkerFaults { get; init; } = [];

    /// <summary>
    /// Resources recycled during the run, in order. Reported because throwing a broker away and
    /// standing a new one up is expensive, and a suite that does it constantly is telling you
    /// something.
    /// </summary>
    public IReadOnlyList<string> Recyclings { get; init; } = [];

    /// <summary>
    /// Tests reported as stalled during the run (issue #145) — in flight past their threshold,
    /// in detection order, once per attempt. Always empty unless
    /// <c>Supervisor.StallThreshold</c> or <c>StallThresholdFor</c> was configured. A stalled
    /// test that eventually finished still appears here: it exceeded the budget its author or
    /// operator set, and a green run is exactly where that fact would otherwise go unnoticed.
    /// </summary>
    public IReadOnlyList<StalledTest> StalledTests { get; init; } = [];

    /// <summary>
    /// Workers the supervisor killed to clear a stalled test (issue #173), in kill order. Empty
    /// unless <see cref="Supervisor.StallAction"/> is <see cref="StallAction.KillAndRetry"/> and
    /// a stall actually fired. Survives into the report even on a green run — a run that only
    /// stayed green because a wedged worker was shot is a fact the summary must not hide.
    /// </summary>
    public IReadOnlyList<StallKill> StallKills { get; init; } = [];

    /// <summary>
    /// Every heal of a track's service during the run (bobcat#824), in heal order, each with the
    /// pace before and after. Empty unless <see cref="Supervisor.OnDegraded"/> was set and the run
    /// degraded. Survives into the report on a green run — a run that only stayed green because
    /// its database was recreated halfway through is a fact the summary must not hide.
    /// </summary>
    public IReadOnlyList<TrackHeal> TrackHeals { get; init; } = [];

    /// <summary>
    /// Every time the run was read as degraded (bobcat#824) — a window of slow tests, or a stall
    /// — in detection order, healed or not. Empty for a run with no
    /// <see cref="Supervisor.KnownTestDurations"/> and no stall threshold: nothing could read it.
    /// </summary>
    public IReadOnlyList<RunDegradation> Degradations { get; init; } = [];

    /// <summary>
    /// Each sampled worker's memory story (issue #149) — first, peak and last resident set.
    /// Empty unless <c>Supervisor.ResourceSampleInterval</c> was configured; a worker that
    /// could not be measured contributes nothing rather than zeroes.
    /// </summary>
    public IReadOnlyList<WorkerMemory> WorkerMemory { get; init; } = [];

    /// <summary>
    /// Each extra sampling target's memory story (bobcat#702) — the database container beside
    /// the workers, from <c>Supervisor.AddMemorySampleTarget</c>. Every configured target is
    /// here once sampling ran, with null figures where it could not be measured.
    /// </summary>
    public IReadOnlyList<TargetMemory> TargetMemory { get; init; } = [];

    /// <summary>
    /// The RSS delta across each measured attempt (issue #149), null where overlapping tests
    /// made the delta unattributable. <see cref="RunResources.For"/> is the reporting view.
    /// </summary>
    public IReadOnlyList<TestMemory> TestMemory { get; init; } = [];

    /// <summary>
    /// How many planned tests <see cref="Supervisor.KnownTestDurations"/> matched (bobcat#663).
    /// Null when no durations were supplied; zero matches means the lanes were balanced by test
    /// count, whatever the caller intended.
    /// </summary>
    public DurationCoverage? DurationCoverage { get; init; }

    /// <summary>The order the class partitions ran in (bobcat#578): <see cref="Supervisor.Order"/>.</summary>
    public RunOrder Order { get; init; }

    /// <summary>
    /// The seed a random <see cref="Order"/> ran with — given, or minted by the run — so the same
    /// order can be run again. Null for a declared order.
    /// </summary>
    public int? Seed { get; init; }

    /// <summary>
    /// The leg this run was when it was one shard of a suite split across machines (bobcat#576,
    /// <see cref="Supervisor.Shard"/>): its classes and tests beside the whole run's. Null when the
    /// run was not sharded.
    /// </summary>
    public ShardLeg? ShardLeg { get; init; }

    /// <summary>
    /// How the class partitions reached the lanes (bobcat#577): <see cref="Supervisor.Distribution"/>.
    /// Under <c>Lazy</c>, <see cref="LanePlan"/> is what each lane actually pulled, not a plan.
    /// </summary>
    public Distribution Distribution { get; init; }

    /// <summary>
    /// The per-test durations the lanes were balanced on — <see cref="Supervisor.KnownTestDurations"/>
    /// as it stood when the run began (bobcat#705). Null when none were supplied. Kept so
    /// <see cref="RunTiming"/> can say how fast this runner was against the same tests' history.
    /// </summary>
    public IReadOnlyDictionary<string, TimeSpan>? KnownTestDurations { get; init; }

    /// <summary>
    /// The first pass's lane plan, as <see cref="WorkPlan"/> built it (bobcat#705): each lane's
    /// tests and what the planner expected it to cost. Empty when nothing was batched.
    /// </summary>
    public IReadOnlyList<WorkLane> LanePlan { get; init; } = [];

    /// <summary>
    /// How long each first-pass lane's worker spent running its share, keyed by lane index
    /// (bobcat#705) — the realised side of <see cref="LanePlan"/>. Launch time is not included;
    /// retries are not included. A lane missing here was never timed.
    /// </summary>
    public IReadOnlyDictionary<int, TimeSpan> LaneElapsed { get; init; } = new Dictionary<int, TimeSpan>();

    public IReadOnlyList<TestReport> CleanPasses
        => Tests.Where(t => t.Outcome == RunOutcome.CleanPass).ToList();

    /// <summary>
    /// Tests the framework skipped (bobcat#655) — counted on their own, never as passes and never
    /// as failures, so a run that skipped work cannot read as more green than it is. A skip does
    /// not change <see cref="ExitCode"/>.
    /// </summary>
    public IReadOnlyList<TestReport> Skipped
        => Tests.Where(t => t.Outcome == RunOutcome.Skipped).ToList();

    /// <summary>The run's flakiness ledger — reported separately from clean passes, always.</summary>
    public IReadOnlyList<TestReport> PassedOnRetry
        => Tests.Where(t => t.Outcome == RunOutcome.PassOnRetry).ToList();

    public IReadOnlyList<TestReport> Failed
        => Tests.Where(t => t.Outcome is RunOutcome.Failed or RunOutcome.Aborted).ToList();

    /// <summary>Tests whose result was never established. Never silently counted as passing.</summary>
    public IReadOnlyList<TestReport> Indeterminate
        => Tests.Where(t => t.IsIndeterminate).ToList();

    /// <summary>
    /// Tests whose worker reported several rows under one uid (bobcat#649). Each is judged by its
    /// worst row, so a collapse can never turn a failure into a pass, and each is reported,
    /// because the count is short of what a direct run sees and the cause is in the suite.
    /// </summary>
    public IReadOnlyList<TestReport> Collapsed => Tests.Where(t => t.IsCollapsed).ToList();

    /// <summary>
    /// Copied from <see cref="Supervisor.FailOnCollapsed"/>: when true, any
    /// <see cref="Collapsed"/> theory fails the run, even one whose every row passed (bobcat#752).
    /// </summary>
    public bool FailOnCollapsed { get; init; }

    /// <summary>
    /// Why the run failed over its collapsed theories, with the fix — null unless
    /// <see cref="FailOnCollapsed"/> is set and something collapsed. Each theory and its rows are
    /// listed under <see cref="Collapsed"/>.
    /// </summary>
    public string? CollapsedFailure
    {
        get
        {
            if (!FailOnCollapsed) return null;

            var collapsed = Collapsed;
            if (collapsed.Count == 0) return null;

            return $"{collapsed.Count} collapsed theory(ies) ({string.Join(", ", collapsed.Select(t => t.DisplayName))}) " +
                   "reported several rows under one test id, so their rows can't be selected, retried or timed " +
                   "individually. FailOnCollapsed is set, so the run fails. Make the theory data serializable, " +
                   "or pass a row key and look the value up inside the test.";
        }
    }

    public int RetriesPerformed => Tests.Sum(t => t.AttemptCount - 1);

    /// <summary>
    /// Tests that needed more than one attempt, whether or not they eventually passed — the set
    /// worth quarantining.
    /// </summary>
    /// <remarks>
    /// Membership is "was retried", not "eventually failed", on purpose. A test that passes on
    /// the third attempt every run is unreliable, and a green build is exactly the situation in
    /// which that fact would otherwise go unnoticed. "Flaky under broker contention" is also
    /// precisely the behavioural insight the AI outbox wants. Retried <em>for its own
    /// failure</em>, though — a test whose worker the supervisor killed over a stall (its own
    /// or a batch-mate's, issue #173) said nothing about its reliability, so stall-induced
    /// attempts do not put it here; those live on <see cref="StallKills"/>.
    /// </remarks>
    public IReadOnlyList<TestReport> Quarantine => Tests.Where(t => t.WasRetriedForFailure).ToList();

    public IReadOnlyList<string> UnsupportedDispositions
        => Tests.SelectMany(t => t.UnsupportedDispositions).Distinct().ToList();

    /// <summary>
    /// 0 = pass, 1 = failures (or a collapsed theory under <see cref="FailOnCollapsed"/>),
    /// 2 = the run was aborted or a result is unknown.
    /// </summary>
    /// <remarks>
    /// Indeterminate maps to 2 rather than 1 on purpose: "some tests failed" and "we do not know
    /// what happened" are different operational situations, and the second one should not be
    /// mistaken for an ordinary red build.
    /// </remarks>
    public int ExitCode
    {
        get
        {
            if (AbortReason is not null || Tests.Any(t => t.Outcome == RunOutcome.Aborted)) return 2;
            if (Indeterminate.Count > 0) return 2;
            return Failed.Count > 0 || CollapsedFailure is not null ? 1 : 0;
        }
    }

    /// <summary>A short, honest summary line.</summary>
    public string Summarize()
    {
        var partial = IsPartial
            ? $"PARTIAL — the run was still in flight when this view was taken{Environment.NewLine}"
            : "";

        var parts = new List<string> { $"{CleanPasses.Count} passed" };

        if (PassedOnRetry.Count > 0) parts.Add($"{PassedOnRetry.Count} passed on retry");
        if (Failed.Count > 0) parts.Add($"{Failed.Count} failed");
        if (Indeterminate.Count > 0) parts.Add($"{Indeterminate.Count} indeterminate");
        if (Skipped.Count > 0) parts.Add($"{Skipped.Count} skipped");
        if (StallKills.Count > 0) parts.Add($"{StallKills.Count} stall kill(s)");
        if (TrackHeals.Count > 0) parts.Add($"{TrackHeals.Count} track heal(s)");
        if (Collapsed.Count > 0) parts.Add($"{Collapsed.Count} collapsed theory(ies)");

        var summary = string.Join(", ", parts);
        summary = $"{partial}{summary} ({RetriesPerformed} retries, {WorkersLaunched} worker processes)";

        // An indeterminate count with no explanation is not a report. Lead with the reason.
        if (Recyclings.Count > 0)
        {
            summary += $"{Environment.NewLine}Recycled: {string.Join(", ", Recyclings)}";
        }

        if (WorkerFaults.Count > 0)
        {
            summary += $"{Environment.NewLine}Worker faults:{Environment.NewLine}  " +
                       string.Join($"{Environment.NewLine}  ", WorkerFaults);
        }

        return summary;
    }
}

/// <summary>
/// Carries a worker's failure into the policy layer. The wire has no exception type, so this is
/// reconstructed and best-effort — see <see cref="MtpWorkerClient"/>.
/// </summary>
/// <remarks>
/// Links to its page in the error reference through <see cref="Exception.HelpLink"/> only (bobcat#931). Its message is
/// the worker's own failure text, which a failure policy may match on, so it carries no <c>See</c> line.
/// </remarks>
public sealed class WorkerFailureException : Exception
{
    public WorkerFailureException(string? type, string message) : base(message)
    {
        ReportedType = type;
        HelpLink = BobcatErrorReference.For("worker-failure-exception");
    }

    /// <summary>The exception type name, when the worker's framework happened to include one.</summary>
    public string? ReportedType { get; }
}
