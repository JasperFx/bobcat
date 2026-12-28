using Bobcat.EventModel.Emlang;

namespace Bobcat.EventModel;

/// <summary>What <c>import-event-model</c> was asked for, past the board itself.</summary>
/// <param name="Model">The model name, which is also the default namespace.</param>
/// <param name="Namespace">The namespace for the stubs and definitions, or null for the model name.</param>
/// <param name="Overrides"><c>--aggregate</c> and <c>--starts-stream</c>, which win over the inference.</param>
/// <param name="Chapters"><c>--chapter</c>: import only these; empty imports every chapter.</param>
/// <param name="SingleDefinition"><c>--single-definition</c>: one definition for the model instead of one per chapter.</param>
/// <param name="StrongTypedIds"><c>--strong-typed-ids</c>: an identity type per aggregate.</param>
/// <param name="Force"><c>--force</c>: overwrite what exists instead of merging into it.</param>
public sealed record EventModelImportOptions(
    string Model,
    string? Namespace = null,
    IReadOnlyList<AggregateOverride>? Overrides = null,
    IReadOnlyList<string>? Chapters = null,
    bool SingleDefinition = false,
    bool StrongTypedIds = false,
    bool Force = false)
{
    /// <summary>
    /// The command named in the header of every file the import writes (bobcat#894), so a file says which tool wrote
    /// it: <c>critterstack import-event-model</c> when critterstack runs the import. <see cref="CSharpModelWriter.DefaultCommandName"/>
    /// when not set. A re-import recognises its own files whichever command wrote them.
    /// </summary>
    public string CommandName { get; init; } = CSharpModelWriter.DefaultCommandName;

    /// <summary>
    /// What the code already calls the board's titles (bobcat#935). Null, the default, reads the
    /// <c>[EventModelLabel]</c> attributes of the C# already under the output directory
    /// (<see cref="ImportLabels.Scan"/>); a caller holding an assembled model can add its labels with
    /// <see cref="ImportLabels.With"/>. <see cref="ImportLabels.None"/> resolves nothing.
    /// </summary>
    public ImportLabels? Labels { get; init; }
}

/// <summary>Everything one import decided and wrote, for the command's report and its <c>--json</c>.</summary>
public sealed record EventModelImportResult(
    EmlangImportResult Import,
    StrongTypedIds Identities,
    CSharpModelWriter.Output Generated,
    IReadOnlyList<GeneratedFile> DefinitionFiles,
    ImportFileWriter Files,
    ImportWriteCounts Stubs,
    ImportWriteCounts Definitions)
{
    /// <summary>Every callout, in the order the command reports them: the segmentation's, the identities', the merge's.</summary>
    public IReadOnlyList<ImportCallout> Callouts
        => Import.Callouts.Concat(Identities.Callouts).Concat(Files.Callouts).ToList();

    /// <summary>The text report: the segmentation, then a line per file merged into.</summary>
    public IReadOnlyList<string> Report => Import.Report.Concat(Files.Lines).ToList();
}

/// <summary>
/// The whole of <c>import-event-model</c> past reading the file: segment the board, write the C#, and merge
/// it into what <paramref name="outDirectory"/> already holds. The command is this plus its console report
/// and the <c>--url</c> push, so a test of this is a test of what the command writes (bobcat#760's golden
/// files, which the docs include).
/// </summary>
public static class EventModelImport
{
    /// <exception cref="ArgumentException">A <c>--chapter</c> names no chapter on the board (<c>ParamName</c> "chapters").</exception>
    public static EventModelImportResult Run(EmlangBoard board, string outDirectory, EventModelImportOptions options)
    {
        var chapters = options.Chapters ?? [];

        // bobcat#935: a board in the domain's language lands on the types the code already labels with its titles
        var labels = options.Labels ?? ImportLabels.Scan(outDirectory);
        var result = EmlangImport.ToCurated(board, options.Model, options.Namespace, options.Overrides ?? [], chapters, labels);

        // A slice the board moved to a chapter left out is still on the board, so an import of some chapters
        // compares the definitions against the whole board's slice names (slice-removed-on-board)
        var boardSlices = chapters.Count == 0
            ? null
            : EmlangImport.ToCurated(board, options.Model, options.Namespace, null, null, labels).Model.Slices.Select(ImportMerge.SliceName).ToList();

        // The chapters likewise, every one the file has: a chapter left empty is still on the board (bobcat#1025)
        return write(result, boardSlices, board.Chapters.Select(x => x.ChapterTitle).ToList(), outDirectory, options);
    }

