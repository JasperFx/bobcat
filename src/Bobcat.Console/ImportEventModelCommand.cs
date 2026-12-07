using System.Text;
using System.Text.Json;
using Bobcat.EventModel;
using Bobcat.EventModel.Emlang;
using Bobcat.Monitoring;
using JasperFx.CommandLine;

namespace Bobcat.Console;

public class ImportEventModelInput
{
    [Description("An emlang model (YAML), or an eventmodelers.ai export (a board backup or config.json)")]
    public string FilePath { get; set; } = string.Empty;

    [Description("Model name; defaults to the file name. It is the merge key, so it must match what the code-derived sources call the model")]
    [FlagAlias("model", 'm')]
    public string? ModelFlag { get; set; }

    [Description("Namespace for the generated stubs and definition; defaults to the model name")]
    public string? NamespaceFlag { get; set; }

    [Description("Directory the generated C# is written to, normally the application project: Features/{Chapter}/{Slice}.cs and the definition. Defaults beside the input")]
    [FlagAlias("out", 'o')]
    public string? OutFlag { get; set; }

    [Description("Write one EventModelDefinition for the whole model instead of one per chapter")]
    [FlagAlias("single-definition", true)]
    public bool SingleDefinitionFlag { get; set; }

    [Description("Give each aggregate a strong-typed identifier -- readonly record struct OrderId(Guid Value) in Identities.cs -- and type every Id and {Aggregate}Id member and the definition's IdentifiedBy with it (bobcat#512). Without it an identity is a Guid")]
    [FlagAlias("strong-typed-ids", true)]
    public bool StrongTypedIdsFlag { get; set; }

    [Description("The aggregate a slice decides against, as Slice=Type, which wins over the one inferred from the examples (bobcat#444). Several at once: --aggregate A=Order B=Order B=Customer")]
    // A List, not an array: JasperFx's enumerable flag assigns the List<T> it builds, and a string[]
    // property refused it with "List`1 cannot be converted to String[]", so --aggregate never parsed
    [FlagAlias("aggregate", true)]
    public List<string> AggregateFlag { get; set; } = [];

    [Description("The aggregate whose stream a slice STARTS, as Slice=Type, which wins over the inference (bobcat#454). Its --aggregate overrides are then what it decides against besides")]
    [FlagAlias("starts-stream", true)]
    public List<string> StartsStreamFlag { get; set; } = [];

    [Description("Import only these board chapters, space-separated: --chapter A B. The rest of the board is still read, so an example whose only earlier event comes from a chapter left out is called out (bobcat#454)")]
    [FlagAlias("chapter", true)]
    public List<string> ChapterFlag { get; set; } = [];

    [Description("Write the import to stdout as JSON -- every callout with its stable code, evidence and the flag that settles it, the report, and every file -- for tooling such as Stoat, instead of the text report (bobcat#454)")]
    [FlagAlias("json", true)]
    public bool JsonFlag { get; set; }

    [Description("Overwrite files that already exist. Without it an existing file is merged into: the board's new slices and types are added and nothing already there is changed")]
    public bool ForceFlag { get; set; }

    [Description("Base URL of a run console to push the assembled model to (e.g. http://localhost:5525)")]
    [FlagAlias("url", 'u')]
    public string? UrlFlag { get; set; }
}

