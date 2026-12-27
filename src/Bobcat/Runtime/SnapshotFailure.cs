using System.Text;

namespace Bobcat.Runtime;

/// <summary>
/// A snapshot library's failure, read for a specification: one line for the cell, the lines that differ for the
/// step's log, and the files behind them (bobcat#580).
/// </summary>
/// <remarks>
/// Reads the message Verify's exception carries (its <c>VerifyExceptionMessageBuilder</c>): <c>Directory:</c>, then
/// <c>New:</c>, <c>NotEqual:</c> and <c>Delete:</c> sections naming files relative to it, then the contents after
/// <c>FileContent:</c>; and its fail-fast form. The files are read rather than the contents, which the message
/// formats several ways. A message that says none of this is passed on as it is, so a change of wording costs the
/// short difference and never the failure.
/// </remarks>
internal sealed record SnapshotFailure(string Summary, IReadOnlyList<string> Details, IReadOnlyList<string> Files)
{
    private const string FailFast = "Verify failed (";

    private sealed record Pair(string Section, string? Received, string? Approved);

    public static SnapshotFailure Read(string message)
    {
        var lines = message.ReplaceLineEndings("\n").Split('\n');
        var pairs = pairsIn(lines);
        if (pairs.Count == 0) return asWritten(lines);

        var said = new List<string>();
        var details = new List<string>();
        var files = new List<string>();

        foreach (var pair in pairs)
        {
            var approved = Path.GetFileName(pair.Approved ?? "");
            if (exists(pair.Received)) files.Add(pair.Received!);
            if (exists(pair.Approved)) files.Add(pair.Approved!);

            if (pair.Section == "New")
            {
                said.Add(pair.Received is null
                    ? $"nothing is approved yet for {approved}"
                    : $"nothing is approved yet: if {Path.GetFileName(pair.Received)} is right, rename it to {approved}");
            }
            else if (pair.Section == "Delete")
            {
                said.Add($"{approved} is approved, but nothing produces it any more");
            }
            else
            {
                said.Add(differs(pair, approved, details, naming: pairs.Count > 1));
            }
        }

        // The files are gone or were never written, so the library's own account is all there is
        if (files.Count == 0) details.AddRange(contentsOf(lines));
        return new SnapshotFailure(string.Join("; ", said), details, files);
    }

    private static string differs(Pair pair, string approved, List<string> details, bool naming)
    {
        if (textOf(pair.Received) is not { } received || textOf(pair.Approved) is not { } expected)
            return $"differs from {approved}";

        var differences = LineDifferences.Between(expected, received);
        if (differences.Count == 0) return $"differs from {approved}, though every line reads the same (line endings, or how it is encoded)";

        if (naming) details.Add(approved + ":");
        details.AddRange(differences.Lines);
        return $"{differences.Count} {(differences.Count == 1 ? "line differs" : "lines differ")} from {approved}";
    }

