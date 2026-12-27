using System.Globalization;
using System.Text;
using Spectre.Console;

namespace Bobcat.Review;

/// <summary>How much of a review was read from source, and how much could not be.</summary>
public sealed record SpecReviewTally(int Specifications, int Pending, int Steps, int UnreadableSteps)
{
    public int ReadSteps => Steps - UnreadableSteps;

    public static SpecReviewTally Of(IEnumerable<SpecReviewDocument> documents)
    {
        var specs = documents.SelectMany(x => x.Specs).ToList();
        var steps = specs.SelectMany(x => x.Steps).ToList();
        return new SpecReviewTally(specs.Count, specs.Count(x => x.Pending), steps.Count, steps.Count(x => x.Unreadable.Count > 0));
    }

    public string Describe()
    {
        var share = Steps == 0 ? 100 : ReadSteps * 100.0 / Steps;
        var sentence = $"{Specifications} specification(s), {Steps} step(s): {ReadSteps} read from source "
                       + $"({share.ToString("0.#", CultureInfo.InvariantCulture)}%), {UnreadableSteps} with an expression shown as written";
        return Pending > 0 ? sentence + $", {Pending} pending" : sentence;
    }
}

/// <summary>
/// bobcat#967: a review rendered for a terminal and as Markdown. Grouped by feature, then by rule, in source
/// order; no verdicts and no timings, because nothing ran.
/// </summary>
public static class SpecReviewText
{
    /// <summary>The specs of a document in reading order: by feature, then by rule (none first), then by where they are.</summary>
    public static IEnumerable<IGrouping<string, SpecReviewSpec>> ByFeature(SpecReviewDocument document)
        => document.Specs
            .OrderBy(x => x.Feature, StringComparer.Ordinal)
            .ThenBy(x => x.Rule ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.File, StringComparer.Ordinal)
            .ThenBy(x => x.Line)
            .GroupBy(x => x.Feature);

    // ---- terminal ------------------------------------------------------------------------------

    public static void Render(IAnsiConsole console, SpecReviewDocument document, IReadOnlyDictionary<string, SpecSnapshot>? snapshots = null)
    {
        foreach (var feature in ByFeature(document))
        {
            var first = feature.First();
            var about = new[] { first.Slice is { } slice && slice != feature.Key ? "slice " + slice : null, first.Pattern, first.Chapter is { } chapter ? "chapter " + chapter : null }
                .Where(x => x is not null).ToList();

            console.WriteLine();
            console.MarkupLine($"[bold]Feature: {Markup.Escape(feature.Key)}[/]" + (about.Count > 0 ? $" [dim]({Markup.Escape(string.Join(" · ", about))})[/]" : ""));

            string? rule = null;
            foreach (var spec in feature)
            {
                if (spec.Rule is { } specRule && specRule != rule)
                {
                    console.MarkupLine($"  [bold]Rule:[/] {Markup.Escape(specRule)}");
                    rule = specRule;
                }

                var where = spec.File.Length > 0 ? $" [dim]{Markup.Escape(spec.File)}:{spec.Line}[/]" : "";
                console.MarkupLine(spec.Pending
                    ? $"  [yellow]◌ {Markup.Escape(spec.Scenario)} (pending)[/]{where}"
                    : $"  [blue]○[/] {Markup.Escape(spec.Scenario)}{where}");

                foreach (var example in spec.Examples) console.MarkupLine($"      [dim]example {Markup.Escape(example)}[/]");
                foreach (var step in spec.Steps) renderStep(console, step, "      ");

                if (spec.Steps.Any(x => x.Unreadable.Count > 0) && snapshots is not null && snapshots.TryGetValue(spec.Id, out var snapshot))
                {
                    var current = snapshot.IsCurrentFor(spec);
                    console.MarkupLine(current
                        ? $"      [dim]as it last ran, {snapshot.At.ToLocalTime():yyyy-MM-dd HH:mm} — the source has not changed since[/]"
                        : $"      [yellow]as it last ran, {snapshot.At.ToLocalTime():yyyy-MM-dd HH:mm} — stale: the source has changed since[/]");
                    foreach (var step in snapshot.Steps) renderStep(console, step, "        ", dim: true);
                }
            }
        }

        console.WriteLine();
    }

