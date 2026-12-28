using Bobcat.EventModel.Emlang;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.EventModel;

/// <summary>How many files one write wrote fresh, merged into, and kept as they were.</summary>
public sealed record ImportWriteCounts(int Written, int Merged, int Kept);

/// <summary>
/// Writes what <c>import-event-model</c> generated to disk. A file that does not exist is written; with
/// <c>--force</c> every file is overwritten, as it always was; otherwise an existing file is merged into
/// additively (<see cref="ImportMerge"/>): the board's new slices and types are added and
/// nothing already there is changed. Running it twice changes nothing the second time.
/// </summary>
/// <remarks>
/// Each output directory is indexed once (<see cref="SourceIndex"/>) and kept current as files are
/// written, so a type or slice the user moved to another file is still found, and never
/// declared a second time.
/// </remarks>
public sealed class ImportFileWriter(bool force)
{
    private readonly Dictionary<string, SourceIndex> _indexes = new(StringComparer.Ordinal);

    /// <summary>
    /// bobcat#888: a type the board names whose one declaration in the project is in another namespace than the
    /// file the import would have written it to (another chapter's), by name. A file written or merged here that
    /// names one gets a <c>using</c> for that namespace.
    /// </summary>
    private readonly Dictionary<string, string> _elsewhere = new(StringComparer.Ordinal);

    /// <summary>Every file touched, and how.</summary>
    public List<ImportedFile> Files { get; } = [];

    /// <summary>What was merged and what could not be placed.</summary>
    public List<ImportCallout> Callouts { get; } = [];

    /// <summary>One line per merge or skip, for the text report: "Added 1 slice declaration to …".</summary>
    public List<string> Lines { get; } = [];

    /// <summary>The index of what <paramref name="directory"/> already declares.</summary>
    public SourceIndex IndexOf(string directory)
    {
        var full = Path.GetFullPath(directory);
        if (!_indexes.TryGetValue(full, out var index)) _indexes[full] = index = SourceIndex.Scan(full);
        return index;
    }

    /// <summary>The stub files: a missing type is added to an existing file, an existing type never touched.</summary>
    public ImportWriteCounts WriteStubs(string directory, IEnumerable<GeneratedFile> files)
    {
        var index = IndexOf(directory);
        var generated = files.ToList();
        if (!force) noteDeclaredElsewhere(generated, index);

        return writeEach(directory, generated, (file, path, relative) =>
        {
            if (!File.Exists(path))
            {
                var content = ImportMerge.WithoutDeclaredTypes(file.Content, index, out var skipped);
                foreach (var (type, other) in skipped)
                {
                    var line = $"Left {type} out of {relative}: {Path.GetRelativePath(directory, other)} already declares it.";
                    Lines.Add(line);
                    Callouts.Add(new ImportCallout("", ImportCalloutCodes.TypeDeclaredElsewhere, [], line, null)
                    {
                        File = other, Type = type,
                    });
                }

                return content is null ? Outcome.Skipped : write(path, content, index);
            }

            var result = ImportMerge.MergeStubs(File.ReadAllText(path), file.Content, path, index);
            return merged(path, relative, result, index, "type", "types");
        });
    }

    /// <summary>
    /// The <c>EventModelDefinition</c> files: a slice the board has and no definition in the project
    /// declares is added to the end of its chapter's <c>Configure</c>, and so is a statement reopening a slice
    /// that is declared, with the roles the board gives it and no declaration says.
    /// </summary>
    public ImportWriteCounts WriteDefinitions(string directory, IEnumerable<GeneratedFile> files, ImportedEventModel model)
        => WriteDefinitions(directory, files, model, null);

    /// <inheritdoc cref="WriteDefinitions(string, IEnumerable{GeneratedFile}, ImportedEventModel)"/>
    /// <param name="boardSlices">
    /// Every slice name on the whole board, which an import of only some chapters must supply so that a slice
    /// the board moved to a chapter left out is not reported as removed; null means <paramref name="model"/>'s.
    /// </param>
    public ImportWriteCounts WriteDefinitions(string directory, IEnumerable<GeneratedFile> files, ImportedEventModel model,
        IReadOnlyCollection<string>? boardSlices)
        => WriteDefinitions(directory, files, model, boardSlices, null);

