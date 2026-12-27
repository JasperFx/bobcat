using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bobcat.Supervisor;

/// <summary>
/// What a gate does about one of its checks on whether the suites are still testing anything
/// (bobcat#989): <see cref="GateDeclaration.UngatedProjects"/> and
/// <see cref="GateDeclaration.CountChanges"/>.
/// </summary>
public enum GateCheck
{
    /// <summary>The check does not run.</summary>
    Off,

    /// <summary>The check runs and its findings are reported. The exit code is unchanged.</summary>
    Warn,

    /// <summary>The check runs and an unexplained finding fails the gate.</summary>
    Fail
}

/// <summary>
/// The test projects of a solution (or a directory) set against what a gate declares
/// (bobcat#989): every test project is either a declared project or named in
/// <see cref="GateDeclaration.NotGated"/> with the reason it is left out. A test project that is
/// neither runs nowhere, and nothing else would say so.
/// </summary>
/// <remarks>
/// Projects are matched by name, the project file's name without its extension, which is also
/// how <see cref="GateDeclaration.Project"/> refuses a duplicate.
/// </remarks>
public sealed class GateCoverage
{
    /// <summary>The solution or directory the test projects were read from, as a full path.</summary>
    public required string Source { get; init; }

    /// <summary>What the gate does about a finding.</summary>
    public required GateCheck Mode { get; init; }

    /// <summary>Every test project found in <see cref="Source"/>, by name.</summary>
    public required IReadOnlyList<string> TestProjects { get; init; }

    /// <summary>The test projects the gate declares.</summary>
    public required IReadOnlyList<string> Gated { get; init; }

    /// <summary>The test projects left out on purpose, with the reason each was given.</summary>
    public required IReadOnlyDictionary<string, string> NotGated { get; init; }

    /// <summary>Test projects that are neither declared nor left out with a reason: they run nowhere.</summary>
    public required IReadOnlyList<string> Ungated { get; init; }

    /// <summary>Names given to <see cref="GateDeclaration.NotGated"/> that match no test project in <see cref="Source"/>.</summary>
    public required IReadOnlyList<string> UnknownNotGated { get; init; }

    /// <summary>True when every test project is accounted for and every exclusion names one.</summary>
    public bool Clean => Ungated.Count == 0 && UnknownNotGated.Count == 0;

    /// <summary>Why the gate fails on its coverage, or null: only under <see cref="GateCheck.Fail"/> and only with a finding.</summary>
    public string? Failure
    {
        get
        {
            if (Mode != GateCheck.Fail || Clean) return null;

            var parts = new List<string>();
            if (Ungated.Count > 0)
            {
                parts.Add($"{Ungated.Count} test project(s) in {Path.GetFileName(Source)} run nowhere: {string.Join(", ", Ungated)}. " +
                          "Declare each with gate.Project(...), or leave it out with gate.NotGated(name, reason)");
            }

            if (UnknownNotGated.Count > 0)
            {
                parts.Add($"NotGated names no test project in {Path.GetFileName(Source)}: {string.Join(", ", UnknownNotGated)}. " +
                          "Remove the stale entries");
            }

            return string.Join("; ", parts) + ". UngatedProjects is Fail, so nothing ran.";
        }
    }

