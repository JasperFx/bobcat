using System.Text;

namespace Bobcat.Ui.Hosting;

/// <summary>
/// bobcat#899: the theme a console forces on every page it serves — <c>bobcat ui --theme</c>. The
/// page (<c>src/lib/theme.ts</c>) reads it from <c>&lt;meta name="bobcat-theme"&gt;</c>, where it wins
/// over the pick a browser remembers and loses only to the page's own <c>?theme=</c> and to a pick
/// made in that tab.
/// </summary>
public static class UiTheme
{
    /// <summary>The name of the meta element the page reads.</summary>
    public const string MetaName = "bobcat-theme";

    /// <summary>The themes a console can force, in the order the page's switch shows them.</summary>
    public static IReadOnlyList<string> Choices { get; } = ["light", "dark", "system"];

    /// <summary>
    /// The theme <paramref name="value"/> names, lower-cased, or null when it is empty. Anything else
    /// is refused by name rather than ignored: a demo that asked for light and silently got the
    /// remembered dark is the failure this option exists to prevent.
    /// </summary>
    public static string? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var theme = value.Trim().ToLowerInvariant();
        if (Choices.Contains(theme)) return theme;

        throw new ArgumentOutOfRangeException(nameof(value), value,
            $"'{value}' is not a theme; use {string.Join(", ", Choices.Take(Choices.Count - 1))} or {Choices[^1]}.");
    }

    /// <summary>
    /// The page with the theme written into its head, or the page unchanged when no theme is forced
    /// or it has no <c>&lt;/head&gt;</c> to write before.
    /// </summary>
    public static byte[] WriteInto(byte[] page, string? theme)
    {
        if (theme is null) return page;

        var html = Encoding.UTF8.GetString(page);
        var head = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (head < 0) return page;

        var meta = $"""<meta name="{MetaName}" content="{theme}" />""" + "\n  ";
        return Encoding.UTF8.GetBytes(html.Insert(head, meta));
    }
}
