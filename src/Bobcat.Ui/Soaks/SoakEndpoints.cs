using Bobcat.Ui.Runs;
using Wolverine.Http;

namespace Bobcat.Ui.Soaks;

/// <summary>
/// What one soak found (bobcat#1029), as <c>bobcat soak</c> posts it. The receiver's copy of the publisher's
/// <c>SoakPublication</c>: the shape on the wire is the contract, as it is for the monitor events.
/// </summary>
public record SoakPublished(
    string SoakId,
    DateTimeOffset StartedAt,
    string? Suite,
    string? Repository,
    string? Branch,
    string? Commit,
    IReadOnlyList<SoakedTest> Tests);

/// <summary>One test's soak: how often it failed, how sure that is, from what, and where its captures are.</summary>
/// <param name="Identity">The specification identity, which a run's scenarios carry; null for a test with none.</param>
public record SoakedTest(
    string Key,
    string DisplayName,
    string? Identity,
    string Mode,
    int Workers,
    int Runs,
    int Failed,
    double RangeLow,
    double RangeHigh,
    IReadOnlyList<SoakedCause> Causes,
    IReadOnlyList<SoakedCapture>? Captures = null);

public record SoakedCause(string? Type, string Shape, int Count);

public record SoakedCapture(int Repetition, string Source, string Path, string? Error = null);

/// <summary>
/// The soaks a console has been sent, newest first, kept while it runs. A soak is never a run: nothing here
/// reaches the run registry, its histories, durations or verdict counts.
/// </summary>
public sealed class SoakRegistry
{
    /// <summary>How many soaks are kept; the oldest go first.</summary>
    public const int Kept = 200;

    private readonly Lock _gate = new();
    private readonly List<SoakPublished> _soaks = [];

    /// <summary>Record a soak; a second post of the same soak replaces the first.</summary>
    public void Record(SoakPublished soak)
    {
        lock (_gate)
        {
            _soaks.RemoveAll(x => x.SoakId == soak.SoakId);
            _soaks.Add(soak);
            _soaks.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));
            if (_soaks.Count > Kept) _soaks.RemoveRange(Kept, _soaks.Count - Kept);
        }
    }

    /// <summary>Every soak kept, newest first.</summary>
    public IReadOnlyList<SoakPublished> All()
    {
        lock (_gate) return [.. _soaks];
    }
}

/// <summary>One test's line on the flakiness page: its retry history across the runs the console holds, and its newest soak.</summary>
/// <param name="Uid">The specification identity, or the soak's key for a test that has none.</param>
public sealed record FlakinessLine(
    string Uid,
    string DisplayName,
    string? Suite,
    int RetriedRuns,
    int FailedAfterRetry,
    string? LastRetryReason,
    IReadOnlyList<Guid> Runs,
    FlakinessSoak? LatestSoak);

/// <summary>A test's newest soak, with the soak's own facts beside it.</summary>
public sealed record FlakinessSoak(string SoakId, DateTimeOffset StartedAt, string? Commit, SoakedTest Test);

public static class SoakEndpoints
{
    /// <summary>
    /// <c>bobcat soak</c> says what a soak found (bobcat#1029). Not on the ingest stream, because a soak is no run;
    /// a console that does not serve this answers 404, and the publisher shrugs.
    /// </summary>
    [WolverinePost("/api/soaks")]
    public static IResult Report(SoakPublished soak, SoakRegistry soaks)
    {
        if (string.IsNullOrWhiteSpace(soak.SoakId) || soak.Tests is null)
        {
            return Results.BadRequest(new { errors = new[] { "a soak names its id and the tests it soaked" } });
        }

        soaks.Record(soak);
        return Results.Accepted();
    }

    /// <summary>Every soak this console has been sent, newest first.</summary>
    [WolverineGet("/api/soaks")]
    public static IReadOnlyList<SoakPublished> All(SoakRegistry soaks) => soaks.All();

    /// <summary>
    /// Each test's retry history and newest soak, side by side (bobcat#1029): the tests that were retried in a
    /// run this console holds, and the tests that were soaked, joined on the specification identity.
    /// </summary>
    [WolverineGet("/api/flakiness")]
    public static IReadOnlyList<FlakinessLine> Flakiness(MonitorRunRegistry registry, SoakRegistry soaks)
        => Lines(registry.ReadAll(runs => runs
            .SelectMany(r => r.Outcomes.Retried.Select(s => (Run: r.RunId, r.Suite, Started: r.StartedAt, Scenario: s)))
            .ToList()), soaks.All());

    internal static IReadOnlyList<FlakinessLine> Lines(
        IReadOnlyList<(Guid Run, string Suite, DateTimeOffset? Started, RetriedScenario Scenario)> retried,
        IReadOnlyList<SoakPublished> soaks)
    {
        // Newest first, so the first soak of a test met is its latest
        var latest = new Dictionary<string, FlakinessSoak>(StringComparer.Ordinal);
        foreach (var soak in soaks.OrderByDescending(s => s.StartedAt))
        {
            foreach (var test in soak.Tests)
            {
                latest.TryAdd(test.Identity ?? test.Key, new FlakinessSoak(soak.SoakId, soak.StartedAt, soak.Commit, test));
            }
        }

        var lines = retried
            .GroupBy(x => x.Scenario.Uid, StringComparer.Ordinal)
            .Select(group =>
            {
                var newest = group.OrderByDescending(x => x.Started ?? DateTimeOffset.MinValue).ToList();
                latest.Remove(group.Key, out var soak);
                return new FlakinessLine(group.Key, group.Key, newest[0].Suite,
                    newest.Select(x => x.Run).Distinct().Count(),
                    newest.Count(x => x.Scenario.Outcome is "Failed" or "Aborted"),
                    newest.SelectMany(x => x.Scenario.Reasons).FirstOrDefault(),
                    [.. newest.Select(x => x.Run).Distinct()],
                    soak);
            })
            .ToList();

        // Soaked and never retried: a soak is exactly how a test that never needed a retry proves it
        lines.AddRange(latest.Select(x => new FlakinessLine(x.Key, x.Value.Test.DisplayName,
            soaks.FirstOrDefault(s => s.SoakId == x.Value.SoakId)?.Suite, 0, 0, null, [], x.Value)));

        return [.. lines
            .OrderByDescending(x => x.LatestSoak?.Test.Failed > 0)
            .ThenByDescending(x => x.RetriedRuns)
            .ThenBy(x => x.Uid, StringComparer.Ordinal)];
    }
}