/// <summary>
/// <c>bobcat import-event-model &lt;file&gt;</c> — read an emlang model, segment it, and write the
/// design out as <b>C#</b>: stub records with the fields the model names, one file per slice in a
/// folder per chapter (bobcat#441), plus one <c>EventModelDefinition</c> (issues #202, #405, #422).
/// Nothing is overwritten without <c>--force</c>; a re-import merges into the existing files instead, adding
/// the board's new slices and types (<see cref="ImportFileWriter"/>). Writing specifications for the board's
/// examples (<c>--specs</c>) moved to the Wolverine repo with the spec writer (bobcat#744). Optionally pushes the assembled model to a run
/// console, which lives in Stoat since the 2026-09-18 fold; this side is only ever an HTTP client
/// of it.
/// </summary>
/// <remarks>
/// <para>
/// <b>It writes code now, not YAML (issue #405).</b> jasperfx#955 settled that YAML is not an
/// authoring syntax — the only YAML Bobcat reads is the platform's own, on import. So the output
/// is the code the design starts from: specs can be written against the stubs immediately, they
/// are red until the behaviour exists, and a Wolverine <c>scaffold</c> command fills in the
/// slices the model declares but the code does not yet implement.
/// </para>
/// <para>
/// <b>The curated arm is gone.</b> This command no longer reads a curated <c>.emodel.yaml</c>; a
/// file in that shape is refused with a sentence saying where to go instead, which is strictly
/// more use than the "unrecognized" it would otherwise get. <c>EmlangReader</c> and
/// <c>EmlangImport</c> are unchanged — only the writer at the end of the pipe changed.
/// </para>
/// <para>
/// Segmentation is still a set of reported guesses, and a wrong guess is still meant to be a
/// one-line edit rather than a re-import — the difference is that the line is now C#, and
/// <b>nothing regenerates the file</b>, so an edit cannot be clobbered. Every decision lives in
/// <c>Bobcat.EventModel</c> and is unit-tested; what remains here is file and HTTP orchestration,
/// kept deliberately thin (the <c>watch-event-model</c> precedent).
/// </para>
/// </remarks>
[Description("Import an eventmodelers.ai board export as C# stubs and an EventModelDefinition, and optionally push it to a console. Moved to `critterstack import-event-model`; removed in the next release", Name = "import-event-model")]
public class ImportEventModelCommand : JasperFxAsyncCommand<ImportEventModelInput>
{
    public ImportEventModelCommand()
    {
        Usage("Import a board export as C# and summarize the model").Arguments(x => x.FilePath);
    }

    /// <summary>
    /// bobcat#872: the command moved to the critterstack CLI (JasperFx/critterstack#6), with the same flags and the same
    /// <c>--json</c> callout codes. For one release this one still runs as it did, then names the command that replaces
    /// it on standard error, so a <c>--json</c> consumer still reads nothing but the JSON. The release after removes it.
    /// </summary>
    public override async Task<bool> Execute(ImportEventModelInput input)
    {
        var imported = await import(input);
        await System.Console.Error.WriteLineAsync(MovedNotice(input));
        return imported;
    }

    /// <summary>The critterstack verb that replaces this command, and how to install it.</summary>
    public const string ReplacementVerb = "critterstack import-event-model";

    public const string InstallLine = "dotnet tool install -g critterstack";

    /// <summary>
    /// What this command prints after it runs: that it moved, and the critterstack command line that does the same import,
    /// with the flags this run was given.
    /// </summary>
    public static string MovedNotice(ImportEventModelInput input)
        => "bobcat import-event-model has moved to the critterstack CLI and is removed in the next Bobcat release. "
           + "The same import, with the same flags and --json:" + Environment.NewLine
           + "    " + ForwardedCommand(input) + Environment.NewLine
           + "Install it with: " + InstallLine;

    /// <summary>This run's command line, under <see cref="ReplacementVerb"/>.</summary>
    public static string ForwardedCommand(ImportEventModelInput input)
    {
        var arguments = new List<string> { input.FilePath };
        if (input.ModelFlag is { } model) arguments.AddRange(["--model", model]);
        if (input.NamespaceFlag is { } ns) arguments.AddRange(["--namespace", ns]);
        if (input.OutFlag is { } output) arguments.AddRange(["--out", output]);
        if (input.SingleDefinitionFlag) arguments.Add("--single-definition");
        if (input.StrongTypedIdsFlag) arguments.Add("--strong-typed-ids");
        if (input.AggregateFlag.Count > 0) arguments.AddRange(["--aggregate", .. input.AggregateFlag]);
        if (input.StartsStreamFlag.Count > 0) arguments.AddRange(["--starts-stream", .. input.StartsStreamFlag]);
        if (input.ChapterFlag.Count > 0) arguments.AddRange(["--chapter", .. input.ChapterFlag]);
        if (input.JsonFlag) arguments.Add("--json");
        if (input.ForceFlag) arguments.Add("--force");
        if (input.UrlFlag is { } url) arguments.AddRange(["--url", url]);

        return ReplacementVerb + " " + string.Join(' ', arguments.Select(quote));
    }

    private static string quote(string argument)
        => argument.Length > 0 && argument.All(x => char.IsLetterOrDigit(x) || "-_./=:@+,".Contains(x))
            ? argument
            : "'" + argument.Replace("'", "'\\''") + "'";

