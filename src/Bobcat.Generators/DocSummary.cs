using System;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#1009: the <c>&lt;summary&gt;</c> of a feature's class or a specification's method, as one paragraph of
/// plain text, so a report can say what a specification is for.
/// </summary>
/// <remarks>
/// Read from the comment's own text. A compilation that writes no XML documentation file, which is most test
/// projects, does not parse documentation comments, so <c>GetDocumentationCommentXml</c> answers nothing there.
/// </remarks>
internal static class DocSummary
{
    /// <summary>The summary, or null when the member has none, or has one that is not well-formed XML.</summary>
    public static string? Of(MemberDeclarationSyntax member)
    {
        var leading = member.GetLeadingTrivia().ToFullString();
        if (leading.IndexOf("///", StringComparison.Ordinal) < 0) return null;

        var comment = string.Join("\n", leading.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("///", StringComparison.Ordinal))
            .Select(line => line.Substring(3)));

        try
        {
            var summary = XElement.Parse("<doc>" + comment + "</doc>", LoadOptions.PreserveWhitespace).Element("summary");
            if (summary is null) return null;

            var text = new StringBuilder();
            write(summary, text);
            var words = text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? null : string.Join(" ", words);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static void write(XElement element, StringBuilder text)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText prose:
                    text.Append(prose.Value);
                    break;

                // <see cref="Orders.Place(int)"/> reads as Place, <see langword="null"/> and <paramref name="x"/> as the word
                case XElement { IsEmpty: true } reference when named(reference) is { } name:
                    text.Append(name);
                    break;

                case XElement { Name.LocalName: "para" or "br" or "item" } block:
                    text.Append(' ');
                    write(block, text);
                    text.Append(' ');
                    break;

                case XElement inner:
                    write(inner, text);
                    break;
            }
        }
    }

    private static string? named(XElement reference)
    {
        var name = reference.Attribute("cref")?.Value ?? reference.Attribute("langword")?.Value
            ?? reference.Attribute("name")?.Value ?? reference.Attribute("href")?.Value;
        if (name is null || reference.Attribute("cref") is null) return name;

        var parameters = name.IndexOf('(');
        if (parameters >= 0) name = name.Substring(0, parameters);
        return name.Substring(name.LastIndexOfAny(new[] { '.', ':' }) + 1).Replace('{', '<').Replace('}', '>');
    }
}