    /// <inheritdoc cref="WriteDefinitions(string, IEnumerable{GeneratedFile}, ImportedEventModel, IReadOnlyCollection{string})"/>
    /// <param name="boardChapters">
    /// Every chapter on the whole board, so a definition of a chapter the board file does not have is reported once, as
    /// <c>chapter-not-on-board</c> (bobcat#1025); null means <paramref name="model"/>'s.
    /// </param>
    public ImportWriteCounts WriteDefinitions(string directory, IEnumerable<GeneratedFile> files, ImportedEventModel model,
        IReadOnlyCollection<string>? boardSlices, IReadOnlyCollection<string>? boardChapters)
    {
        var index = IndexOf(directory);
        var chapters = boardChapters ?? model.Slices.Select(x => x.Chapter).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var board = (boardSlices ?? model.Slices.Select(ImportMerge.SliceName).ToList()).ToHashSet(StringComparer.Ordinal);
        var targets = new HashSet<string>(StringComparer.Ordinal);

        var counts = writeEach(directory, files, (file, path, relative) =>
        {
            targets.Add(Path.GetFullPath(path));

            if (!File.Exists(path))
            {
                var content = ImportMerge.WithoutDeclaredSlices(file.Content, index, out var skipped);
                foreach (var slice in skipped)
                {
                    var line = $"Left slice {slice} out of {relative}: another definition already declares it.";
                    Lines.Add(line);
                    Callouts.Add(new ImportCallout(slice, ImportCalloutCodes.SliceDeclaredElsewhere, [], line, null)
                    {
                        File = index.FilesDeclaringSlice(slice).FirstOrDefault(),
                    });
                }

                return content is null ? Outcome.Skipped : write(path, content, index);
            }

            var declared = ImportMerge.DeclaredSlices(CSharpSyntaxTree.ParseText(file.Content, ImportMerge.Parse).GetCompilationUnitRoot())
                .ToHashSet(StringComparer.Ordinal);
            var slices = model.Slices.Where(x => declared.Contains(ImportMerge.SliceName(x))).ToList();

            var result = ImportMerge.MergeDefinition(File.ReadAllText(path), file.Content, slices, path, index, board, chapters);
            return merged(path, relative, result, index, "declaration", "declarations");
        });

        // A definition the import wrote once and did not write to now, such as one for a chapter the board no
        // longer has: its slices are compared against the board too. Report only, and never with --force.
        if (!force)
        {
            foreach (var other in index.ImportedDefinitionFiles.Where(x => !targets.Contains(x)).Order(StringComparer.Ordinal))
            {
                Callouts.AddRange(ImportMerge.SlicesRemovedOnBoard(File.ReadAllText(other), other, board, chapters));
            }
        }

        return counts;
    }

    private enum Outcome
    {
        Written,
        Merged,
        Kept,
        Skipped
    }

    private ImportWriteCounts writeEach(string directory, IEnumerable<GeneratedFile> files, Func<GeneratedFile, string, string, Outcome> merge)
    {
        int written = 0, merged = 0, kept = 0;
        foreach (var file in files)
        {
            var relative = file.Path.Replace('/', Path.DirectorySeparatorChar);
            var path = Path.Combine(directory, relative);

            if (force)
            {
                // --force keeps its meaning: overwrite, as the import always did
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, file.Content); // UTF-8 without a BOM
                Files.Add(new ImportedFile(path, "write"));
                written++;
                continue;
            }

            switch (merge(file, path, relative))
            {
                case Outcome.Written:
                    Files.Add(new ImportedFile(path, "write"));
                    written++;
                    break;
                case Outcome.Merged:
                    // merged() recorded the file it wrote, which may be another than this path
                    merged++;
                    break;
                case Outcome.Kept:
                    Files.Add(new ImportedFile(path, "kept"));
                    kept++;
                    break;
            }
        }

        return new ImportWriteCounts(written, merged, kept);
    }

    /// <summary>
    /// bobcat#888: before anything is written, every type the import generates that the project already declares,
    /// but only in another namespace than the generated file's, so the files that name it can <c>using</c> it.
    /// </summary>
    private void noteDeclaredElsewhere(IEnumerable<GeneratedFile> files, SourceIndex index)
    {
        foreach (var file in files)
        {
            var root = CSharpSyntaxTree.ParseText(file.Content, ImportMerge.Parse).GetCompilationUnitRoot();
            foreach (var type in ImportMerge.TopLevelTypes(root))
            {
                var name = type.Identifier.ValueText;
                var declared = index.TypesNamed(name);
                if (declared.Count == 0) continue;

                var namespaces = declared.Select(x => ImportMerge.NamespaceOf(x.Declaration)).Distinct(StringComparer.Ordinal).ToList();
                if (namespaces.Contains(ImportMerge.NamespaceOf(type), StringComparer.Ordinal) || namespaces.Count != 1) continue;

                _elsewhere.TryAdd(name, namespaces[0]);
            }
        }
    }

    private Outcome write(string path, string content, SourceIndex index)
    {
        content = ImportMerge.WithUsingsFor(content, _elsewhere);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content); // UTF-8 without a BOM
        index.Update(path, content);
        return Outcome.Written;
    }

    private Outcome merged(string path, string relative, ImportMerge.Result result, SourceIndex index, string singular, string plural)
    {
        Callouts.AddRange(result.Callouts);
        if (result.Content is null) return Outcome.Kept;

        var content = ImportMerge.WithUsingsFor(result.Content, _elsewhere);
        File.WriteAllText(path, content);
        index.Update(path, content);
        Files.Add(new ImportedFile(path, "merge"));
        Lines.Add(result.Description is { } description
            ? $"Added {description} to {relative}."
            : $"Added {result.Added.Count} {(result.Added.Count == 1 ? singular : plural)} to {relative}: {string.Join(", ", result.Added)}.");
        return Outcome.Merged;
    }
}
