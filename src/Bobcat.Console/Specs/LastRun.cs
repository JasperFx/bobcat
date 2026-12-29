using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bobcat.Console.Specs;

/// <summary>
/// What the last <c>bobcat run</c> of a spec project asked for and what failed, kept in
/// <c>obj/bobcat/last-run.json</c> beside the project (bobcat#572) so <c>--failed</c> and
/// <c>--repeat</c> work without <c>--results</c>. <c>obj/</c> is already git-ignored and cleaned by
/// <c>dotnet clean</c>.
/// </summary>
internal sealed class LastRun
{
    public const string FileName = "last-run.json";

    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    /// <summary>The shape of this file; moved only by a breaking change.</summary>
    public int Version { get; set; } = 1;

    public DateTimeOffset Timestamp { get; set; }

    /// <summary>The test host's exit code.</summary>
    public int ExitCode { get; set; }

    /// <summary>
    /// Whether the run's verdicts were read from its results file. False when the host wrote none
    /// (it died before a run closed), and then <see cref="Failed"/> is not "nothing failed" but
    /// "nobody knows".
    /// </summary>
    public bool ResultsRead { get; set; }

    /// <summary>The identities of the specifications that failed or errored, in the order the run reported them.</summary>
    public List<string> Failed { get; set; } = new();

    public LastRunArguments Arguments { get; set; } = new();

    /// <summary>
    /// The seed a random order ran with (bobcat#578, <c>--order random</c>), reserved since 1.0 so
    /// <c>--repeat</c> needed no format change; null for a declared order or a plain run.
    /// </summary>
    public int? Seed { get; set; }

    /// <summary>
    /// The seed each failed <c>AnyHistory</c> rule broke on (bobcat#1036), so <c>--failed</c> and <c>--repeat</c>
    /// replay the history that broke it. Additive; an older file reads as a run with none.
    /// </summary>
    public List<HistorySeedReplay> HistorySeeds { get; set; } = new();

    public static string PathFor(SpecProject project)
        => Path.Combine(project.Directory, "obj", "bobcat", FileName);

    /// <summary>The file at <paramref name="path"/>, or null when there is none or it cannot be read.</summary>
    public static LastRun? Read(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            return JsonSerializer.Deserialize<LastRun>(File.ReadAllText(path), options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, options));
    }

    /// <summary>
    /// The identities of every scenario in <paramref name="resultsFiles"/> that did not succeed —
    /// failed or errored, which the results file does not tell apart at this level and
    /// <c>--failed</c> does not need to. A scenario with no identity cannot be asked for again,
    /// so it is left out.
    /// </summary>
    /// <remarks>
    /// The files are read oldest first and <b>the last verdict wins</b>: a supervised run (bobcat#546)
    /// writes one file per worker request, so a specification that failed and then passed on retry
    /// appears in both, and it did not fail the run.
    /// </remarks>
    public static List<string> FailedIn(IEnumerable<string> resultsFiles) => Read(resultsFiles).Failed;

    /// <summary>
    /// The seed each failed specification's broken <c>AnyHistory</c> rules failed on (bobcat#1036), by the same
    /// last-verdict-wins rule as <see cref="FailedIn"/>: a specification that passed on retry carries none.
    /// </summary>
    public static List<HistorySeedReplay> HistorySeedsIn(IEnumerable<string> resultsFiles) => Read(resultsFiles).Seeds;

    private static (List<string> Failed, List<HistorySeedReplay> Seeds) Read(IEnumerable<string> resultsFiles)
    {
        var seeds = new Dictionary<string, List<HistorySeedReplay>>(StringComparer.Ordinal);
        var failed = new List<string>();

        foreach (var file in resultsFiles)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (!document.RootElement.TryGetProperty("scenarios", out var scenarios)
                || scenarios.ValueKind != JsonValueKind.Array) continue;

            foreach (var scenario in scenarios.EnumerateArray())
            {
                if (!scenario.TryGetProperty("id", out var id) || id.GetString() is not { Length: > 0 } identity) continue;

                var succeeded = scenario.TryGetProperty("succeeded", out var s) && s.ValueKind == JsonValueKind.True;

                // A failing Acceptance spec (bobcat#545) failed nothing: the platform reported it
                // skipped and the run's exit code is green, so it is not one of the run's failures.
                var acceptance = scenario.TryGetProperty("verdict", out var verdict)
                                 && verdict.GetString() == SpecLifecycle.FailingVerdict;

                seeds.Remove(identity);
                if (succeeded || acceptance)
                {
                    failed.Remove(identity);
                    continue;
                }

                if (!failed.Contains(identity, StringComparer.Ordinal)) failed.Add(identity);

                if (scenario.TryGetProperty("historySeeds", out var historySeeds) && historySeeds.ValueKind == JsonValueKind.Array)
                {
                    seeds[identity] = historySeeds.EnumerateArray()
                        .Where(x => x.TryGetProperty("rule", out _) && x.TryGetProperty("seed", out var n) && n.ValueKind == JsonValueKind.Number)
                        .Select(x => new HistorySeedReplay(identity, x.GetProperty("rule").GetString() ?? "", x.GetProperty("seed").GetInt32()))
                        .ToList();
                }
            }
        }

        return (failed, failed.Where(seeds.ContainsKey).SelectMany(x => seeds[x]).ToList());
    }
}

/// <summary>The invocation <c>--repeat</c> replays: its selection and the flags that shape a run.</summary>
internal sealed class LastRunArguments
{
    public string? Framework { get; set; }
    public string Configuration { get; set; } = "Debug";

    /// <summary>The identities the run was narrowed to; empty means every specification.</summary>
    public List<string> Selection { get; set; } = new();

    public string? Results { get; set; }

    /// <summary>The HTML results page <c>--html</c> wrote (bobcat#541), as a full path.</summary>
    public string? Html { get; set; }

    /// <summary>The directory <c>--docs</c> wrote living documentation into (bobcat#553), as a full path. Additive; an older file reads as a run without it.</summary>
    public string? Docs { get; set; }

    public bool Json { get; set; }
    public bool Verbose { get; set; }

    // A supervised run's flags (bobcat#546), null when the run was not supervised. Additive, so
    // the file's version did not move: an older file reads as an unsupervised run, which it was.
    public int? Retries { get; set; }
    public int? Workers { get; set; }
    public string? Stall { get; set; }
    public string? StallAction { get; set; }

    /// <summary><c>random</c> when the run was <c>--order random</c> (bobcat#578); null otherwise. Its seed is <see cref="LastRun.Seed"/>. Additive.</summary>
    public string? Order { get; set; }

    /// <summary>The leg (<c>i/n</c>) when the run was <c>--shard</c> (bobcat#576); null otherwise. Additive.</summary>
    public string? Shard { get; set; }

    /// <summary>The <c>--ledger</c> file the lanes and legs were balanced from, as a full path; null otherwise. Additive.</summary>
    public string? Ledger { get; set; }

    /// <summary><c>lazy</c> when the run was <c>--distribution lazy</c> (bobcat#577); null for the default (eager). Additive.</summary>
    public string? Distribution { get; set; }

    /// <summary>The <c>--counts</c> file the run was checked against (bobcat#992), as a full path; null otherwise. Whether it was being recorded is not kept: a repeat checks. Additive.</summary>
    public string? Counts { get; set; }
}
