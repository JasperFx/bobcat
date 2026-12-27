using Bobcat.Rendering;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bobcat.Runtime;
using JasperFx.CommandLine;
using Spectre.Console;

namespace Bobcat.Console.Specs;

/// <summary>The flags of <c>bobcat vocabulary</c>. Long-only wherever a first letter would collide (bobcat#785).</summary>
public class VocabularyInput
{
    [Description("The spec project: a .csproj, or a directory holding one. Found from the current directory when omitted")]
    public string Project { get; set; } = "";

    [Description("The target framework to read; the newest the project targets by default")]
    [FlagAlias("framework", true)]
    public string? FrameworkFlag { get; set; }

    [Description("The build configuration")]
    [FlagAlias("configuration", true)]
    public string ConfigurationFlag { get; set; } = "Debug";

    [Description("Use the last build as it is")]
    public bool NoBuildFlag { get; set; }

    [Description("Print the vocabulary as JSON on standard output; everything else goes to standard error")]
    public bool JsonFlag { get; set; }

    [Description("Add each helper's calls, the specifications that call it, and its p95 step duration where a run recorded one")]
    [FlagAlias("usage", true)]
    public bool UsageFlag { get; set; }

    [Description("Only the helpers with one of these keywords (Given, When, Then; case-insensitive): --keyword Given When")]
    [FlagAlias("keyword", true)]
    public IEnumerable<string> KeywordFlag { get; set; } = [];

    [Description("Only the helpers whose class name contains one of these (case-insensitive): --class OrderSteps CustomerSteps")]
    [FlagAlias("class", true)]
    public IEnumerable<string> ClassFlag { get; set; } = [];

    [Description("With --usage: read step durations from the results files in this directory (bobcat run --results) instead of the project's last run")]
    [FlagAlias("results", true)]
    public string? ResultsFlag { get; set; }
}

/// <summary>
/// <c>bobcat vocabulary</c> (bobcat#552) — every step helper a spec project can call: its own, and those
/// of the vocabularies it references. Storyteller's <c>dump-fixtures</c>, for an agent or an analyst
/// choosing a step before writing a new one. <c>bobcat preview</c> shows the specifications; this shows
/// what they are written in.
/// </summary>
/// <remarks>
/// <para>
/// The catalogue is read at compile time by the generator and baked into the spec assembly; this command
/// builds the project and asks its test host for it, the way <c>preview</c> and the spec manifest ask
/// (<c>--list-tests</c> with <see cref="SpecVocabulary.PathVariable"/> set). Nothing runs.
/// </para>
/// <para>
/// <c>--usage</c> adds what the compiler counted (calls, and the test methods that make them) and, where
/// a run recorded step durations, each helper's p95. A helper with no recorded timing shows none.
/// </para>
/// </remarks>
[Description("List the step helpers a spec project can call", Name = "vocabulary")]
public class VocabularyCommand : JasperFxAsyncCommand<VocabularyInput>
{
    public VocabularyCommand()
    {
        Usage("List the vocabulary of the spec project found from the current directory").NoArguments();
        Usage("List a spec project's vocabulary").Arguments(x => x.Project);
    }

    public override async Task<bool> Execute(VocabularyInput input)
    {
        if (input.JsonFlag)
        {
            // Standard output is the document and nothing else, as `run --json` has it
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(System.Console.Error)
            }).WithUsableWidth();
        }

        if (input.ResultsFlag is not null && !input.UsageFlag)
        {
            throw new InvalidUsageException("--results says where --usage reads step durations from; add --usage");
        }

        var project = await SpecProject.ResolveAsync(
            input.Project.Length == 0 ? null : input.Project, input.FrameworkFlag, input.ConfigurationFlag);
        if (!await project.BuildAsync(input.NoBuildFlag)) return false;

        var vocabulary = await VocabularyListing.ReadAsync(project);
        if (vocabulary is null) return false;

        var helpers = VocabularyReport.Filter(vocabulary, input.KeywordFlag.ToList(), input.ClassFlag.ToList());
        if (helpers.Count == 0)
        {
            AnsiConsole.MarkupLine("[red]No helper matches.[/] The classes are:");
            foreach (var type in vocabulary.Helpers.Select(x => x.Class).Distinct().Order(StringComparer.Ordinal))
            {
                AnsiConsole.MarkupLine($"  {Markup.Escape(type)}");
            }

            return false;
        }

        HelperTimings? timings = null;
        if (input.UsageFlag)
        {
            timings = input.ResultsFlag is { Length: > 0 } results
                ? HelperTimings.FromDirectory(Path.GetFullPath(results))
                : HelperTimings.Read(HelperTimings.PathFor(project));
        }

        if (input.JsonFlag)
        {
            System.Console.Out.WriteLine(VocabularyReport.Json(vocabulary.Suite, helpers, input.UsageFlag, timings));
        }
        else
        {
            var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(System.Console.Out) });
            console.Profile.Width = SpecHost.Width();
            VocabularyReport.Write(console, vocabulary.Suite, helpers, input.UsageFlag, timings);
        }

        return true;
    }
}

