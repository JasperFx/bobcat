// Compiled into Bobcat (the run time's StepText) and linked into Bobcat.Generators (the review's ReviewSteps and the
// BOBCAT027/BOBCAT047 checks), so a template parses the same way in both. Keep it to netstandard2.0 C#: no ranges, no
// spans, no BCL API newer than the generator's target.
using System;
using System.Collections.Generic;

#if BOBCAT_GENERATOR
namespace Bobcat.Generators;
#else
namespace Bobcat;
#endif

/// <summary>
/// bobcat#971: the syntax of a step template, <c>[StepText]</c> and the step attributes alike. A plain
/// <c>{name}</c> placeholder, plus three small forms for wording a fixed template cannot otherwise get right:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>{name:a}</c> reads the value with its indefinite article: <c>an Appointment</c>, <c>a Booking</c>.</item>
/// <item><c>{name:plural(is,are)}</c> picks a word by how many the value holds: the first for one, the second
/// otherwise. <c>{name:count}</c> is the number itself, and <c>{name:times}</c> reads <c>once</c> or <c>3 times</c>.</item>
/// <item><c>{name?:text}</c> is a clause that renders only when the argument has something to say: not null, not
/// <c>false</c>, not zero, not empty, not its type's default. <c>{name?:text|otherwise}</c> renders the second text
/// when it has not. The text may hold placeholders of its own: <c>{by?: by {by}}</c>.</item>
/// </list>
/// <para>
/// A count is a sequence's length, a number's value, 0 for null and 1 for anything else. Anything between braces
/// that is none of these forms is text, as it always was.
/// </para>
/// </remarks>
internal static class StepTemplateSyntax
{
    /// <summary>What stands in the sentence for text of several lines, which goes under it (bobcat#1007).</summary>
    internal const string BlockMark = "\u2026";

    // Enough to recognise the text by. The rest is counted, never silently dropped.
    private const int maxBlockLines = 100;

    /// <summary>A string's text with one kind of line ending and no blank first or last line.</summary>
    public static string TrimLines(string text)
        => text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0 ? text : text.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');

    /// <summary>Whether a value's text is a block of its own rather than part of a sentence: it has more than one line.</summary>
    public static bool IsBlock(string text) => text.IndexOf('\n') >= 0;

    /// <summary>
    /// A step's text with the values of several lines it was given (bobcat#1007): the sentence on the first line, and
    /// the values under it. The sentence reads <see cref="BlockMark"/> where such a value was, and nothing when it was
    /// the last thing in it. One string, so a reader that knows nothing about blocks still has all of the text.
    /// </summary>
    public static string WithBlocks(string sentence, List<string> blocks)
    {
        if (blocks.Count == 0) return sentence;

        if (sentence.Length > BlockMark.Length && sentence.EndsWith(" " + BlockMark, StringComparison.Ordinal))
            sentence = sentence.Substring(0, sentence.Length - BlockMark.Length).TrimEnd();

        var lines = new List<string> { sentence };
        foreach (var block in blocks)
        {
            var given = block.Split('\n');
            for (var i = 0; i < given.Length && i < maxBlockLines; i++) lines.Add(given[i].TrimEnd());
            if (given.Length > maxBlockLines) lines.Add(BlockMark + "and " + (given.Length - maxBlockLines) + " more lines");
        }

        return string.Join("\n", lines);
    }

    internal abstract class Part
    {
    }

    internal sealed class Text : Part
    {
        public Text(string value) => Value = value;
        public string Value { get; }
    }

    /// <summary><c>{name}</c>, or <c>{name:format}</c>.</summary>
    internal sealed class Placeholder : Part
    {
        public Placeholder(string name, string? format, string source, string? one = null, string? many = null)
        {
            Name = name;
            Format = format;
            Source = source;
            One = one;
            Many = many;
        }

        public string Name { get; }

        /// <summary>Null, <c>a</c>, <c>count</c>, <c>times</c> or <c>plural</c>.</summary>
        public string? Format { get; }

        /// <summary>The placeholder as written, braces and all: what stands when it does not resolve.</summary>
        public string Source { get; }

        /// <summary><c>plural</c>'s word for one.</summary>
        public string? One { get; }

        /// <summary><c>plural</c>'s word for any other count.</summary>
        public string? Many { get; }
    }

    /// <summary><c>{name?:then}</c> or <c>{name?:then|otherwise}</c>.</summary>
    internal sealed class Clause : Part
    {
        public Clause(string name, List<Part> then, List<Part> otherwise, string source)
        {
            Name = name;
            Then = then;
            Otherwise = otherwise;
            Source = source;
        }

        public string Name { get; }
        public List<Part> Then { get; }
        public List<Part> Otherwise { get; }
        public string Source { get; }
    }