    private static async Task<bool> import(ImportEventModelInput input)
    {
        // bobcat#850: a directory is an ESDM model split one kind per file; its documents are sniffed as one text
        var directory = Directory.Exists(input.FilePath);
        if (!directory && !File.Exists(input.FilePath))
        {
            System.Console.Error.WriteLine($"No file at {input.FilePath}");
            return false;
        }

        if (directory && esdmFiles(input.FilePath).Count == 0)
        {
            System.Console.Error.WriteLine($"No *.esdm.yaml under {input.FilePath}. A directory is read only as an ESDM model, one kind per file.");
            return false;
        }

        var yaml = directory
            ? string.Join("\n---\n", esdmFiles(input.FilePath).Select(File.ReadAllText))
            : await File.ReadAllTextAsync(input.FilePath);

        // bobcat#454: with --json nothing but the JSON reaches stdout, so a tool can parse it whole
        var run = new ImportRun(input.JsonFlag ? TextWriter.Null : System.Console.Out);

        var imported = EventModelFileSniffer.Sniff(yaml) switch
        {
            EventModelFileKind.Emlang => importEmlang(input, yaml, run),
            EventModelFileKind.EventModelersBoard or EventModelFileKind.EventModelersConfig => importEmlang(input, yaml, run),
            EventModelFileKind.DcbPlayground => importDcb(input, yaml, run),
            EventModelFileKind.Esdm => importEsdm(input, run),
            EventModelFileKind.Curated => refuseCurated(input.FilePath),
            _ => describeUnrecognized(input.FilePath),
        };

        if (imported is null) return false;

        // The layout the stubs were written with, so the pushed model declares every type where the
        // code puts it (bobcat#383)
        var descriptor = ImportedModelMapper.ToDescriptor(imported.Model, imported.Generated.Layout, imported.Generated.Shapes);
        run.Out.WriteLine(
            $"Model '{descriptor.Name}': {descriptor.Slices.Count} slice(s), "
            + $"{descriptor.Slices.Sum(x => x.Specifications.Count)} bound specification(s).");

        // The checkout the stubs were written into is where this half came from (bobcat#532).
        var provenance = CheckoutProvenance.Discover(outDirectoryOf(input));
        var pushed = input.UrlFlag is null || await pushAsync(input.UrlFlag, descriptor, provenance, run.Out);

        if (input.JsonFlag)
        {
            System.Console.WriteLine(ImportJson.Write(imported.Model.Model, run.Callouts, run.Report, run.Files));
        }

        return pushed;
    }

    /// <summary>What one run reports: the text, or with --json the callouts, report and files the JSON carries.</summary>
    private sealed class ImportRun(TextWriter output)
    {
        public TextWriter Out { get; } = output;
        public IReadOnlyList<ImportCallout> Callouts { get; set; } = [];
        public List<string> Report { get; } = [];
        public List<ImportedFile> Files { get; set; } = [];
    }

    /// <summary>
    /// The file exists and is not a board export. Issue #369: this arm used to return null with no
    /// message at all, so the command exited 1 having printed nothing. Naming the shape it wanted
    /// is the whole fix.
    /// </summary>
    private static Imported? describeUnrecognized(string path)
    {
        System.Console.Error.WriteLine(
            $"{path} is not an emlang file. Expected a top-level `slices:` map, each slice a list of "
            + "steps or a map of `steps:` and `tests:`. (An eventmodelers.ai export is a board backup or a config.json; "
            + "a dcb.events Playground model says dcbModelVersion; an ESDM document says apiVersion: schema.esdm.io/….)");
        return null;
    }

    /// <summary>
    /// A curated <c>.emodel.yaml</c>, which this command used to read and no longer does (issue
    /// #405). Refused with somewhere to go, rather than falling through to "unrecognized" — the
    /// file IS an event model and the person is not confused about that, so the useful answer says
    /// what changed and what to do.
    /// </summary>
    private static Imported? refuseCurated(string path)
    {
        System.Console.Error.WriteLine(
            $"{path} is a curated event-model file, which is no longer an authoring format "
            + "(jasperfx#955). The event model is declared in code now: write an "
            + "EventModelDefinition over stub types and register it with "
            + "services.AddEventModel<TDefinition>(). What this command imports is the "
            + "eventmodelers.ai board export, and what it writes is that C#.");
        return null;
    }