    /// <summary>The lines the gate's report carries.</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        text.AppendLine($"  Test projects: {TestProjects.Count} in {Path.GetFileName(Source)}; {Gated.Count} gated, " +
                        $"{NotGated.Count} left out with a reason, {Ungated.Count} running nowhere");

        foreach (var name in Ungated)
        {
            text.AppendLine($"    ! {name} runs nowhere: declare it with gate.Project(...) or gate.NotGated(\"{name}\", \"<why>\")");
        }

        foreach (var (name, reason) in NotGated.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            text.AppendLine($"    - {name} is not gated: {reason}");
        }

        foreach (var name in UnknownNotGated)
        {
            text.AppendLine($"    ! NotGated names {name}, which is no test project in {Path.GetFileName(Source)}");
        }

        return text.ToString();
    }

    /// <summary>Set the test projects in <paramref name="source"/> against <paramref name="declaration"/>.</summary>
    public static GateCoverage Check(GateDeclaration declaration, string source)
    {
        var projects = TestProjectsIn(source, declaration.IsTestProject)
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var declared = declaration.Projects.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = projects.ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new GateCoverage
        {
            Source = Path.GetFullPath(source),
            Mode = declaration.UngatedProjects,
            TestProjects = projects,
            Gated = projects.Where(declared.Contains).ToList(),
            NotGated = declaration.NotGatedProjects
                .Where(x => found.Contains(x.Key))
                .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase),
            Ungated = projects.Where(p => !declared.Contains(p) && !declaration.NotGatedProjects.ContainsKey(p)).ToList(),
            UnknownNotGated = declaration.NotGatedProjects.Keys
                .Where(n => !found.Contains(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    private static readonly Regex projectReference =
        new(@"""([^""]+\.(?:csproj|fsproj|vbproj))""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex packageReference =
        new(@"<PackageReference\s+(?:[^>]*?\s)?Include\s*=\s*""([^""]+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // A package a test host references directly. Not the extensibility or assertion packages,
    // which a helper library references without being a host.
    private static readonly HashSet<string> testPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.NET.Test.Sdk",
        "xunit",
        "xunit.v3",
        "xunit.v3.mtp-v1",
        "xunit.v3.mtp-v2",
        "xunit.v3.mtp-off",
        "NUnit",
        "MSTest",
        "MSTest.TestFramework",
        "TUnit",
        "Expecto"
    };

    /// <summary>
    /// The project files in a solution (<c>.sln</c> or <c>.slnx</c>), or under a directory, that
    /// <paramref name="isTestProject"/> says are test projects, as full paths. A directory is
    /// searched recursively, skipping <c>bin</c>, <c>obj</c>, <c>node_modules</c> and dot-directories.
    /// </summary>
    public static IReadOnlyList<string> TestProjectsIn(string source, Func<string, bool> isTestProject)
    {
        var full = Path.GetFullPath(source);

        IEnumerable<string> candidates;
        if (Directory.Exists(full))
        {
            candidates = projectFilesUnder(full);
        }
        else if (File.Exists(full))
        {
            var directory = Path.GetDirectoryName(full)!;
            candidates = projectReference.Matches(File.ReadAllText(full))
                .Select(m => m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))
                .Select(p => Path.GetFullPath(Path.Combine(directory, p)));
        }
        else
        {
            throw new FileNotFoundException($"The gate cannot read its test projects from {full}: no such solution or directory.", full);
        }

        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(File.Exists)
            .Where(isTestProject)
            .ToList();
    }

    private static IEnumerable<string> projectFilesUnder(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            var extension = Path.GetExtension(file);
            if (extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".fsproj", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".vbproj", StringComparison.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }

        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            var name = Path.GetFileName(child);
            if (name.StartsWith('.') || name is "bin" or "obj" or "node_modules") continue;

            foreach (var file in projectFilesUnder(child)) yield return file;
        }
    }

    /// <summary>
    /// The default test for a test project, read from the project file alone: <c>IsTestProject</c>
    /// set true, the <c>MSTest.Sdk</c>, <c>UseMicrosoftTestingPlatformRunner</c>, or a direct
    /// reference to a test framework's host package (<c>xunit.v3</c>, <c>xunit</c>, <c>NUnit</c>,
    /// <c>MSTest</c>, <c>TUnit</c>, <c>Microsoft.NET.Test.Sdk</c>, ...). A project that sets
    /// <c>IsTestProject</c> or <c>IsTestingPlatformApplication</c> false is not one, whatever it
    /// references. A repository whose test projects get their framework from a props file the
    /// project file does not name replaces this with <see cref="GateDeclaration.IsTestProject"/>.
    /// </summary>
    public static bool LooksLikeTestProject(string projectFile)
    {
        string text;
        try
        {
            text = File.ReadAllText(projectFile);
        }
        catch (IOException)
        {
            return false;
        }

        if (hasProperty(text, "IsTestProject", "false") || hasProperty(text, "IsTestingPlatformApplication", "false")) return false;
        if (hasProperty(text, "IsTestProject", "true") || hasProperty(text, "UseMicrosoftTestingPlatformRunner", "true")) return true;
        if (text.Contains("Sdk=\"MSTest.Sdk", StringComparison.OrdinalIgnoreCase)) return true;

        return packageReference.Matches(text).Any(m => testPackages.Contains(m.Groups[1].Value.Trim()));
    }

    private static bool hasProperty(string text, string property, string value)
        => Regex.IsMatch(text, $@"<{property}(\s[^>]*)?>\s*{value}\s*</{property}>", RegexOptions.IgnoreCase);
}

/// <summary>
/// One unit's test counts as a gate records them (bobcat#989): the tests it discovered and kept
/// after its own selection and filter, and how many of those were skipped.
/// </summary>
public sealed record UnitCounts(int Discovered, int Skipped)
{
    /// <summary>The counts of a supervised run, or null for a run whose counts mean nothing: aborted, or a partial view.</summary>
    public static UnitCounts? Of(SupervisorResults results)
        => results.AbortReason is null && !results.IsPartial
            ? new UnitCounts(results.Tests.Count, results.Skipped.Count)
            : null;
}

/// <summary>
/// A unit whose counts moved past the gate's tolerance since its last recorded run, or that ran
/// no test at all (bobcat#989), with the reason the declaration gave for it, if any.
/// </summary>
/// <param name="Unit">The unit's name, <c>{project}.{framework}</c>.</param>
/// <param name="Previous">The last recorded counts, or null when the unit has no record.</param>
/// <param name="Current">This run's counts.</param>
/// <param name="Reason">Why the counts moved, from <see cref="GateDeclaration.ExplainCountChange"/>; null when nobody said.</param>
public sealed record GateCountChange(string Unit, UnitCounts? Previous, UnitCounts Current, string? Reason)
{
    /// <summary>The unit discovered no test, or its selection kept none.</summary>
    public bool RanNothing => Current.Discovered == 0;

    /// <summary>How many fewer tests it discovered than last time; zero for a rise or a first run.</summary>
    public int DiscoveredDrop => Previous is null ? 0 : Math.Max(0, Previous.Discovered - Current.Discovered);

    /// <summary>How many more tests it skipped than last time; zero for a fall or a first run.</summary>
    public int SkippedRise => Previous is null ? 0 : Math.Max(0, Current.Skipped - Previous.Skipped);

    /// <summary>The declaration gave a reason for it.</summary>
    public bool Explained => Reason is not null;

    /// <summary>
    /// The change for <paramref name="unit"/>, or null when there is nothing to say: it ran at
    /// least one test, its discovered count fell by no more than
    /// <paramref name="discoveredDropTolerance"/> and its skipped count rose by no more than
    /// <paramref name="skippedRiseTolerance"/>. A unit with no previous record is judged only on
    /// running nothing.
    /// </summary>
    public static GateCountChange? Compare(
        string unit,
        UnitCounts? previous,
        UnitCounts current,
        int discoveredDropTolerance,
        int skippedRiseTolerance,
        string? reason)
    {
        var change = new GateCountChange(unit, previous, current, reason);
        return change.RanNothing || change.DiscoveredDrop > discoveredDropTolerance || change.SkippedRise > skippedRiseTolerance
            ? change
            : null;
    }

    /// <summary>What moved, in words: <c>discovered 388 → 350 (38 fewer); skipped 2 → 9 (7 more)</c>.</summary>
    public string Describe()
    {
        var parts = new List<string>();

        if (RanNothing)
        {
            parts.Add(Previous is { Discovered: > 0 } before
                ? $"ran no tests (discovered {before.Discovered} last time)"
                : "ran no tests");
        }
        else if (DiscoveredDrop > 0)
        {
            parts.Add($"discovered {Previous!.Discovered} → {Current.Discovered} ({DiscoveredDrop} fewer)");
        }

        if (SkippedRise > 0) parts.Add($"skipped {Previous!.Skipped} → {Current.Skipped} ({SkippedRise} more)");

        return string.Join("; ", parts);
    }
}

/// <summary>
/// The gate's record of each unit's last counts on this machine (bobcat#989): what the next run's
/// <see cref="GateCountChange"/>s are measured against. A JSON map of unit name to
/// <see cref="UnitCounts"/>. Like <see cref="GateDurations"/>, nothing reads it but the gate and
/// nothing writes it but the gate, and it is never committed by the gate.
/// </summary>
public sealed class GateCounts
{
    private static readonly JsonSerializerOptions options = new() { WriteIndented = true };

    private readonly Dictionary<string, UnitCounts> _units;

    private GateCounts(Dictionary<string, UnitCounts> units) => _units = units;

    public static GateCounts Empty() => new(new Dictionary<string, UnitCounts>(StringComparer.Ordinal));

    /// <summary>Load, or empty when the file is missing or unreadable: a missing record is a first run, never a failed gate.</summary>
    public static GateCounts Load(string path)
    {
        try
        {
            return File.Exists(path) ? Read(path) : Empty();
        }
        catch
        {
            return Empty();
        }
    }

    /// <summary>Load, throwing when the file is missing or is not a count record: for a caller to whom that is a problem (<see cref="CountCheck"/>).</summary>
    public static GateCounts Read(string path)
    {
        var read = JsonSerializer.Deserialize<Dictionary<string, UnitCounts>>(File.ReadAllText(path));
        return read is null
            ? Empty()
            : new GateCounts(new Dictionary<string, UnitCounts>(read, StringComparer.Ordinal));
    }

    /// <summary>The last recorded counts of <paramref name="unitName"/>, or null when it has none.</summary>
    public UnitCounts? For(string unitName) => _units.GetValueOrDefault(unitName);

    /// <summary>Record a unit's counts, replacing what was there.</summary>
    public GateCounts Record(string unitName, UnitCounts counts)
    {
        _units[unitName] = counts;
        return this;
    }

    /// <summary>Write, creating the directory. Sorted by name, so a committed file changes only where a count did.</summary>
    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null) Directory.CreateDirectory(directory);

        var sorted = new SortedDictionary<string, UnitCounts>(_units, StringComparer.Ordinal);
        File.WriteAllText(path, JsonSerializer.Serialize(sorted, options) + "\n");
    }

    /// <summary>The unit names with a record.</summary>
    public IReadOnlyCollection<string> Units => _units.Keys;
}
