namespace Bobcat.Supervisor;

/// <summary>
/// The part of a failure's stack trace a supervised run keeps beside its message, in the JSON run
/// report and the ledger (bobcat#936): the first <see cref="FramesPerException"/> lines of the
/// trace, and the same of every inner exception's trace after it. Without it a flaky failure could
/// only be diagnosed when something else happened to print the trace; polecat#1184's intermittent
/// <c>SqlException</c> was located from a test reporter's log, not from Bobcat's own output.
/// </summary>
/// <remarks>
/// <para>
/// A .NET trace puts the throw site at the top and the framework's invoker frames at the bottom,
/// so the first frames are the ones a reader diagnoses from. An inner exception's trace is where
/// the cause usually is, so each one is kept by the same rule rather than lost behind the outer
/// trace's cut: a section starts at xUnit's <c>----- Inner Stack Trace -----</c> line (numbered
/// <c>#1 (Type)</c> when there are several) or .NET's <c>--- End of inner exception stack trace ---</c>.
/// </para>
/// <para>
/// A cut is never silent: each one leaves a <c>… (n more lines)</c> line where it was, and a trace
/// over <see cref="MaxChars"/> ends in <see cref="WireStackTrace.TruncationMarker"/>. The worker's
/// whole trace is still in the TRX (<see cref="RunReport.ToTrx"/>).
/// </para>
/// </remarks>
public static class FailureStack
{
    /// <summary>How many lines of each exception's trace, the outer one and every inner one, are kept.</summary>
    public const int FramesPerException = 20;

    /// <summary>The most characters kept in all, markers excluded — about 8 KB.</summary>
    public const int MaxChars = 8192;

    public static string? Excerpt(string? stackTrace)
    {
        if (string.IsNullOrWhiteSpace(stackTrace)) return null;

        var kept = new List<string>();
        var inSection = 0;
        var dropped = 0;

        foreach (var line in stackTrace.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
        {
            if (startsInnerSection(line))
            {
                noteDropped(kept, ref dropped);
                kept.Add(line);
                inSection = 0;
                continue;
            }

            if (inSection < FramesPerException)
            {
                kept.Add(line);
                inSection++;
            }
            else
            {
                dropped++;
            }
        }

        noteDropped(kept, ref dropped);

        var excerpt = string.Join('\n', kept);
        if (excerpt.Length <= MaxChars) return excerpt;

        // Cut on a line boundary when one falls inside the budget, so the last line is a whole frame.
        var boundary = excerpt.LastIndexOf('\n', MaxChars - 1);
        return excerpt[..(boundary > 0 ? boundary : MaxChars)].TrimEnd('\n') + "\n" + WireStackTrace.TruncationMarker;
    }

    private static bool startsInnerSection(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("----- Inner Stack Trace", StringComparison.Ordinal)
               || trimmed.StartsWith("--- End of inner exception stack trace", StringComparison.Ordinal);
    }

    private static void noteDropped(List<string> kept, ref int dropped)
    {
        if (dropped == 0) return;

        kept.Add(dropped == 1 ? "… (1 more line)" : $"… ({dropped} more lines)");
        dropped = 0;
    }
}
