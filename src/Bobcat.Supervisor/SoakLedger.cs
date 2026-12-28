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
    public static IReadOnlyList<LedgerSoak> From(SoakResults results, string soakId)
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
                    Causes = [.. test.Failures.Select(f => new LedgerSoakCause(f.ErrorType, f.MessageShape, f.Count))]
                };
            })
        ];
    }

    /// <summary><c>isolated</c>, <c>interleaved</c>, <c>fresh</c>, <c>parallel</c> or <c>serial</c>: see <see cref="LedgerSoak.Mode"/>.</summary>
    internal static string ModeOf(SoakResults results, SoakTest test)
        => test.Isolated ? "isolated"
            : results.Neighbours is not null ? "interleaved"
            : results.FreshProcesses ? "fresh"
            : results.Workers > 1 ? "parallel"
            : "serial";
}
