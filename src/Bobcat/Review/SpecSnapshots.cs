using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Bobcat.Engine;
using Bobcat.Rendering;

namespace Bobcat.Review;

/// <summary>A specification's steps as its last run recorded them, and the source they were recorded from.</summary>
public sealed class SpecSnapshot
{
    public string Id { get; set; } = "";

    /// <summary>The method's source hash when it ran; the snapshot is current only while the build's matches.</summary>
    public string SourceHash { get; set; } = "";

    public DateTimeOffset At { get; set; }

    /// <summary>passed or failed.</summary>
    public string Outcome { get; set; } = "";

    public List<SpecReviewStep> Steps { get; set; } = new();

    /// <summary>Whether this run's steps still describe <paramref name="spec"/>'s source.</summary>
    public bool IsCurrentFor(SpecReviewSpec spec) => SourceHash.Length > 0 && SourceHash == spec.SourceHash;
}

/// <summary>
/// bobcat#967's fallback: each specification's last recorded steps, kept beside the spec project in
/// <c>obj/bobcat/snapshots</c>, so a step the generator could not read from source can still be reviewed
/// as it last ran, marked stale once the source has changed since.
/// </summary>
/// <remarks>
/// <para>
/// <b>Written by every projected run</b> (<c>dotnet test</c>, <c>bobcat run</c>, a supervised or resident run
/// alike) at the close of each scenario, one file per specification, written to a temporary file and moved
/// into place so parallel lanes never see half a file. <c>BOBCAT_SNAPSHOTS=0</c> turns it off.
/// </para>
/// <para>
/// <b>Never fails a run</b>: a spec project whose review model is missing (a build from an older generator),
/// a directory that cannot be written, a full disk — each is a snapshot not kept, and nothing more.
/// </para>
/// </remarks>
public static class SpecSnapshots
{
    public const string EnvironmentVariable = "BOBCAT_SNAPSHOTS";

    private static readonly object gate = new();
    private static bool _enabled;
    private static readonly Dictionary<string, (string Hash, string Directory)> sources = new(StringComparer.Ordinal);
    private static readonly HashSet<Assembly> scanned = new();

    /// <summary>The directory a spec project's snapshots live in.</summary>
    public static string DirectoryFor(string projectDirectory) => Path.Combine(projectDirectory, "obj", "bobcat", "snapshots");

    /// <summary>Every snapshot a spec project has, by identity. Empty when there are none.</summary>
    public static IReadOnlyDictionary<string, SpecSnapshot> Read(string? projectDirectory)
    {
        var snapshots = new Dictionary<string, SpecSnapshot>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(projectDirectory)) return snapshots;

        var directory = DirectoryFor(projectDirectory);
        if (!Directory.Exists(directory)) return snapshots;

        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                var snapshot = JsonSerializer.Deserialize<SpecSnapshot>(File.ReadAllText(file), SpecReviews.JsonOptions);
                if (snapshot is { Id.Length: > 0 }) snapshots[snapshot.Id] = snapshot;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
            }
        }

        return snapshots;
    }

    /// <summary>The file a specification's snapshot is kept in: a hash of its identity, which may hold any character.</summary>
    public static string FileNameFor(string id)
    {
        ulong hash = 14695981039346656037;
        foreach (var c in id)
        {
            hash ^= c;
            hash *= 1099511628211;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture) + ".json";
    }

    /// <summary>Keep each scenario's steps as it closes, unless <c>BOBCAT_SNAPSHOTS=0</c>. Idempotent.</summary>
    public static void EnableIfRequested()
    {
        if (ProjectedSpecConsole.Setting(EnvironmentVariable) == false) return;

        lock (gate)
        {
            if (_enabled) return;
            _enabled = true;
            ScenarioRecorder.ScenarioCompleted += capture;
        }
    }

    /// <summary>The test seam: stop keeping snapshots.</summary>
    public static void Disable()
    {
        lock (gate)
        {
            if (!_enabled) return;
            _enabled = false;
            ScenarioRecorder.ScenarioCompleted -= capture;
        }
    }

    private static void capture(ScenarioRecorder.Recording recording)
    {
        try
        {
            if (sourceOf(recording.SpecUid) is not { } source) return;

            var render = SpecRender.FromRecording(recording);
            Write(source.Directory, new SpecSnapshot
            {
                Id = recording.SpecUid,
                SourceHash = source.Hash,
                At = DateTimeOffset.UtcNow,
                Outcome = render.Succeeded ? "passed" : "failed",
                Steps = StepsOf(render)
            });
        }
        catch (Exception)
        {
            // A snapshot is a convenience: nothing about keeping one may fail a run
        }
    }

    /// <summary>Write one snapshot into a spec project's snapshot directory, atomically.</summary>
    public static void Write(string projectDirectory, SpecSnapshot snapshot)
    {
        var directory = DirectoryFor(projectDirectory);
        Directory.CreateDirectory(directory);

        var target = Path.Combine(directory, FileNameFor(snapshot.Id));
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot, SpecReviews.JsonOptions));
        File.Move(temporary, target, overwrite: true);
    }

    /// <summary>A run's steps in the review's shape, so one renderer shows both.</summary>
    public static List<SpecReviewStep> StepsOf(SpecRender render)
        => render.Steps.Where(x => !x.NotRun).Select(step => new SpecReviewStep
        {
            Keyword = step.Keyword ?? step.Kind.ToString(),
            Kind = step.Kind switch { StepKind.Given => "Given", StepKind.When => "When", StepKind.Then => "Then", _ => "" },
            Text = step.StepText,
            Origin = step.IsNarrative ? "marker" : "recorded",
            Depth = step.Depth,
            Values = step.ValueSpans.Select(x => new[] { x.Start, x.Length }).ToList(),
            Grid = step.SetVerification is { } grid
                ? new SpecReviewGrid
                {
                    Columns = grid.Columns.ToList(),
                    Rows = grid.Rows.Select(row => grid.Columns
                        .Select(column => row.Cells.FirstOrDefault(c => c.Column == column) is { } cell
                            ? cell.Expected ?? cell.DisplayText
                            : "")
                        .ToList()).ToList()
                }
                : null
        }).ToList();

    // Which loaded spec assembly declares this identity, its source hash and its project directory
    private static (string Hash, string Directory)? sourceOf(string id)
    {
        lock (gate)
        {
            if (sources.TryGetValue(id, out var known)) return known;

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic || !scanned.Add(assembly)) continue;

                SpecReviewDocument? document;
                try
                {
                    document = SpecReviews.From(assembly);
                }
                catch (Exception)
                {
                    continue;
                }

                if (document?.ProjectDirectory is not { Length: > 0 } directory) continue;
                foreach (var spec in document.Specs) sources[spec.Id] = (spec.SourceHash, directory);
            }

            return sources.TryGetValue(id, out var found) ? found : null;
        }
    }
}