    /// <summary>The template as its parts, in order.</summary>
    public static List<Part> Parse(string template)
    {
        var parts = new List<Part>();
        var text = new System.Text.StringBuilder();

        var i = 0;
        while (i < template.Length)
        {
            if (template[i] != '{')
            {
                text.Append(template[i]);
                i++;
                continue;
            }

            var close = matching(template, i);
            if (close < 0)
            {
                // An unbalanced brace is text, not a placeholder
                text.Append(template, i, template.Length - i);
                break;
            }

            var source = template.Substring(i, close - i + 1);
            var part = token(template.Substring(i + 1, close - i - 1), source);
            if (part is null)
            {
                text.Append(source);
            }
            else
            {
                if (text.Length > 0)
                {
                    parts.Add(new Text(text.ToString()));
                    text.Clear();
                }

                parts.Add(part);
            }

            i = close + 1;
        }

        if (text.Length > 0) parts.Add(new Text(text.ToString()));
        return parts;
    }

    /// <summary>Every argument name the template refers to, nested clauses included, in order.</summary>
    public static IEnumerable<string> NamesIn(string template) => namesIn(Parse(template));

    private static IEnumerable<string> namesIn(List<Part> parts)
    {
        foreach (var part in parts)
        {
            switch (part)
            {
                case Placeholder placeholder:
                    yield return placeholder.Name;
                    break;
                case Clause clause:
                    yield return clause.Name;
                    foreach (var name in namesIn(clause.Then)) yield return name;
                    foreach (var name in namesIn(clause.Otherwise)) yield return name;
                    break;
            }
        }
    }

    // The '}' that closes the '{' at open, counting the braces of a clause's own placeholders; -1 when none does
    private static int matching(string template, int open)
    {
        var depth = 0;
        for (var i = open; i < template.Length; i++)
        {
            if (template[i] == '{') depth++;
            else if (template[i] == '}' && --depth == 0) return i;
        }

        return -1;
    }

    private static Part? token(string body, string source)
    {
        var name = identifierAt(body);
        if (name.Length == 0 || char.IsDigit(name[0])) return null;
        if (name.Length == body.Length) return new Placeholder(name, null, source);

        var rest = body.Substring(name.Length);
        if (rest.StartsWith("?:", StringComparison.Ordinal))
        {
            var clause = rest.Substring(2);
            var bar = topLevelBar(clause);
            return bar < 0
                ? new Clause(name, Parse(clause), new List<Part>(), source)
                : new Clause(name, Parse(clause.Substring(0, bar)), Parse(clause.Substring(bar + 1)), source);
        }

        if (rest[0] != ':') return null;
        var format = rest.Substring(1).Trim();

        switch (format)
        {
            case "a":
            case "an":
                return new Placeholder(name, "a", source);
            case "count":
            case "times":
                return new Placeholder(name, format, source);
        }

        if (format.StartsWith("plural(", StringComparison.Ordinal) && format.EndsWith(")", StringComparison.Ordinal))
        {
            var words = format.Substring(7, format.Length - 8).Split(',');
            if (words.Length == 2) return new Placeholder(name, "plural", source, words[0].Trim(), words[1].Trim());
        }

        return null;
    }

    private static string identifierAt(string body)
    {
        var length = 0;
        while (length < body.Length && (char.IsLetterOrDigit(body[length]) || body[length] == '_')) length++;
        return body.Substring(0, length);
    }

    private static int topLevelBar(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    break;
                case '|' when depth == 0:
                    return i;
            }
        }

        return -1;
    }

    /// <summary>The word a count reads as under a format: <c>times</c> is <c>once</c> or <c>3 times</c>, <c>count</c> the number.</summary>
    public static string? CountWords(Placeholder placeholder, long count)
    {
        switch (placeholder.Format)
        {
            case "count":
                return count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case "times":
                return count == 1 ? "once" : count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " times";
            case "plural":
                return count == 1 ? placeholder.One : placeholder.Many;
            default:
                return null;
        }
    }

    /// <summary>
    /// <c>a</c> or <c>an</c> before <paramref name="word"/>, by how it is said: a vowel takes <c>an</c>, except the
    /// ones said as a consonant (<c>a User</c>, <c>a Euro</c>, <c>a One-off</c>), and a silent h takes it too
    /// (<c>an Hour</c>).
    /// </summary>
    public static string ArticleFor(string word)
    {
        var start = 0;
        while (start < word.Length && !char.IsLetterOrDigit(word[start])) start++;
        if (start == word.Length) return "a";

        var lower = word.Substring(start).ToLowerInvariant();
        foreach (var said in consonantVowels)
        {
            if (lower.StartsWith(said, StringComparison.Ordinal)) return "a";
        }

        foreach (var silent in silentH)
        {
            if (lower.StartsWith(silent, StringComparison.Ordinal)) return "an";
        }

        // 8, 11 and 18 are said with a vowel
        if (char.IsDigit(lower[0]))
            return lower[0] == '8' || lower.StartsWith("11", StringComparison.Ordinal) && (lower.Length == 2 || !char.IsDigit(lower[2]))
                                   || lower.StartsWith("18", StringComparison.Ordinal) && (lower.Length == 2 || !char.IsDigit(lower[2]))
                ? "an"
                : "a";

        return "aeiou".IndexOf(lower[0]) >= 0 ? "an" : "a";
    }

    private static readonly string[] consonantVowels = { "uni", "use", "usu", "usa", "uti", "ure", "uro", "eu", "one", "once", "ubiq" };
    private static readonly string[] silentH = { "hour", "honest", "honor", "honour", "heir" };
}
