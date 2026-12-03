using System.Text.Json;

namespace Bobcat.Ui.Runs;

/// <summary>
/// A settled run's sidecar, <c>{runId}.summary.json</c> beside its archive (bobcat#886): the run-level facts, its
/// topology without lane uids, its latest progress and its <see cref="RunOutcomes"/>, stamped with the archive's length
/// when it was written. Start-up loads a run from its sidecar instead of replaying its archive when the stamp still
/// matches. An archive that grew since (a late event), a sidecar of another <see cref="Schema"/>, or one that does not
/// parse is ignored, and the archive is replayed as before. Never a line in the archive itself: the archive is
/// re-ingestable byte for byte and the board's page replays it through the NDJSON export.
/// </summary>
internal sealed record RunSummaryFile(
    int Schema,
    long ArchiveLength,
    bool Announced,
    string Suite,
    string Repository,
    string? Branch,
    string Mode,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    int? TotalScenarios,
    bool Finished,
    int? ExitCode,
    string? Tag,
    string? Session,
    string? Command,
    int? Passed,
    int? Failed,
    int? PassedOnRetry,
    int? Indeterminate,
    int? Skipped,
    int? AcceptanceFailing,
    int? DroppedEvents,
    DateTimeOffset LastEventAt,
    List<LaneProjection> Lanes,
    List<RecycleProjection> Recycles,
    List<WorkerFaultProjection> WorkerFaults,
    List<StallProjection> Stalls,
    List<HealProjection> Heals,
    RunProgressProjection? Progress,
    RunOutcomes Outcomes)
{
    /// <summary>Bumped whenever the shape changes; a sidecar of any other schema is treated as missing.</summary>
    public const int CurrentSchema = 1;

    public const string Suffix = ".summary.json";

    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web);

    public static string PathFor(string dataPath, Guid runId) => Path.Combine(dataPath, $"{runId}{Suffix}");

    /// <summary>The sidecar when it exists, parses, is of the current schema and matches the archive's length; else null.</summary>
    public static RunSummaryFile? TryRead(string path, long archiveLength)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var file = JsonSerializer.Deserialize<RunSummaryFile>(stream, options);
            return file is { Schema: CurrentSchema, Outcomes: not null } && file.ArchiveLength == archiveLength ? file : null;
        }
        catch
        {
            // Corrupt or half-written: the archive is still the source of truth
            return null;
        }
    }

    /// <summary>Write through a temporary file and a rename, so a reader never sees half a sidecar.</summary>
    public void Write(string path)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, options));
        File.Move(temporary, path, overwrite: true);
    }

    public static void Delete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A stale sidecar is harmless: its length stamp no longer matches the archive
        }
    }
}
