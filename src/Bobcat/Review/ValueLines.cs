using System.Text;

namespace Bobcat.Review;

/// <summary>
/// bobcat#979: a long <c>values</c> cell — <c>Email: "ada@example.com", RoomNumber: 101, CheckIn: 2026-09-10, …</c> —
/// broken into one line per member for a reader, so it no longer wraps mid-value.
/// </summary>
/// <remarks>
/// <para>
/// <b>Presentation only.</b> The cell's text stays one line in the review document, the run's record and the agent
/// text, where the compact form is what a machine reads; <c>bobcat preview</c> and the UI break it as they show it.
/// The UI's <c>valueLines</c> (<c>src/lib/valueLines.ts</c>) is the same rule.
/// </para>
/// <para>
/// A cell breaks only past <see cref="BreakAt"/> characters, and only between members: at a <c>, </c> outside
/// quotes, parentheses, brackets and braces, where what follows is a member's name and a colon. A trailing
/// <c>tagged […]</c> takes a line of its own. An expression shown as written (<c>nightlyRate * (@out.DayNumber -
/// @in.DayNumber)</c>) stays whole on its member's line.
/// </para>
/// </remarks>
public static class ValueLines
{
    /// <summary>The length past which a values cell is broken into one line per member.</summary>
    public const int BreakAt = 60;

    /// <summary>The cell's lines: the cell itself when it is short or has one member.</summary>
    public static IReadOnlyList<string> Of(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [text ?? ""];
        if (text.Length <= BreakAt) return [text];

        var lines = new List<string>();
        var start = 0;
        var depth = 0;
        var quoted = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '\\') i++;
                else if (c == '"') quoted = false;
                continue;
            }

            switch (c)
            {
                case '"':
                    quoted = true;
                    continue;
                case '(' or '[' or '{':
                    depth++;
                    continue;
                case ')' or ']' or '}':
                    depth--;
                    continue;
            }

            if (depth != 0) continue;

            if (c == ',' && i + 1 < text.Length && text[i + 1] == ' ' && opensMember(text, i + 2))
            {
                lines.Add(text.Substring(start, i - start + 1));
                start = i + 2;
                i++;
            }
            else if (c == ' ' && string.CompareOrdinal(text, i, " tagged ", 0, 8) == 0 && i > start)
            {
                lines.Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }

        lines.Add(text.Substring(start));
        return lines.Count < 2 ? [text] : lines;
    }

    /// <summary>The cell with its lines joined by <paramref name="separator"/>.</summary>
    public static string Join(string? text, string separator) => string.Join(separator, Of(text));

    // A member's name (dotted for a nested path) and a colon: "CheckIn: ", "Address.City: "
    private static bool opensMember(string text, int at)
    {
        var i = at;
        if (i >= text.Length || !(char.IsLetter(text[i]) || text[i] == '_')) return false;

        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.')) i++;
        return i + 1 < text.Length && text[i] == ':' && text[i + 1] == ' ';
    }
}
