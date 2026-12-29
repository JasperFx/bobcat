using System.Text.RegularExpressions;
using Bobcat.Runtime;

namespace Bobcat.Supervisor;

/// <summary>
/// The failures of one test during a soak that look like the same failure: the same exception type,
/// and the same message once its numbers, Guids and quoted text are folded out.
/// </summary>
/// <param name="ErrorType">The exception type the framework reported; null when it erases it (TUnit does).</param>
/// <param name="MessageShape">The folded message the failures share.</param>
/// <param name="Example">The first of them, word for word.</param>
/// <param name="StackTrace">The first frames of that one's stack (<see cref="FailureStack"/>).</param>
/// <param name="Repetitions">Which repetitions failed this way, counted from 1, in order.</param>
public sealed record SoakFailure(
    string? ErrorType, string MessageShape, string? Example, string? StackTrace, IReadOnlyList<int> Repetitions)
{
    public int Count => Repetitions.Count;

    /// <summary>
    /// In interleaved mode, the neighbours whose own failure came just before one of these, and how many
    /// times; the most frequent first. Empty when none did, or when the soak had no neighbours.
    /// </summary>
    public IReadOnlyList<SoakNeighbour> FailedNeighbours { get; init; } = [];
}

/// <summary>A neighbour of a soaked test that failed just before it did, <see cref="Count"/> times.</summary>
public sealed record SoakNeighbour(string DisplayName, int Count);

/// <summary>A 95% range for a true failure rate, as fractions from 0 to 1.</summary>
public sealed record FailureRange(double Low, double High)
{
    /// <summary>
    /// The Wilson score interval. It holds up where a soak lives, few or no failures out of a few
    /// hundred runs, where the textbook normal approximation says "exactly 0%".
    /// </summary>
    public static FailureRange For(int failures, int runs)
    {
        if (runs <= 0) return new FailureRange(0, 1);

        const double z = 1.959964;
        var rate = (double)failures / runs;
        var scale = 1 + z * z / runs;
        var center = (rate + z * z / (2 * runs)) / scale;
        var half = z * Math.Sqrt(rate * (1 - rate) / runs + z * z / (4.0 * runs * runs)) / scale;

        // Exact at the ends, where the arithmetic leaves a rounding crumb instead of 0 or 1.
        return new FailureRange(
            failures == 0 ? 0 : Math.Max(0, center - half),
            failures == runs ? 1 : Math.Min(1, center + half));
    }
}

/// <summary>The spread of one test's measured durations; <see cref="SlowestRepetition"/> counts from 1.</summary>
public sealed record SoakDurations(
    TimeSpan Fastest, TimeSpan Median, TimeSpan P95, TimeSpan Slowest, int SlowestRepetition);

/// <summary>What a soak learned about one test.</summary>
public sealed record SoakTest(string Uid, string DisplayName)
{
    public required int Passed { get; init; }
    public required int Failed { get; init; }

    /// <summary>The specification identity (<c>Feature/Scenario</c>) the test runs; null for a test that has none.</summary>
    public string? Identity { get; init; }

    /// <summary>Repetitions the framework skipped. Not runs: a skip is no evidence either way.</summary>
    public int Skipped { get; init; }

    /// <summary>
    /// Repetitions that ended without a verdict, because the worker died. Neither passes nor
    /// failures, and kept out of the rate.
    /// </summary>
    public int NoVerdict { get; init; }

    /// <summary>Why the last repetition without a verdict had none.</summary>
    public string? NoVerdictReason { get; init; }

    /// <summary>
    /// True for a test marked <c>Isolated</c>: it was soaked by itself, serially, in a fresh process
    /// each time, whatever the rest of the soak did.
    /// </summary>
    public bool Isolated { get; init; }

    /// <summary>True when it reached <see cref="Soak.StopAfterFailures"/> and was not repeated further.</summary>
    public bool StoppedEarly { get; init; }

    /// <summary>The most frequent first.</summary>
    public IReadOnlyList<SoakFailure> Failures { get; init; } = [];

    /// <summary>Null when the framework reported no durations. Never zero-filled.</summary>
    public SoakDurations? Durations { get; init; }

    /// <summary>
    /// What was captured after its failed attempts (bobcat#1029), in repetition order: by <see cref="Soak.Capture"/>
    /// and by the suite's own <see cref="SoakCaptures"/>. Empty when nothing was registered.
    /// </summary>
    public IReadOnlyList<SoakCaptureLink> Captures { get; init; } = [];