    private static Imported? importEmlang(ImportEventModelInput input, string yaml, ImportRun run)
    {
        EmlangBoard board;
        try
        {
            board = EventModelersJsonReader.LooksLikeJson(yaml) ? EventModelersJsonReader.Read(yaml) : EmlangReader.Read(yaml);
        }
        catch (EmlangFormatException e)
        {
            System.Console.Error.WriteLine($"Not readable: {e.Message}");
            return null;
        }

        var model = input.ModelFlag
                    ?? EmlangImport.PascalName(Path.GetFileName(input.FilePath).Split('.')[0]);
        return import(input, run, model, (options, outDirectory) => EventModelImport.Run(board, outDirectory, options));
    }

    /// <summary>
    /// bobcat#849: a dcb.events Playground model, lowered by its own reader (there is nothing to segment), then
    /// written exactly as a board import is. The model is named for the envelope's <c>name</c> unless <c>--model</c> says.
    /// </summary>
    private static Imported? importDcb(ImportEventModelInput input, string json, ImportRun run)
    {
        EmlangImportResult curated;
        try
        {
            // bobcat#935: the names the code already labels resolve to its types before the lowering infers any
            curated = Bobcat.EventModel.Dcb.DcbPlaygroundReader.ToCurated(json, input.ModelFlag, input.NamespaceFlag,
                ImportLabels.Scan(outDirectoryOf(input)));
        }
        catch (EmlangFormatException e)
        {
            System.Console.Error.WriteLine($"Not readable: {e.Message}");
            return null;
        }

        return import(input, run, curated.Model.Model, (options, outDirectory) => EventModelImport.Run(curated, outDirectory, options));
    }

    /// <summary>
    /// bobcat#850: ESDM documents, read-only. A model is usually split one kind per <c>.esdm.yaml</c> file, so the
    /// path may be a directory, in which case every <c>*.esdm.yaml</c> under it is read as one model.
    /// </summary>
    private static Imported? importEsdm(ImportEventModelInput input, ImportRun run)
    {
        EmlangImportResult curated;
        try
        {
            curated = Bobcat.EventModel.Esdm.EsdmReader.ToCurated(esdmFiles(input.FilePath).Select(File.ReadAllText), input.ModelFlag,
                input.NamespaceFlag, ImportLabels.Scan(outDirectoryOf(input)));
        }
        catch (EmlangFormatException e)
        {
            System.Console.Error.WriteLine($"Not readable: {e.Message}");
            return null;
        }

        return import(input, run, curated.Model.Model, (options, outDirectory) => EventModelImport.Run(curated, outDirectory, options));
    }

    /// <summary>The file given, or every <c>*.esdm.yaml</c> under the directory given, in name order.</summary>
    internal static IReadOnlyList<string> esdmFiles(string path)
        => Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*.esdm.yaml", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList()
            : [path];

