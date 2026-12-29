using Bobcat.Ledger;

namespace Bobcat.Supervisor;

/// <summary>
/// A soak's feed into the ledger (bobcat#984): one <see cref="LedgerSoak"/> per test that reached a verdict,
/// filed under the same keys the supervised runs use, so <see cref="TestLedger.Flakiness"/> shows a test's
/// soak beside its retry history.
/// </summary>
/// <remarks>
/// A soak record is its own kind and never a <see cref="LedgerRun"/>: it feeds no durations, no trends and
/// no hint proposals. A test with no verdict (every run skipped, or its worker died each time) is left out,
/// because there is nothing to record.
/// </remarks>
public static class SoakLedger
{
    /// <summary>
    /// The soak's records. <paramref name="soakId"/> is the caller's, a fresh guid for a soak from the
    /// command line; the time is the soak's own <see cref="SoakResults.StartedAt"/>.
    /// </summary>
    public static IReadOnlyList<LedgerSoak> From(SoakResults results, string soakId) => From(results, soakId, null);

    /// <summary>
    /// The soak's records, with each capture's directory written relative to <paramref name="ledgerDirectory"/> when
    /// it is under it (bobcat#1029), so a ledger and its captures can be moved, or kept as one CI artifact, together.
    /// </summary>
    public static IReadOnlyList<LedgerSoak> From(SoakResults results, string soakId, string? ledgerDirectory)
    {
        var keys = LedgerKeys.For(results.Tests.Select(t => (t.Uid, t.DisplayName)));

        return
        [
            .. results.Tests.Where(t => t.Runs > 0).Select(test =>
            {
                var range = test.Range!;
                return new LedgerSoak(soakId, results.StartedAt, test.Uid, test.DisplayName, ModeOf(results, test), test.Runs, test.Failed)
                {
                    Key = keys[test.Uid],
                    Workers = test.Isolated ? 1 : results.Workers,
                    RangeLow = range.Low,
                    RangeHigh = range.High,
                    Commit = results.Commit,
                    Causes = [.. test.Failures.Select(f => new LedgerSoakCause(f.ErrorType, f.MessageShape, f.Count))],
                    Captures = [.. test.Captures.Select(c => new LedgerSoakCapture(c.Repetition, c.Source, pathFrom(ledgerDirectory, c.Directory), c.Error))]
                };
            })
        ];
    }

    /// <summary>
    /// The soak as a console is sent it (bobcat#1029, <see cref="Monitoring.SoakPublisher"/>): the same records the ledger keeps,
    /// with each test's specification identity, which joins it to the scenarios of that test's runs.
    /// </summary>
    public static Monitoring.SoakPublication Publication(SoakResults results, IReadOnlyList<LedgerSoak> records, string soakId,
        string? suite, string? directory)
        => Monitoring.SoakPublisher.From(soakId, results.StartedAt, suite, directory, results.Commit, records,
            results.Tests.Where(t => t.Identity is not null).ToDictionary(t => t.Uid, t => t.Identity!, StringComparer.Ordinal));

    private static string pathFrom(string? ledgerDirectory, string directory)
    {
        if (ledgerDirectory is null) return directory;

        var relative = Path.GetRelativePath(Path.GetFullPath(ledgerDirectory), Path.GetFullPath(directory));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? directory
            : relative.Replace('\\', '/');
    }

    /// <summary><c>isolated</c>, <c>interleaved</c>, <c>fresh</c>, <c>parallel</c> or <c>serial</c>: see <see cref="LedgerSoak.Mode"/>.</summary>
    internal static string ModeOf(SoakResults results, SoakTest test)
        => test.Isolated ? "isolated"
            : results.Neighbours is not null ? "interleaved"
            : results.FreshProcesses ? "fresh"
            : results.Workers > 1 ? "parallel"
            : "serial";
}