/// <summary>Asking a spec project's test host for the vocabulary its generator baked in.</summary>
internal static class VocabularyListing
{
    private static readonly string workspace = Path.Combine(Path.GetTempPath(), "bobcat-tool");

    public static async Task<SpecVocabulary?> ReadAsync(SpecProject project, CancellationToken token = default)
    {
        Directory.CreateDirectory(workspace);
        var path = Path.Combine(workspace, $"{project.Name}.{Environment.ProcessId}.vocabulary.json");
        var log = Path.Combine(workspace, $"{project.Name}.vocabulary.log");
        File.Delete(path);

        try
        {
            var environment = new Dictionary<string, string?>
            {
                [SpecVocabulary.PathVariable] = path,

                // A listing publishes nothing, so it has no business reaching for a console
                ["BOBCAT_MONITOR"] = "0"
            };

            var (code, _) = await AnsiConsole.Status().StartAsync($"Listing the vocabulary of {project.Name}…",
                _ => Shell.RunAsync(project.HostPath, ["--list-tests"], environment, log, token));

            if (File.Exists(path)) return SpecVocabulary.Read(path);

            AnsiConsole.MarkupLine(
                $"[red]{Markup.Escape(project.Name)} wrote no vocabulary[/] [dim](the test host exited {code}).[/] "
                + "A spec project writes one from the registration Bobcat.Generators bakes into it, so either its Bobcat "
                + "and Bobcat.Generators packages predate `bobcat vocabulary`, or it declares no test methods, or the host "
                + "did not get as far as loading. The end of its output:");
            foreach (var line in File.ReadLines(log).TakeLast(30)) AnsiConsole.Console.WriteLine(line);
            return null;
        }
        catch (JsonException e)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(project.Name)} wrote a vocabulary that cannot be read:[/] {Markup.Escape(e.Message)}");
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { /* a leftover listing in a temp directory is not worth a failure */ }
        }
    }
}

/// <summary>The vocabulary as a table and as JSON. Pure, so both shapes are tested without a host.</summary>
internal static class VocabularyReport
{
    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