    /// <summary>Failed attempts past <see cref="Soak.MaxCapturesPerTest"/>, which were not captured.</summary>
    public int CapturesSkipped { get; init; }

    /// <summary>The repetitions that reached a verdict, which is what the rate is over.</summary>
    public int Runs => Passed + Failed;

    /// <summary>Null when nothing ran: unmeasured is not 0%.</summary>
    public double? FailureRate => Runs == 0 ? null : (double)Failed / Runs;

    /// <summary>The 95% range the true failure rate lies in; null when nothing ran.</summary>
    public FailureRange? Range => Runs == 0 ? null : FailureRange.For(Failed, Runs);

    /// <summary>Nothing is known about it, and not because the framework skipped it.</summary>
    internal bool IsUnestablished => NoVerdict > 0 || (Runs == 0 && Skipped == 0);
}

/// <summary>What a <see cref="Soak"/> found. <see cref="SoakReport"/> renders it.</summary>
public sealed record SoakResults
{
    public required IReadOnlyList<SoakTest> Tests { get; init; }

    /// <summary>How many repetitions were asked for.</summary>
    public required int Times { get; init; }

    public required int Workers { get; init; }
    public required bool FreshProcesses { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public TimeSpan Elapsed { get; init; }

    /// <summary>The commit the tests were built from, when the caller knew it.</summary>
    public string? Commit { get; init; }

    /// <summary>The time budget ran out before every repetition was started.</summary>
    public bool OutOfTime { get; init; }

    /// <summary>The soak was cancelled; the results are what it had learned by then.</summary>
    public bool Interrupted { get; init; }

    /// <summary>Why the soak could not go on: the environment was lost, or a worker would not start.</summary>
    public string? AbortReason { get; init; }

    /// <summary>Interleaved mode: how many neighbours each repetition asked for; null when the soak had none.</summary>
    public int? Neighbours { get; init; }

    /// <summary>How many of the suite's other tests the neighbours were drawn from.</summary>
    public int NeighbourPool { get; init; }

    /// <summary>The seed the neighbours were drawn from, to replay them with; null when the soak had none.</summary>
    public int? Seed { get; init; }

    /// <summary>
    /// 0 when every run passed, 1 when a test failed, 2 when the soak cannot say: it was aborted or
    /// interrupted, a worker died without a verdict, or nothing ran.
    /// </summary>
    public int ExitCode
    {
        get
        {
            if (AbortReason is not null || Interrupted) return 2;
            if (Tests.Any(t => t.Failed > 0)) return 1;
            return Tests.All(t => t.Runs == 0) || Tests.Any(t => t.IsUnestablished) ? 2 : 0;
        }
    }

    /// <summary>
    /// A message with what varies between two occurrences of one failure folded out, so a timeout
    /// naming a different Guid each time is one failure and not a hundred.
    /// </summary>
    internal static string ShapeOf(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "(no message)";

        var shape = Regex.Replace(SuiteTiming.NormalizeStepText(message), @"\s+", " ").Trim();
        return shape.Length <= 500 ? shape : shape[..500] + "…";
    }
}

/// <summary>One capture of one failed attempt of a soaked test (bobcat#1029).</summary>
/// <param name="Repetition">The repetition that failed, counted from 1.</param>
/// <param name="Source"><c>host</c> for <see cref="Soak.Capture"/>, <c>suite</c> for a capture the spec suite registered.</param>
/// <param name="Directory">Where its files and <c>capture.json</c> are.</param>
/// <param name="Files">What it wrote, and what was omitted.</param>
/// <param name="Error">Why it did not finish; null when it did.</param>
public sealed record SoakCaptureLink(
    int Repetition, string Source, string Directory, IReadOnlyList<SoakCaptureFile> Files, string? Error)
{
    /// <summary>A test's folder under the capture directory: its name made safe, and a hash so two tests never share one.</summary>
    internal static string FolderFor(string displayName, string uid)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(displayName.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '-' : c).ToArray()).Trim('-', '.');
        if (name.Length > 60) name = name[..60].TrimEnd('-', '.');
        if (name.Length == 0) name = "test";

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uid));
        return $"{name}-{Convert.ToHexString(hash, 0, 4).ToLowerInvariant()}";
    }
}