    private static void renderStep(IAnsiConsole console, SpecReviewStep step, string indent, bool dim = false)
    {
        var pad = indent + new string(' ', 2 * step.Depth);
        var keyword = step.Keyword.Length > 0 ? step.Keyword : step.Kind;
        var label = keyword.Length > 0 ? $"[dim]{Markup.Escape(keyword.PadRight(5))}[/] " : "";
        var text = dim ? $"[dim]{Markup.Escape(step.Text)}[/]" : markupOf(step);
        console.MarkupLine(step.Origin == "marker" ? $"{pad}{label}[italic]{Markup.Escape(step.Text)}[/]" : pad + label + text);

        if (step.Grid is { } grid)
        {
            var table = new Table().Border(TableBorder.Rounded);
            foreach (var column in grid.Columns) table.AddColumn(Markup.Escape(column));
            // bobcat#979: a long values cell reads one member per line
            foreach (var row in grid.Rows) table.AddRow(row.Select(x => Markup.Escape(ValueLines.Join(x, "\n"))).ToArray());
            console.Write(new Padder(table).Padding(pad.Length + 6, 0, 0, 0));
        }

        if (step.Table is { } constant)
        {
            foreach (var line in constant.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0))
                console.MarkupLine($"{pad}      [dim]{Markup.Escape(line)}[/]");
        }
    }

    // Values in cyan, an expression the generator could not follow in yellow
    private static string markupOf(SpecReviewStep step)
    {
        var text = step.Text;
        var spans = step.Values
            .Where(x => x.Length == 2 && x[0] >= 0 && x[0] + x[1] <= text.Length)
            .OrderBy(x => x[0])
            .ToList();

        var sb = new StringBuilder();
        var at = 0;
        foreach (var span in spans)
        {
            if (span[0] < at) continue;
            sb.Append(Markup.Escape(text.Substring(at, span[0] - at)));
            var value = text.Substring(span[0], span[1]);
            var unreadable = step.Unreadable.Any(u => value.Contains(u, StringComparison.Ordinal));
            sb.Append(unreadable ? "[yellow]" : "[cyan]").Append(Markup.Escape(value)).Append("[/]");
            at = span[0] + span[1];
        }

        sb.Append(Markup.Escape(text.Substring(at)));
        return sb.ToString();
    }

    // ---- Markdown ------------------------------------------------------------------------------

    public static string ToMarkdown(IEnumerable<SpecReviewDocument> documents, IReadOnlyDictionary<string, SpecSnapshot>? snapshots = null)
    {
        var list = documents.ToList();
        var sb = new StringBuilder();
        sb.AppendLine("# Specifications").AppendLine();
        sb.AppendLine($"_{SpecReviewTally.Of(list).Describe()}. Read from the build; nothing was run._").AppendLine();

        foreach (var document in list)
        {
            if (list.Count > 1) sb.AppendLine($"## {document.Assembly}").AppendLine();

            foreach (var feature in ByFeature(document))
            {
                var first = feature.First();
                sb.AppendLine($"{(list.Count > 1 ? "###" : "##")} {escape(feature.Key)}").AppendLine();
                var about = new[] { first.Slice is { } slice ? "Slice: " + slice : null, first.Pattern is { } p ? "Pattern: " + p : null, first.Chapter is { } c ? "Chapter: " + c : null, first.Domain is { } d ? "Domain: " + d : null }
                    .Where(x => x is not null).ToList();
                if (about.Count > 0) sb.AppendLine("_" + escape(string.Join(" · ", about)) + "_").AppendLine();

                string? rule = null;
                foreach (var spec in feature)
                {
                    if (spec.Rule is { } specRule && specRule != rule)
                    {
                        sb.AppendLine($"**Rule:** {escape(specRule)}").AppendLine();
                        rule = specRule;
                    }

                    sb.Append($"#### {escape(spec.Scenario)}");
                    if (spec.Pending) sb.Append(" _(pending)_");
                    sb.AppendLine().AppendLine();
                    if (spec.File.Length > 0) sb.AppendLine($"<small>`{spec.File}:{spec.Line}`</small>").AppendLine();

                    if (spec.Examples.Count > 0)
                    {
                        sb.AppendLine("Examples:").AppendLine();
                        foreach (var example in spec.Examples) sb.AppendLine($"- `{example}`");
                        sb.AppendLine();
                    }

                    markdownSteps(sb, spec.Steps);

                    if (spec.Steps.Any(x => x.Unreadable.Count > 0) && snapshots is not null && snapshots.TryGetValue(spec.Id, out var snapshot))
                    {
                        sb.AppendLine(snapshot.IsCurrentFor(spec)
                            ? $"> As it last ran ({snapshot.At:yyyy-MM-dd HH:mm} UTC); the source has not changed since:"
                            : $"> As it last ran ({snapshot.At:yyyy-MM-dd HH:mm} UTC). **Stale: the source has changed since.**");
                        sb.AppendLine();
                        markdownSteps(sb, snapshot.Steps);
                    }
                }
            }
        }

        return sb.ToString();
    }

    private static void markdownSteps(StringBuilder sb, IEnumerable<SpecReviewStep> steps)
    {
        foreach (var step in steps)
        {
            var indent = new string(' ', 2 * step.Depth);
            var keyword = step.Keyword.Length > 0 ? step.Keyword : step.Kind;
            // A value spanning lines follows the sentence as a fenced block (bobcat#1007)
            var sentence = StepTemplateSyntax.SentenceOf(step.Text, out var block);
            var text = step.Origin == "marker" ? "_" + escape(sentence) + "_" : escape(sentence);
            sb.AppendLine($"{indent}- {(keyword.Length > 0 ? "**" + keyword + "** " : "")}{text}");

            if (block is not null)
            {
                var fence = new string('`', Math.Max(3, longestBackticks(block) + 1));
                sb.AppendLine().AppendLine($"{indent}  {fence}");
                foreach (var line in block.Split('\n')) sb.AppendLine($"{indent}  {line.TrimEnd()}".TrimEnd());
                sb.AppendLine($"{indent}  {fence}").AppendLine();
            }

            if (step.Grid is { } grid)
            {
                sb.AppendLine();
                sb.AppendLine($"{indent}  | {string.Join(" | ", grid.Columns.Select(cell))} |");
                sb.AppendLine($"{indent}  | {string.Join(" | ", grid.Columns.Select(_ => "---"))} |");
                foreach (var row in grid.Rows) sb.AppendLine($"{indent}  | {string.Join(" | ", row.Select(cell))} |");
                sb.AppendLine();
            }

            if (step.Table is { } table)
            {
                sb.AppendLine().AppendLine($"{indent}  ```");
                foreach (var line in table.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0)) sb.AppendLine($"{indent}  {line}");
                sb.AppendLine($"{indent}  ```").AppendLine();
            }
        }

        sb.AppendLine();
    }

    private static int longestBackticks(string text)
        => System.Text.RegularExpressions.Regex.Matches(text, "`+").Select(m => m.Length).DefaultIfEmpty(0).Max();

    // bobcat#979: a long values cell reads one member per line
    private static string cell(string value) => string.Join("<br>", ValueLines.Of(value).Select(x => escape(x).Replace("|", "\\|")));

    private static string escape(string value)
        => value.Replace("\\", "\\\\").Replace("*", "\\*").Replace("_", "\\_").Replace("<", "&lt;").Replace(">", "&gt;").Replace("`", "\\`");
}
