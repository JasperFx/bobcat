using Bobcat.Review;
using Spectre.Console;

namespace Bobcat.Console.Specs;

/// <summary>
/// bobcat#967: <c>bobcat preview</c> from the review model the generator writes into the spec assembly.
/// The assembly is read, never loaded or run, so no host starts and nothing needs a database.
/// </summary>
internal static class SpecReviewPreview
{
    /// <summary>The spec assembly beside the test host the build produced.</summary>
    public static string AssemblyPathOf(SpecProject project) => AssemblyPathOf(project.HostPath);

    // The apphost is the assembly name with no extension (".exe" on Windows), and an assembly name may
    // itself have dots in it, so only ".exe" is ever stripped
    internal static string AssemblyPathOf(string hostPath)
        => (hostPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? hostPath[..^4] : hostPath) + ".dll";

    /// <summary>
    /// The project's review, filtered by the selection flags, or null when its build carries none (a
    /// generator from before bobcat#967), in which case the caller falls back to the host's own preview.
    /// </summary>
    public static SpecReviewDocument? Read(SpecProject project, SpecInput input)
    {
        var document = SpecReviews.ReadFile(AssemblyPathOf(project));
        if (document is null) return null;

        document.Specs = document.Specs.Where(spec => Selected(spec, input)).ToList();
        return document;
    }

    /// <summary>
    /// The selection flags <c>bobcat run</c> takes, applied to the review: a repeated flag is an OR, different
    /// flags AND; a feature or scenario title contains the text, a coordinate is named whole, ignoring case.
    /// </summary>
    public static bool Selected(SpecReviewSpec spec, SpecInput input)
    {
        static bool matches(IEnumerable<string> wanted, string? value)
        {
            var list = wanted.ToList();
            return list.Count == 0 || value is not null && list.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        }

        // A feature or scenario title is searched, as `bobcat run` searches it; a coordinate is named whole
        static bool contains(IEnumerable<string> wanted, string value)
        {
            var list = wanted.ToList();
            return list.Count == 0 || list.Any(x => value.Contains(x, StringComparison.OrdinalIgnoreCase));
        }

        return contains(input.FeatureFlag, spec.Feature)
               && contains(input.ScenarioFlag, spec.Scenario)
               && matches(input.SliceFlag, spec.Slice)
               && matches(input.ChapterFlag, spec.Chapter)
               && matches(input.DomainFlag, spec.Domain)
               && matches(input.PatternFlag, spec.Pattern)
               && matches(input.RuleFlag, spec.Rule);
    }

    public static int Render(SpecReviewDocument document, SpecInput input, bool tree = false)
    {
        var snapshots = SpecSnapshots.Read(document.ProjectDirectory);

        SpecReviewText.Render(AnsiConsole.Console, document, snapshots, tree);
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(SpecReviewTally.Of([document]).Describe())}[/]");
        AnsiConsole.MarkupLine("[dim]Read from the build; nothing was run. Values in [cyan]cyan[/]; an expression in [yellow]yellow[/] is shown as written.[/]");

        if (input.HtmlFlag is { Length: > 0 } html)
        {
            if (Bobcat.Ui.ResultsPages.ReviewPage.Template() is not { } template)
            {
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(Bobcat.Ui.ResultsPages.ReviewPage.NotEmbeddedMessage)}[/]");
                return 1;
            }

            var path = html.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || html.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)
                ? html
                : Path.Combine(html, "specifications.html");
            var page = Bobcat.Ui.ResultsPages.ReviewPage.Write(template, path,
                SpecProjectSpecifications.Payload([document], document.ProjectDirectory is { } directory ? [directory] : []));
            AnsiConsole.MarkupLine($"[green]Wrote[/] {Markup.Escape(page)}");
        }

        if (input.DocsFlag is { Length: > 0 } docs)
        {
            var directory = Path.GetFullPath(docs);
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, "specifications.md");
            File.WriteAllText(file, SpecReviewText.ToMarkdown([document], snapshots));
            AnsiConsole.MarkupLine($"[green]Wrote[/] {Markup.Escape(file)}");
        }

        return 0;
    }
}