    private static List<Pair> pairsIn(string[] lines)
    {
        if (lines[0].StartsWith(FailFast, StringComparison.Ordinal) && lines[0].IndexOf("): ", StringComparison.Ordinal) is > 0 and var close)
        {
            var section = lines[0][FailFast.Length..close];
            if (section is not ("New" or "NotEqual" or "Delete")) return [];
            return [new Pair(section, lines.Skip(1).Select(x => after(x, "Received: ")).FirstOrDefault(x => x is not null), lines[0][(close + 3)..].Trim())];
        }

        if (after(lines[0], "Directory: ") is not { } directory) return [];

        string path(string relative) => Path.GetFullPath(Path.Combine(directory, relative));

        var pairs = new List<Pair>();
        string? current = null;
        string? pending = null;
        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("FileContent:", StringComparison.Ordinal)) break;
            if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                current = line.TrimEnd().TrimEnd(':');
                continue;
            }

            if (current is not ("New" or "NotEqual" or "Delete")) continue;

            var text = line.Trim();
            if (text.StartsWith("- ", StringComparison.Ordinal)) text = text[2..];

            if (after(text, "Received: ") is { } received) pending = path(received);
            else if (after(text, "Verified: ") is { } verified)
            {
                pairs.Add(new Pair(current, pending, path(verified)));
                pending = null;
            }
            else if (current == "Delete" && text.Length > 0) pairs.Add(new Pair(current, null, path(text)));
        }

        return pairs;
    }

    private static string? after(string line, string prefix)
        => line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..].Trim() : null;

    private static SnapshotFailure asWritten(string[] lines)
    {
        var said = lines.Where(x => x.Trim().Length > 0).ToList();
        return new SnapshotFailure(said.Count == 0 ? "the snapshot does not match" : said[0].Trim(), said.Skip(1).ToList(), []);
    }

    private static IEnumerable<string> contentsOf(string[] lines)
        => lines.SkipWhile(x => !x.StartsWith("FileContent:", StringComparison.Ordinal)).Skip(1).Where(x => x.Trim().Length > 0);

    private static bool exists(string? path) => path is not null && File.Exists(path);

    /// <summary>The file's lines, or null when it is not there, is not text, or is too big to be worth comparing.</summary>
    private static string[]? textOf(string? path)
    {
        try
        {
            if (!exists(path) || new FileInfo(path!).Length > SpecAttachment.DefaultMaxBytes) return null;

            var text = File.ReadAllText(path!, Encoding.UTF8);
            return text.Contains('\0') ? null : text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>The lines two texts don't share, numbered, the approved ones marked <c>-</c> and the received ones <c>+</c>.</summary>
internal sealed record LineDifferences(int Count, IReadOnlyList<string> Lines)
{
    // Past this many comparisons the changed stretch is shown whole: aligning it would cost more than it tells
    private const long MaxComparisons = 4_000_000;

    public static LineDifferences Between(string[] approved, string[] received)
    {
        var start = 0;
        while (start < approved.Length && start < received.Length && approved[start] == received[start]) start++;

        var (a, r) = (approved.Length, received.Length);
        while (a > start && r > start && approved[a - 1] == received[r - 1])
        {
            a--;
            r--;
        }

        var lines = new List<string>();
        var count = 0;
        var width = Math.Max(a, r).ToString().Length;
        var (gone, come) = (new List<string>(), new List<string>());

        // One line changed is one difference, though it takes a line of each to show
        void flush()
        {
            count += Math.Max(gone.Count, come.Count);
            lines.AddRange(gone);
            lines.AddRange(come);
            gone.Clear();
            come.Clear();
        }

        string numbered(int index, char mark, string text) => $"{(index + 1).ToString().PadLeft(width)} {mark} {text}";

        var common = (long)(a - start) * (r - start) <= MaxComparisons ? commonLengths(approved, received, start, a, r) : null;
        var (i, j) = (start, start);
        while (i < a || j < r)
        {
            if (common is not null && i < a && j < r && approved[i] == received[j])
            {
                flush();
                i++;
                j++;
            }
            else if (j >= r || (i < a && (common is null || common[i - start + 1, j - start] >= common[i - start, j - start + 1])))
            {
                gone.Add(numbered(i, '-', approved[i]));
                i++;
            }
            else
            {
                come.Add(numbered(j, '+', received[j]));
                j++;
            }
        }

        flush();
        return new LineDifferences(count, lines);
    }

    /// <summary>For each pair of positions, how many lines the rest of the two texts have in common, in order.</summary>
    private static int[,] commonLengths(string[] approved, string[] received, int start, int a, int r)
    {
        var lengths = new int[a - start + 1, r - start + 1];
        for (var i = a - start - 1; i >= 0; i--)
        {
            for (var j = r - start - 1; j >= 0; j--)
            {
                lengths[i, j] = approved[start + i] == received[start + j]
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        return lengths;
    }
}
