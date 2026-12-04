namespace Bobcat.Ui.Runs;

/// <summary>
/// What every board-wide reader needs from a run, live or settled (bobcat#886): the counts, a compact outcome row per
/// specification, the failures with their messages, and the retried scenarios. A live run computes it from its folded
/// scenarios once per change; a settled run keeps only this and reads its full detail from its archive
/// (<see cref="MonitorRunRegistry.ReadDetailAsync{T}"/>). So a reader of <see cref="RunProjection.Outcomes"/> never
/// branches on the run's state, and settling changes nothing it sees.
/// </summary>
/// <param name="Counts">The visible scenarios counted by outcome, as a reader of <see cref="RunProjection.ResidentScenarios"/> would count them.</param>
/// <param name="Specifications">One row per scenario the worker published itself (a specification); forwarded tests are in
/// <paramref name="Counts"/>, <paramref name="Failures"/> and <paramref name="Retried"/> but have no row here.</param>
/// <param name="Failures">Every visible <c>Failed</c> or <c>Aborted</c> scenario, forwarded tests included, up to
/// <see cref="MaxFailures"/>, each message capped at <see cref="MaxMessageLength"/> characters.</param>
/// <param name="FailuresOmitted">Failures over the cap; read the run's detail for the rest.</param>
/// <param name="Retried">Every visible scenario that passed on retry or carries a retry reason.</param>
public sealed record RunOutcomes(
    RunCounts Counts,
    IReadOnlyList<ScenarioOutcome> Specifications,
    IReadOnlyList<ScenarioFailure> Failures,
    int FailuresOmitted,
    IReadOnlyList<RetriedScenario> Retried)
{
    /// <summary>The most failures one run's summary keeps.</summary>
    public const int MaxFailures = 500;

    /// <summary>The longest failure message a summary keeps, in characters.</summary>
    public const int MaxMessageLength = 1024;

    public static readonly RunOutcomes Empty = new(RunCounts.None, [], [], 0, []);

    /// <summary>Summarize the visible scenarios of a run, in the order <see cref="RunProjection.ResidentScenarios"/> holds them.</summary>
    public static RunOutcomes From(IReadOnlyCollection<ScenarioProjection> visible)
    {
        if (visible.Count == 0) return Empty;

        int finished = 0, running = 0, cleanPass = 0, passOnRetry = 0, failed = 0, aborted = 0, acceptanceFailing = 0,
            skipped = 0, retriedCount = 0;
        var specifications = new List<ScenarioOutcome>();
        var failures = new List<ScenarioFailure>();
        var omitted = 0;
        var retried = new List<RetriedScenario>();
        // One string per feature within a run, rather than one per scenario that names it
        var features = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var s in visible)
        {
            var outcome = Intern(s.Outcome);
            if (outcome is null) running++;
            else finished++;

            switch (outcome)
            {
                case "CleanPass": cleanPass++; break;
                case "PassOnRetry": passOnRetry++; break;
                case "Failed": failed++; break;
                case "Aborted": aborted++; break;
                case "AcceptanceFailing": acceptanceFailing++; break;
            }

            if (s.State == "Skipped") skipped++;
            if (s.Attempt > 1) retriedCount++;

            if (!features.TryGetValue(s.Feature, out var feature))
            {
                feature = s.Feature;
                features[feature] = feature;
            }

            if (s.WorkerPublished)
            {
                specifications.Add(new ScenarioOutcome(s.Uid, s.ParentSpecId, feature, Intern(s.Lifecycle), outcome, s.FinishedAt));
            }

            if (outcome is "Failed" or "Aborted")
            {
                if (failures.Count < MaxFailures)
                {
                    failures.Add(new ScenarioFailure(
                        s.Uid, s.Forwarded && !s.WorkerPublished && s.DisplayName is { } name ? name : s.Uid,
                        feature, s.ParentSpecId, outcome, Intern(s.State), cap(messageOf(s))));
                }
                else
                {
                    omitted++;
                }
            }

            if (outcome == "PassOnRetry" || s.RetryReasons.Count > 0)
            {
                retried.Add(new RetriedScenario(s.Uid, s.ParentSpecId, outcome, s.Attempts ?? s.Attempt, s.RetryReasons.ToArray()));
            }
        }

        return new RunOutcomes(
            new RunCounts(visible.Count, finished, running, cleanPass, passOnRetry, failed, aborted, acceptanceFailing, skipped, retriedCount),
            specifications, failures, omitted, retried);
    }

    /// <summary>The scenario's own message, else the first failing step's, which is what a gate card shows.</summary>
    private static string? messageOf(ScenarioProjection scenario)
        => scenario.ErrorMessage
           ?? scenario.Steps.FirstOrDefault(x => StepVerdict.IsFailed(x.Status) && x.ErrorMessage != null)?.ErrorMessage;

    private static string? cap(string? message)
        => message is { Length: > MaxMessageLength } ? message[..MaxMessageLength] : message;

    /// <summary>
    /// The closed vocabularies (outcomes, framework states, lifecycles) as one shared string each, rather than the copy
    /// every deserialized event allocates.
    /// </summary>
    internal static string? Intern(string? value) => value switch
    {
        null => null,
        "CleanPass" => "CleanPass",
        "PassOnRetry" => "PassOnRetry",
        "Failed" => "Failed",
        "Aborted" => "Aborted",
        "AcceptanceFailing" => "AcceptanceFailing",
        "Passed" => "Passed",
        "Skipped" => "Skipped",
        "Error" => "Error",
        "Timeout" => "Timeout",
        "Cancelled" => "Cancelled",
        "Acceptance" => "Acceptance",
        "Regression" => "Regression",
        _ => value
    };
}

