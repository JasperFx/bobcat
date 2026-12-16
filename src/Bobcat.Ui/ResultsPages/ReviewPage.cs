using System.Text;

namespace Bobcat.Ui.ResultsPages;

/// <summary>
/// bobcat#967: the specification review as one self-contained page, the Specifications tab without the console.
/// <c>bobcat preview --html</c> writes it from what it read out of a build, with nothing run.
/// </summary>
/// <remarks>
/// Built like the results page (<see cref="ResultsPage"/>): the tab's own Vue components compiled once into a
/// template (<c>vite.config.review.ts</c>, <c>dist-review/review.html</c>) and embedded with <c>EmbedFrontend=true</c>.
/// Writing one is a text substitution of the template's data element, so the tool needs no Node.
/// </remarks>
public static class ReviewPage
{
    /// <summary>The template's manifest resource name, set by Bobcat.Ui.csproj.</summary>
    public const string ResourceName = "Bobcat.Ui.review.html";

    /// <summary>The element the template carries for the specifications, replaced whole.</summary>
    public const string Placeholder = """<script type="application/json" id="bobcat-review">{"suites":[],"searched":[]}</script>""";

    /// <summary>Why there is no template, said once so every caller agrees.</summary>
    public const string NotEmbeddedMessage =
        "This bobcat was built without its web pages, so it cannot write the review page. "
        + "The packed tool always has them; a build from source needs `-p:EmbedFrontend=true` (and Node).";

    /// <summary>The embedded template, or null in a build without <c>EmbedFrontend</c>.</summary>
    public static string? Template()
    {
        using var stream = typeof(ReviewPage).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null) return null;

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The page: <paramref name="template"/> with <paramref name="specificationsJson"/> inlined, the document
    /// <c>GET /api/specifications</c> serves (<see cref="Specifications.ISpecificationSource"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The template has no specifications element.</exception>
    public static string Render(string template, string specificationsJson)
    {
        var index = template.IndexOf(Placeholder, StringComparison.Ordinal);
        if (index < 0) throw new InvalidOperationException("The review page template has no specifications element to fill.");

        // `<` only ever appears inside a JSON string there, so escaped nothing in a step can close the element early
        var element = """<script type="application/json" id="bobcat-review">"""
                      + specificationsJson.Replace("<", "\\u003c", StringComparison.Ordinal)
                      + "</script>";

        return string.Concat(template.AsSpan(0, index), element, template.AsSpan(index + Placeholder.Length));
    }

    /// <summary>Write the page to <paramref name="path"/>; returns its full path.</summary>
    public static string Write(string template, string path, string specificationsJson)
    {
        var page = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        File.WriteAllText(page, Render(template, specificationsJson), new UTF8Encoding(false));
        return page;
    }
}
