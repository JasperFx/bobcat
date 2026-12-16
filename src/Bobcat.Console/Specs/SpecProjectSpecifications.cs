using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bobcat.Review;
using Bobcat.Ui.Specifications;

namespace Bobcat.Console.Specs;

/// <summary>
/// bobcat#967: the Specifications tab of <c>bobcat ui</c>, from the spec projects it was pointed at (<c>--specs</c>)
/// or found under the directory it was started in. Each project's newest built assembly is read for its review,
/// never loaded, and read again whenever it is rebuilt.
/// </summary>
internal sealed class SpecProjectSpecifications(IReadOnlyList<string> roots) : ISpecificationSource
{
    private const int MaxDepth = 4;

    private static readonly HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", ".vs", ".idea", "artifacts", "TestResults"
    };

    private readonly ConcurrentDictionary<string, (DateTime Written, SpecReviewDocument? Review)> _read = new(StringComparer.Ordinal);

    public Task<string> ReadAsync(CancellationToken cancellation)
    {
        var reviews = new List<SpecReviewDocument>();
        foreach (var root in roots)
        {
            foreach (var assembly in AssembliesUnder(root))
            {
                cancellation.ThrowIfCancellationRequested();
                if (read(assembly) is { } review) reviews.Add(review);
            }
        }

        return Task.FromResult(Payload(reviews, roots.Select(Path.GetFullPath)));
    }

    /// <summary>
    /// The document the Specifications tab and the review page read (<see cref="ISpecificationSource"/>): each
    /// review with its specs' last runs, and where they were looked for.
    /// </summary>
    public static string Payload(IEnumerable<SpecReviewDocument> reviews, IEnumerable<string> searched)
    {
        var suites = new JsonArray();
        foreach (var review in reviews)
        {
            suites.Add(new JsonObject
            {
                ["review"] = JsonSerializer.SerializeToNode(review, SpecReviews.JsonOptions),
                ["assemblyPath"] = review.AssemblyPath,
                ["builtAt"] = review.BuiltAt,
                ["snapshots"] = JsonSerializer.SerializeToNode(SpecSnapshots.Read(review.ProjectDirectory), SpecReviews.JsonOptions)
            });
        }

        return new JsonObject { ["suites"] = suites, ["searched"] = new JsonArray(searched.Select(x => (JsonNode?)x).ToArray()) }.ToJsonString();
    }

    private SpecReviewDocument? read(string assembly)
    {
        var written = File.GetLastWriteTimeUtc(assembly);
        if (_read.TryGetValue(assembly, out var known) && known.Written == written) return known.Review;

        var review = SpecReviews.ReadFile(assembly);
        _read[assembly] = (written, review);
        return review;
    }

    /// <summary>
    /// The built spec assemblies a root names: a .dll itself, a project's newest <c>bin/*/*/&lt;project&gt;.dll</c>,
    /// or every project found under a directory, a few levels deep.
    /// </summary>
    public static IEnumerable<string> AssembliesUnder(string root)
    {
        if (File.Exists(root))
        {
            if (root.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return [Path.GetFullPath(root)];
            if (root.EndsWith("proj", StringComparison.OrdinalIgnoreCase)) return newestBuildOf(root) is { } built ? [built] : [];
            return [];
        }

        if (!Directory.Exists(root)) return [];

        return projectsUnder(new DirectoryInfo(root), 0)
            .Select(newestBuildOf)
            .Where(x => x is not null)
            .Select(x => x!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<string> projectsUnder(DirectoryInfo directory, int depth)
    {
        FileInfo[] projects;
        DirectoryInfo[] children;
        try
        {
            projects = directory.GetFiles("*.csproj");
            children = depth < MaxDepth ? directory.GetDirectories() : [];
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            yield break;
        }

        foreach (var project in projects) yield return project.FullName;

        // A project's own folder holds no other project worth finding
        if (projects.Length > 0) yield break;

        foreach (var child in children.Where(x => !skipped.Contains(x.Name) && !x.Name.StartsWith('.')))
        {
            foreach (var project in projectsUnder(child, depth + 1)) yield return project;
        }
    }

    private static string? newestBuildOf(string project)
    {
        var bin = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(project))!, "bin");
        if (!Directory.Exists(bin)) return null;

        var name = Path.GetFileNameWithoutExtension(project) + ".dll";
        return Directory.EnumerateDirectories(bin)
            .SelectMany(configuration => Directory.EnumerateDirectories(configuration))
            .Select(framework => Path.Combine(framework, name))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }
}
