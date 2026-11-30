using System.Text.Json;
using System.Text.Json.Serialization;
using Bobcat.Rendering;

namespace Bobcat.Console.Specs;

/// <summary>
/// What each step helper cost when it last ran, kept in <c>obj/bobcat/helper-timings.json</c> beside the
/// project (bobcat#552) so <c>bobcat vocabulary --usage</c> can show a p95 without <c>--results</c>.
/// </summary>
/// <remarks>
/// <para>
/// Read from the run's results files, where a step that ran from a planned call site names its helper
/// (<c>helper</c>, the id <c>bobcat vocabulary</c> lists). A step with no helper is not here: a marker
/// comment, a step a scenario vocabulary method wrote itself, and a helper called from inside another.
/// </para>
/// <para>
/// <b>Per helper, the most recent run that executed it.</b> A run narrowed to one feature replaces the
/// samples of the helpers it ran and leaves the rest, so a narrowed run does not erase what a full run
/// measured. A helper that no longer exists stays in the file and is never read: the catalogue decides
/// what is shown.
/// </para>
/// </remarks>
internal sealed class HelperTimings
{
    public const string FileName = "helper-timings.json";

    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    /// <summary>The shape of this file; moved only by a breaking change.</summary>
    public int Version { get; set; } = 1;

    /// <summary>When the newest samples were recorded.</summary>
    public DateTimeOffset Timestamp { get; set; }

    /// <summary>Each helper's step durations in milliseconds, one per execution, keyed by helper id.</summary>
    public Dictionary<string, List<long>> Helpers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Where the samples were read from, for a reader of the report; not written to the file.</summary>
    [JsonIgnore]
    public string Source { get; set; } = "";

    [JsonIgnore]
    public bool IsEmpty => Helpers.Count == 0;

    public static string PathFor(SpecProject project)
        => Path.Combine(project.Directory, "obj", "bobcat", FileName);

    /// <summary>How many executions of <paramref name="helper"/> were timed.</summary>
    public int Samples(string helper) => Helpers.TryGetValue(helper, out var samples) ? samples.Count : 0;

    /// <summary>
    /// The 95th percentile of <paramref name="helper"/>'s step durations, nearest rank, or null when it
    /// has no samples. Null is "not timed", never zero.
    /// </summary>
    public long? P95(string helper)
    {
        if (!Helpers.TryGetValue(helper, out var samples) || samples.Count == 0) return null;

        var sorted = samples.OrderBy(x => x).ToList();
        var rank = (int)Math.Ceiling(0.95 * sorted.Count);
        return sorted[Math.Max(rank, 1) - 1];
    }

    /// <summary>
    /// Every step in <paramref name="resultsFiles"/> that names its helper and ran. A step that ran in
    /// under a millisecond has no <c>durationMs</c> in the file and is a sample of zero.
    /// </summary>
    public static HelperTimings From(IEnumerable<string> resultsFiles)
    {
        var timings = new HelperTimings { Timestamp = DateTimeOffset.UtcNow };

        foreach (var file in resultsFiles)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (!document.RootElement.TryGetProperty("scenarios", out var scenarios)
                || scenarios.ValueKind != JsonValueKind.Array) continue;

            foreach (var scenario in scenarios.EnumerateArray())
            {
                if (!scenario.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array) continue;

                foreach (var step in steps.EnumerateArray())
                {
                    if (!step.TryGetProperty("helper", out var named) || named.GetString() is not { Length: > 0 } helper) continue;
                    if (step.TryGetProperty("notRun", out var notRun) && notRun.ValueKind == JsonValueKind.True) continue;

                    var duration = step.TryGetProperty("durationMs", out var ms) && ms.TryGetInt64(out var measured) ? measured : 0;

                    if (!timings.Helpers.TryGetValue(helper, out var samples)) timings.Helpers[helper] = samples = new List<long>();
                    samples.Add(duration);
                }
            }
        }

        return timings;
    }

    /// <summary>Every results file in <paramref name="directory"/>, for <c>--results</c>.</summary>
    public static HelperTimings FromDirectory(string directory)
    {
        var files = Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*.json")
                .Where(x => x.Name != ResultsFile.SchemaFileName)
                .OrderBy(x => x.LastWriteTimeUtc)
                .ToList()
            : [];

        var timings = new HelperTimings { Source = directory };

        foreach (var file in files)
        {
            try
            {
                var read = From([file.FullName]);
                foreach (var (helper, samples) in read.Helpers)
                {
                    if (!timings.Helpers.TryGetValue(helper, out var all)) timings.Helpers[helper] = all = new List<long>();
                    all.AddRange(samples);
                }

                if (!read.IsEmpty) timings.Timestamp = file.LastWriteTimeUtc;
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                // Some other JSON file in the directory, or one still being written
            }
        }

        return timings;
    }

    /// <summary>The file at <paramref name="path"/>, or null when there is none or it cannot be read.</summary>
    public static HelperTimings? Read(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            var read = JsonSerializer.Deserialize<HelperTimings>(File.ReadAllText(path), options);
            if (read is null) return null;

            read.Helpers = new Dictionary<string, List<long>>(read.Helpers, StringComparer.Ordinal);
            read.Source = path;
            return read;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fold a run's results into the project's file: the helpers the run executed take its samples, and
    /// the others keep theirs. Never fails the run it describes.
    /// </summary>
    public static void Remember(SpecProject project, IReadOnlyList<string> resultsFiles)
        => Remember(PathFor(project), resultsFiles);

    /// <summary>The same, into the file at <paramref name="path"/>.</summary>
    internal static void Remember(string path, IReadOnlyList<string> resultsFiles)
    {
        if (resultsFiles.Count == 0) return;

        try
        {
            var run = From(resultsFiles);
            if (run.IsEmpty) return;

            var kept = Read(path) ?? new HelperTimings();

            foreach (var (helper, samples) in run.Helpers) kept.Helpers[helper] = samples;
            kept.Timestamp = run.Timestamp;

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(kept, options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // A timing nobody could save costs a later `vocabulary --usage` its p95 and nothing else
        }
    }
}
