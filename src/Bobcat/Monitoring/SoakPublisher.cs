using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bobcat.Monitoring;

/// <summary>
/// What one soak found (bobcat#1029): a record per soaked test, as the ledger keeps it, so a console can show
/// it beside that test's retry history.
/// </summary>
/// <param name="SoakId">The soak, the same id its ledger records carry.</param>
/// <param name="Suite">The spec project, the same name its runs report as their suite.</param>
/// <param name="Repository">The checkout it is in, as a run's <c>run_started</c> names it.</param>
/// <remarks>
/// <b>Not an event on the ingest stream</b>, for <see cref="BuildStatusReport"/>'s reason and one of its own: a
/// soak belongs to no run, and a soak's hundred repetitions published as runs would be a hundred run cards and
/// a hundred runs in every history, duration and trend a console keeps. It is its own resource,
/// <c>POST /api/soaks</c>; a receiver that does not serve it answers 404, which costs nothing.
/// </remarks>
public sealed record SoakPublication(
    string SoakId,
    DateTimeOffset StartedAt,
    string? Suite,
    string? Repository,
    string? Branch,
    string? Commit,
    IReadOnlyList<SoakPublicationTest> Tests)
{
    /// <summary>Where a soak is posted on a console.</summary>
    public const string Route = "/api/soaks";
}

/// <summary>One test's soak, as <see cref="Ledger.LedgerSoak"/> keeps it.</summary>
/// <param name="Key">The ledger key: the display name, unless two tests share it.</param>
/// <param name="Identity">The specification identity (<c>Feature/Scenario</c>), which a run's scenarios carry; null for a test that has none.</param>
/// <param name="Mode"><c>serial</c>, <c>parallel</c>, <c>fresh</c>, <c>interleaved</c> or <c>isolated</c>.</param>
/// <param name="Runs">The runs that reached a verdict.</param>
/// <param name="RangeLow">The bottom of the 95% range for the true failure rate, from 0 to 1.</param>
public sealed record SoakPublicationTest(
    string Key,
    string DisplayName,
    string? Identity,
    string Mode,
    int Workers,
    int Runs,
    int Failed,
    double RangeLow,
    double RangeHigh,
    IReadOnlyList<SoakPublicationCause> Causes,
    IReadOnlyList<SoakPublicationCapture>? Captures = null);

/// <summary>A cause a soaked test failed from, and how often.</summary>
public sealed record SoakPublicationCause(string? Type, string Shape, int Count);

/// <summary>Where the evidence captured after one failed attempt is, as the ledger links it.</summary>
public sealed record SoakPublicationCapture(int Repetition, string Source, string Path, string? Error = null);

/// <summary>
/// Posts a <see cref="SoakPublication"/> to every console <c>BOBCAT_MONITOR_URL</c> names (bobcat#1029), on the
/// publisher's terms: a console that is absent, slow or older than the endpoint never matters, and
/// <c>BOBCAT_MONITOR=0</c> sends nothing.
/// </summary>
public static class SoakPublisher
{
    /// <summary>How long one console has to take a soak.</summary>
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Post <paramref name="soak"/> to every console; never throws, and returns how many took it.</summary>
    public static async Task<int> PublishAsync(SoakPublication soak, IReadOnlyList<string>? urls = null,
        HttpMessageHandler? handler = null)
    {
        if (MonitorPublisher.Disabled || soak.Tests.Count == 0) return 0;

        using var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        client.Timeout = Timeout;

        var results = await Task.WhenAll((urls ?? MonitorPublisher.ResolveUrls()).Select(async url =>
        {
            try
            {
                using var response = await client.PostAsJsonAsync(url.TrimEnd('/') + SoakPublication.Route, soak, _json);
                return response.IsSuccessStatusCode;
            }
            catch
            {
                // Absent, slow or hostile: the soak's report stands either way.
                return false;
            }
        }));

        return results.Count(x => x);
    }

    /// <summary>The soak's publication from its ledger records, the one shape both share.</summary>
    public static SoakPublication From(string soakId, DateTimeOffset startedAt, string? suite, string? directory,
        string? commit, IEnumerable<Ledger.LedgerSoak> records, IReadOnlyDictionary<string, string>? identityByUid = null)
    {
        var (repository, branch) = directory is null ? (null, null) : GitInfo.Discover(directory);
        return new SoakPublication(soakId, startedAt, suite, repository ?? directory, branch, commit,
        [
            .. records.Select(r => new SoakPublicationTest(r.Key, r.DisplayName, identityByUid?.GetValueOrDefault(r.Uid),
                r.Mode, r.Workers, r.Runs, r.Failed, r.RangeLow, r.RangeHigh,
                [.. r.Causes.Select(c => new SoakPublicationCause(c.Type, c.Shape, c.Count))],
                r.Captures.Count == 0 ? null : [.. r.Captures.Select(c => new SoakPublicationCapture(c.Repetition, c.Source, c.Path, c.Error))]))
        ]);
    }
}