/// <summary>
/// A run's visible scenarios counted by outcome (bobcat#886). <see cref="Scenarios"/> is what
/// <c>RunProjection.Scenarios.Count</c> was before 1.3 renamed it <c>ResidentScenarios</c> (bobcat#911), and <see cref="Finished"/> the scenarios with an outcome.
/// </summary>
/// <param name="Skipped">Forwarded tests whose framework said <c>Skipped</c>; they are in <see cref="CleanPass"/> too (<see cref="ForeignTestOutcome"/>).</param>
/// <param name="Retried">Scenarios whose current attempt is past the first.</param>
public sealed record RunCounts(
    int Scenarios,
    int Finished,
    int Running,
    int CleanPass,
    int PassOnRetry,
    int Failed,
    int Aborted,
    int AcceptanceFailing,
    int Skipped,
    int Retried)
{
    public static readonly RunCounts None = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>One specification's verdict in a run (bobcat#886): what a board-wide sweep folds.</summary>
/// <param name="Outcome">Null while it runs.</param>
public readonly record struct ScenarioOutcome(
    string Uid,
    string? ParentSpecId,
    string Feature,
    string? Lifecycle,
    string? Outcome,
    DateTimeOffset? FinishedAt);

/// <summary>A failed or aborted scenario with its message (bobcat#886): what a gate card shows without reading the run.</summary>
/// <param name="Name">The framework's display name for a forwarded test, else the uid.</param>
/// <param name="State">The framework's own word for a forwarded test (<c>Failed</c>, <c>Error</c>, …); null for a specification.</param>
/// <param name="Message">The scenario's message, else its first failing step's, capped at <see cref="RunOutcomes.MaxMessageLength"/>.</param>
public sealed record ScenarioFailure(
    string Uid,
    string Name,
    string Feature,
    string? ParentSpecId,
    string Outcome,
    string? State,
    string? Message);

/// <summary>A scenario that passed on retry or was retried (bobcat#886): what the flaky ledger reads.</summary>
/// <param name="Outcome">Null while it runs.</param>
/// <param name="Attempts">The terminal attempt count, else the attempt running now.</param>
public sealed record RetriedScenario(
    string Uid,
    string? ParentSpecId,
    string? Outcome,
    int Attempts,
    IReadOnlyList<string> Reasons);