    /// <summary>
    /// The same import over a model a reader lowered itself (a dcb.events Playground model, bobcat#849): nothing to
    /// segment or infer, so the C# is written from <paramref name="curated"/> as it is. <c>--chapter</c> keeps the
    /// slices of the named chapters.
    /// </summary>
    /// <exception cref="ArgumentException">A <c>--chapter</c> names no chapter of the model (<c>ParamName</c> "chapters").</exception>
    public static EventModelImportResult Run(EmlangImportResult curated, string outDirectory, EventModelImportOptions options)
    {
        curated = applyOverrides(curated, options.Overrides ?? []);

        var chapters = options.Chapters ?? [];
        if (chapters.Count == 0) return write(curated, null, null, outDirectory, options);

        var known = curated.Model.Slices.Select(x => x.Chapter).OfType<string>().Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var unknown = chapters.Where(x => !known.Contains(x, StringComparer.Ordinal)).ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException(
                $"No chapter named {string.Join(", ", unknown.Select(x => $"'{x}'"))}. The model has: {string.Join(", ", known)}",
                "chapters");
        }

        var whole = curated.Model;
        var narrowed = new ImportedEventModel
        {
            Schema = whole.Schema,
            Model = whole.Model,
            Namespace = whole.Namespace,
            Slices = whole.Slices.Where(x => x.Chapter is { } chapter && chapters.Contains(chapter, StringComparer.Ordinal)).ToList(),
            EventStreams = whole.EventStreams,
            Tags = whole.Tags,
        };

        var result = new EmlangImportResult(narrowed, curated.Report) { Callouts = curated.Callouts, Board = curated.Board };
        return write(result, whole.Slices.Select(ImportMerge.SliceName).ToList(), known, outDirectory, options);
    }

    /// <summary>
    /// <c>--aggregate</c> and <c>--starts-stream</c> over a reader-lowered model: the flag states the slice's aggregate
    /// outright, and the callout that asked for it goes (bobcat#850, where ESDM says which aggregate but never
    /// whether a command starts its stream).
    /// </summary>
    private static EmlangImportResult applyOverrides(EmlangImportResult curated, IReadOnlyList<AggregateOverride> overrides)
    {
        if (overrides.Count == 0) return curated;

        var callouts = curated.Callouts.ToList();
        var report = curated.Report.ToList();
        foreach (var @override in overrides)
        {
            var slice = curated.Model.Slices.FirstOrDefault(x => x.Name == @override.Slice);
            if (slice is null)
            {
                report.Add($"⚠ --aggregate {@override.Slice}={@override.Aggregate}: no slice is named '{@override.Slice}', so it changes nothing.");
                continue;
            }

            var aggregate = CSharpModelWriter.Identifiers.Sanitize(@override.Aggregate);
            if (@override.StartsStream)
            {
                slice.StartsStream = aggregate;
                slice.Aggregates.Remove(aggregate);
            }
            else
            {
                slice.StartsStream = null;
                slice.Aggregates.Clear();
                slice.Aggregates.Add(aggregate);
            }

            slice.Inferred.Clear();
            slice.Callouts.Clear();
            callouts.RemoveAll(x => x.Slice == slice.Name && x.Code is ImportCalloutCodes.StreamStartUnknown or ImportCalloutCodes.InferredAgainst
                or ImportCalloutCodes.InferredStreamStart or ImportCalloutCodes.MissingAggregate);
            report.Add(@override.StartsStream
                ? $"slice '{slice.Name}': starts the {aggregate} stream (--starts-stream)."
                : $"slice '{slice.Name}': decides against {aggregate} (--aggregate).");
        }

        return new EmlangImportResult(curated.Model, report) { Callouts = callouts, Board = curated.Board };
    }

    private static EventModelImportResult write(EmlangImportResult result, IReadOnlyList<string>? boardSlices, IReadOnlyList<string>? boardChapters, string outDirectory,
        EventModelImportOptions options)
    {
        var ns = options.Namespace ?? CSharpModelWriter.Identifiers.Sanitize(options.Model);

        var identities = options.StrongTypedIds
            ? StrongTypedIds.For(result.Model, CSharpModelWriter.StubNames(result.Model))
            : StrongTypedIds.None;

        var generated = CSharpModelWriter.Write(result.Model, ns, null, perChapter: !options.SingleDefinition, identities, options.CommandName);

        Directory.CreateDirectory(outDirectory);

        // Nothing is overwritten without --force (bobcat#423): these files are where the design is
        // corrected. An existing file is merged into instead -- the board's new slices and types are
        // added, nothing already there is changed -- so a re-import is additive
        var files = new ImportFileWriter(options.Force);
        var stubs = files.WriteStubs(outDirectory, generated.StubFiles);

        IReadOnlyList<GeneratedFile> definitionFiles = generated.DefinitionFiles.Count > 0
            ? generated.DefinitionFiles
            : [new GeneratedFile($"{options.Model}.cs", generated.Definition)];

        // bobcat#448: one definition per chapter, beside its stubs, each joining the application's model
        var definitions = files.WriteDefinitions(outDirectory, definitionFiles, result.Model, boardSlices, boardChapters);

        return new EventModelImportResult(result, identities, generated, definitionFiles, files, stubs, definitions);
    }
}