    private static Imported? import(ImportEventModelInput input, ImportRun run, string model,
        Func<EventModelImportOptions, string, EventModelImportResult> importer)
    {
        IReadOnlyList<AggregateOverride> overrides;
        try
        {
            overrides = input.AggregateFlag.Select(AggregateOverride.Parse)
                .Concat(input.StartsStreamFlag.Select(AggregateOverride.ParseStartsStream))
                .ToList();
        }
        catch (FormatException e)
        {
            System.Console.Error.WriteLine(e.Message);
            return null;
        }

        // --out names a DIRECTORY, the application project's. It may not exist yet: letting
        // File.WriteAllText throw dumped a raw Interop.ThrowExceptionForIoErrno stack AFTER the
        // segmentation report had printed and looked like success (issue #369), so the import creates it
        EventModelImportResult import;
        try
        {
            import = importer(new EventModelImportOptions(
                model, input.NamespaceFlag, overrides, input.ChapterFlag,
                SingleDefinition: input.SingleDefinitionFlag, StrongTypedIds: input.StrongTypedIdsFlag, Force: input.ForceFlag), outDirectoryOf(input));
        }
        catch (ArgumentException e) when (e.ParamName == "chapters")
        {
            System.Console.Error.WriteLine(e.Message.Replace($" (Parameter '{e.ParamName}')", ""));
            return null;
        }

        var result = import.Import;
        run.Callouts = result.Callouts;
        run.Report.AddRange(result.Report);

        foreach (var line in result.Report) run.Out.WriteLine(line);

        // An aggregate that could not be typed is a ⚠ line like any other guess the import reports
        var identities = import.Identities;
        if (identities.Callouts.Count > 0)
        {
            run.Callouts = run.Callouts.Concat(identities.Callouts).ToList();
            foreach (var callout in identities.Callouts)
            {
                run.Out.WriteLine($"⚠ [{callout.Code}] {callout.Message}");
                if (callout.Fix is not null) run.Out.WriteLine($"    {callout.Fix}");
            }
        }

        var outDirectory = outDirectoryOf(input);
        var files = import.Files;
        run.Files = files.Files;

        var stubs = import.Stubs;
        run.Out.WriteLine(
            $"Wrote {stubs.Written} stub file(s) under {Path.Combine(outDirectory, ModelLayout.FeaturesFolder)}"
            + (stubs.Merged > 0 ? $"; merged new types into {stubs.Merged}" : "")
            + (stubs.Kept > 0 ? $"; kept {stubs.Kept} that already have every type the board names (--force overwrites them)." : "."));

        var definitions = import.Definitions;
        run.Out.WriteLine(
            $"Wrote {definitions.Written} event model definition(s)"
            + (definitions.Merged > 0 ? $", merged new slices or roles into {definitions.Merged}" : "")
            + (definitions.Kept > 0 ? $", kept {definitions.Kept}" : "")
            + ": " + string.Join(", ", import.DefinitionFiles.Select(x => x.Path))
            + ". Register them with AddEventModel<T>() (or let Wolverine discover them). The segmentation above is a set of "
            + "guesses, so correct one with an edit rather than a re-import.");

        reportMerge(files, run);

        return new Imported(result.Model, import.Generated);
    }

    /// <summary>What an import produced: the model, and what was written for it — where every type went and with what members.</summary>
    private sealed record Imported(ImportedEventModel Model, CSharpModelWriter.Output Generated);

    /// <summary>
    /// What the additive re-import did: a line per file merged into, and every callout it raised. The
    /// merges are said plainly; what could not be placed, or differs from the board, is a ⚠ line.
    /// </summary>
    private static void reportMerge(ImportFileWriter files, ImportRun run)
    {
        foreach (var line in files.Lines)
        {
            run.Out.WriteLine(line);
            run.Report.Add(line);
        }

        foreach (var callout in files.Callouts.Where(x => !x.Code.StartsWith("merged-", StringComparison.Ordinal)))
        {
            run.Out.WriteLine($"⚠ [{callout.Code}] {callout.Message}");
            if (callout.Fix is not null) run.Out.WriteLine($"    {callout.Fix}");
        }

        run.Callouts = run.Callouts.Concat(files.Callouts).ToList();
    }

    private static string outDirectoryOf(ImportEventModelInput input)
        => Path.GetFullPath(input.OutFlag ?? Path.GetDirectoryName(Path.GetFullPath(input.FilePath))!);

    private static async Task<bool> pushAsync(
        string baseUrl, JasperFx.Events.EventModeling.EventModelDescriptor descriptor,
        CheckoutProvenance? provenance, TextWriter output)
    {
        // The PUT goes to the full endpoint, not the console's base URL — the same trap
        // watch-event-model documents (base URL answers 404, endpoint answers 204).
        var url = $"{baseUrl.TrimEnd('/')}/api/event-model";
        var target = url + provenance?.ToQueryString();
        var json = JsonSerializer.Serialize(descriptor, EventModelWire.Json);

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var response = await client.PutAsync(target, new StringContent(json, Encoding.UTF8, "application/json"));
            if (response.IsSuccessStatusCode)
            {
                output.WriteLine($"Pushed to {url} — open {baseUrl.TrimEnd('/')}/event-model");
                return true;
            }

            System.Console.Error.WriteLine($"{url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return false;
        }
        catch (HttpRequestException e)
        {
            System.Console.Error.WriteLine($"Could not reach {url}: {e.Message}");
            return false;
        }
    }
}
