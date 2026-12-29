namespace Bobcat.Ledger;

/// <summary>
/// One cause a soaked test failed from: the exception type and the message with what varies between
/// occurrences folded out (numbers, Guids, quoted text), and how many runs failed that way.
/// </summary>
public sealed record LedgerSoakCause(string? Type, string Shape, int Count);

/// <summary>
/// Where the evidence captured after one failed attempt of a soak is (bobcat#1029).
/// </summary>
/// <param name="Repetition">The repetition that failed, counted from 1.</param>
/// <param name="Source"><c>host</c> for a capture registered on the soak, <c>suite</c> for one the spec suite registered.</param>
/// <param name="Path">The capture's directory: relative to the ledger's own directory when it is under it, so a ledger
/// and its captures move together.</param>
/// <param name="Error">Why the capture did not finish; null when it did.</param>
public sealed record LedgerSoakCapture(int Repetition, string Source, string Path, string? Error = null);

/// <summary>
/// What one soak (<c>bobcat soak</c>, bobcat#984) found about one test: a record kind of its own, beside
/// the runs a <see cref="TestLedger"/> keeps, and never mixed with them.
/// </summary>
/// <remarks>
/// A soak repeats a test hundreds of times on purpose. Kept as runs, those repetitions would push the real
/// runs out of a test's history and skew the durations that balance the lanes, so a soak record feeds
/// none of <see cref="TestLedger.KnownDurations"/>, <see cref="TestLedger.Trends"/> or
/// <see cref="TestLedger.ProposeHints"/>. <see cref="TestLedger.Flakiness"/> shows it beside a test's
/// retry history.
/// </remarks>
/// <param name="SoakId">The soak this was observed in, the dedup key alongside <see cref="Key"/>.</param>
/// <param name="At">When the soak started, supplied by the caller that owned its clock.</param>
/// <param name="Uid">The platform's uid for the test in the soak that observed it. Not the ledger's key.</param>
/// <param name="DisplayName">The test's display name, the ledger's key, as for <see cref="LedgerRun"/>.</param>
/// <param name="Mode">
/// How the soak ran it: <c>serial</c> (one process), <c>parallel</c> (<see cref="Workers"/> processes running
/// copies of it), <c>fresh</c> (a new process for every run, <see cref="Workers"/> of them at a time),
/// <c>interleaved</c> (among a sample of the suite's other tests), or <c>isolated</c> (marked <c>Isolated</c>,
/// so alone and fresh whatever the soak was asked).
/// </param>
/// <param name="Runs">The runs that reached a verdict, which is what the rate is over.</param>
/// <param name="Failed">How many of them failed.</param>
public sealed record LedgerSoak(
    string SoakId,
    DateTimeOffset At,
    string Uid,
    string DisplayName,
    string Mode,
    int Runs,
    int Failed)
{
    private readonly string? _key;

    /// <summary>The same rule as <see cref="LedgerRun.Key"/>, so a soak and a test's runs are filed together.</summary>
    public string Key
    {
        get => _key ?? (string.IsNullOrWhiteSpace(DisplayName) ? Uid : DisplayName);
        init => _key = value;
    }

    /// <summary>How many worker processes ran at once; 1 for a serial or isolated soak.</summary>
    public int Workers { get; init; } = 1;

    /// <summary>The bottom of the 95% range the true failure rate lies in, as a fraction from 0 to 1.</summary>
    public double RangeLow { get; init; }

    /// <summary>The top of that range.</summary>
    public double RangeHigh { get; init; } = 1;

    /// <summary>The commit the tests were built from, when the soak knew it.</summary>
    public string? Commit { get; init; }

    /// <summary>The causes it failed from, the most frequent first. Empty when nothing failed.</summary>
    public IReadOnlyList<LedgerSoakCause> Causes { get; init; } = [];

    /// <summary>
    /// What was captured after its failed attempts (bobcat#1029), in repetition order. Empty when nothing was
    /// captured, which is every soak with no capture registered.
    /// </summary>
    public IReadOnlyList<LedgerSoakCapture> Captures { get; init; } = [];

    /// <summary>The measured failure rate; null when nothing ran.</summary>
    public double? FailureRate => Runs == 0 ? null : (double)Failed / Runs;
}

/// <summary>
/// One test's line in <see cref="TestLedger.Flakiness"/>: its retry history across the runs the ledger
/// keeps, and the newest soak of it.
/// </summary>
/// <param name="Key">The ledger key.</param>
/// <param name="DisplayName">The test's display name.</param>
/// <param name="Runs">How many runs the ledger keeps for it.</param>
/// <param name="PassedOnRetry">How many of those passed only after a retry.</param>
/// <param name="Failed">How many of those failed (or were aborted at it).</param>
public sealed record LedgerFlakiness(string Key, string DisplayName, int Runs, int PassedOnRetry, int Failed)
{
    /// <summary>The failure class of the newest run that failed or was retried; null when none says.</summary>
    public string? LastFailure { get; init; }

    /// <summary>
    /// The seed an <c>AnyHistory</c> rule broke on in that same newest failing run (bobcat#1036); null when it
    /// named none.
    /// </summary>
    public int? LastHistorySeed { get; init; }

    /// <summary>The newest soak of this test; null when it has never been soaked.</summary>
    public LedgerSoak? LatestSoak { get; init; }
}
