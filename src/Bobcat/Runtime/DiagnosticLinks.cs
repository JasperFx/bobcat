namespace Bobcat.Runtime;

/// <summary>
/// bobcat#928: the "See &lt;url&gt;" line a run-time message carrying a <c>BOBCATnnn</c> id ends with, pointing at the
/// id's section of the public diagnostics page (the same link the build diagnostic's <c>helpLinkUri</c> carries).
/// </summary>
/// <remarks>
/// The same line as JasperFx's <c>ExceptionHelpLink.AppendTo</c>, written here because the core package takes no
/// JasperFx dependency (#744). The page explains the problem and the fix, and ends with the callout naming the AI
/// skill that covers it; a message links only to that page.
/// </remarks>
internal static class DiagnosticLinks
{
    public const string DocsPage = "https://bobcat.jasperfx.net/diagnostics";

    /// <summary>The section of <see cref="DocsPage"/> for <paramref name="id"/>, such as <c>BOBCAT037</c>.</summary>
    public static string For(string id) => DocsPage + "#" + id.ToLowerInvariant();

    /// <summary><c>See {link}</c> for <paramref name="id"/>.</summary>
    public static string SeeLine(string id) => "See " + For(id);

    /// <summary>
    /// <paramref name="message"/> with <see cref="SeeLine"/> as its last line, unless it already ends with it.
    /// </summary>
    public static string AppendTo(string message, string id)
    {
        var line = SeeLine(id);
        if (message.EndsWith(line, StringComparison.Ordinal)) return message;

        return message.Length == 0 ? line : message.TrimEnd() + Environment.NewLine + line;
    }
}