        // The document is read by people too, and a signature is full of angle brackets
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// The helpers with one of <paramref name="keywords"/> (whole word, case-insensitive) and whose class
    /// name contains one of <paramref name="classes"/> (case-insensitive). Several values of one flag OR
    /// and the two flags AND, as <c>bobcat run</c>'s selection flags do; neither given means every helper.
    /// </summary>
    public static IReadOnlyList<VocabularyHelper> Filter(
        SpecVocabulary vocabulary, IReadOnlyList<string> keywords, IReadOnlyList<string> classes)
        => vocabulary.Helpers
            .Where(x => keywords.Count == 0 || keywords.Any(k => string.Equals(k, x.Keyword, StringComparison.OrdinalIgnoreCase)))
            .Where(x => classes.Count == 0 || classes.Any(c => x.Class.Contains(c, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    /// <summary>
    /// What <c>--json</c> prints. <c>usage</c> is on each helper only with <c>--usage</c>; its
    /// <c>p95Ms</c> and <c>samples</c> are absent, never zero, for a helper no run timed. <c>timing</c>
    /// says where the durations came from, and is absent when there are none at all.
    /// </summary>
    public static string Json(string suite, IReadOnlyList<VocabularyHelper> helpers, bool usage, HelperTimings? timings)
    {
        var document = new VocabularyDocument
        {
            Suite = suite,
            Helpers = helpers.Select(x => new HelperDocument
            {
                Id = x.Id,
                Keyword = x.Keyword,
                Text = x.Text,
                Class = x.Class,
                Method = x.Method,
                Kind = x.Kind,
                Signature = x.Signature,
                Returns = x.Returns,
                Parameters = x.Parameters,
                TypeParameters = x.TypeParameters,
                Roles = x.Roles,
                Act = x.Act,
                Trigger = x.Trigger,
                Outcome = x.Outcome,
                Source = x.Source,
                Assembly = x.Assembly,
                Static = x.Static,
                Usage = usage ? usageOf(x, timings) : null
            }).ToList(),
            Timing = usage && timings is { IsEmpty: false }
                ? new TimingDocument { Source = timings.Source, Recorded = timings.Timestamp }
                : null
        };

        return JsonSerializer.Serialize(document, options);
    }

    private static UsageDocument usageOf(VocabularyHelper helper, HelperTimings? timings)
        => new()
        {
            Calls = helper.Calls,
            Specs = helper.Specs,
            P95Ms = timings?.P95(helper.Id),
            Samples = timings?.Samples(helper.Id) is > 0 and var samples ? samples : null
        };

    public static void Write(
        IAnsiConsole console, string suite, IReadOnlyList<VocabularyHelper> helpers, bool usage, HelperTimings? timings)
    {
        foreach (var type in helpers.GroupBy(x => (x.Class, x.Source, x.Assembly)))
        {
            console.WriteLine();
            console.MarkupLine(
                $"[bold]{Markup.Escape(type.Key.Class)}[/] [dim]{Markup.Escape(type.Key.Source == SpecVocabulary.ProjectSource ? "this project" : type.Key.Assembly ?? "a reference")}[/]");

            var table = new Table().Border(TableBorder.Simple);
            table.AddColumn("Keyword");
            table.AddColumn("Step");
            table.AddColumn("Call");

            var roles = type.Any(x => RolesOf(x).Length > 0);
            if (roles) table.AddColumn("Event Model");

            if (usage)
            {
                table.AddColumn(new TableColumn("Calls").RightAligned());
                table.AddColumn(new TableColumn("Specs").RightAligned());
                table.AddColumn(new TableColumn("p95").RightAligned());
            }

            foreach (var helper in type)
            {
                var cells = new List<string>
                {
                    Markup.Escape(helper.Keyword),
                    Markup.Escape(helper.Text),
                    Markup.Escape(helper.Signature)
                };

                if (roles) cells.Add(Markup.Escape(RolesOf(helper)));

                if (usage)
                {
                    cells.Add(helper.Calls.ToString());
                    cells.Add(helper.Specs.ToString());
                    cells.Add(Markup.Escape(Duration(timings?.P95(helper.Id))));
                }

                table.AddRow(cells.ToArray());
            }

            console.Write(table);
        }

        var own = helpers.Count(x => x.Source == SpecVocabulary.ProjectSource);
        console.MarkupLine(
            $"[bold]{helpers.Count} helper{(helpers.Count == 1 ? "" : "s")}[/] [dim]in {Markup.Escape(suite)}: {own} of its own, "
            + $"{helpers.Count - own} from the vocabularies it references.[/]");

        if (!usage) return;

        if (timings is { IsEmpty: false })
        {
            console.MarkupLine(
                $"[dim]p95 is each helper's step duration, from {Markup.Escape(timings.Source)} "
                + $"({timings.Timestamp.ToLocalTime():g}). A helper with none was not timed: nothing has run it, a vocabulary "
                + "method wrote its own step, or only another helper calls it.[/]");
        }
        else
        {
            console.MarkupLine(
                "[dim]No step durations are recorded for this project, so no p95 is shown. `bobcat run` records them; "
                + "`--results <dir>` reads them from a results directory.[/]");
        }
    }

    /// <summary>A helper's Event Model declarations on one line: its roles, then what kind of act, trigger or outcome it is.</summary>
    public static string RolesOf(VocabularyHelper helper)
    {
        var parts = new List<string>();
        foreach (var role in helper.Roles ?? []) parts.Add($"{role.Role}({role.From})");
        if (helper.Act is { } act) parts.Add(act == "Act" ? "act" : $"act: {act}");
        if (helper.Trigger is { } trigger) parts.Add($"trigger: {trigger}");
        if (helper.Outcome is { } outcome) parts.Add($"outcome: {outcome}");
        return string.Join(", ", parts);
    }

    /// <summary>A p95 as a reader says it; empty, never a zero, when nothing was timed.</summary>
    public static string Duration(long? milliseconds) => milliseconds switch
    {
        null => "",
        0 => "<1ms",
        < 1000 => $"{milliseconds}ms",
        _ => $"{milliseconds.Value / 1000.0:0.0}s"
    };

    private sealed class VocabularyDocument
    {
        public string Suite { get; set; } = "";
        public List<HelperDocument> Helpers { get; set; } = new();
        public TimingDocument? Timing { get; set; }
    }

    private sealed class HelperDocument
    {
        public string Id { get; set; } = "";
        public string Keyword { get; set; } = "";
        public string Text { get; set; } = "";
        public string Class { get; set; } = "";
        public string Method { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Signature { get; set; } = "";
        public string? Returns { get; set; }
        public IReadOnlyList<VocabularyParameter> Parameters { get; set; } = [];
        public IReadOnlyList<string>? TypeParameters { get; set; }
        public IReadOnlyList<VocabularyRole>? Roles { get; set; }
        public string? Act { get; set; }
        public string? Trigger { get; set; }
        public string? Outcome { get; set; }
        public string Source { get; set; } = "";
        public string? Assembly { get; set; }
        public bool? Static { get; set; }
        public UsageDocument? Usage { get; set; }
    }

    private sealed class UsageDocument
    {
        public int Calls { get; set; }
        public int Specs { get; set; }
        public long? P95Ms { get; set; }
        public int? Samples { get; set; }
    }

    private sealed class TimingDocument
    {
        public string Source { get; set; } = "";
        public DateTimeOffset Recorded { get; set; }
    }
}
