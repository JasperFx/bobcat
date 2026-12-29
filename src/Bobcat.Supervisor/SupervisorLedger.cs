using Bobcat.Ledger;

namespace Bobcat.Supervisor;

/// <summary>
/// The supervisor's feed into the ledger (<see cref="TestLedger"/>) — the richer of
/// the two, because a supervised run keeps every attempt's outcome: the failure type a
/// pass-on-retry recovered from, the first attempt's own duration, and whether the attempts
/// were the stall escalation's doing.
/// </summary>
public static class SupervisorLedger
{
    /// <summary>
    /// Extract one run's observations. <paramref name="runId"/> and <paramref name="at"/> are
    /// the caller's facts — the monitor run id when publishing, a fresh guid otherwise — and
    /// deliberately not read from a clock here, because the fold must stay deterministic.
    /// Each observation is keyed by the test's display name, or by its uid where two of the
    /// run's tests shared a display name (<see cref="LedgerKeys"/>).
    /// </summary>
    public static IReadOnlyList<LedgerRun> From(SupervisorResults results, string runId, DateTimeOffset at)
    {
        var observations = new List<LedgerRun>();

        // Keyed by display name, the uid only where two tests shared one (issue #730) — the same
        // rule WorkPlan joins KnownDurations on.
        var keys = LedgerKeys.For(results.Tests.Select(t => (t.Uid, t.DisplayName)));

        foreach (var test in results.Tests)
        {
            var durations = test.Attempts.Select(a => a.Outcome.Duration).ToList();
            var measured = durations.Any(d => d is not null);

            // The failure class is the first failing attempt that reported a type — the same
            // name FailureSignature matches on, because out of process a name is all there is.
            var failed = test.Attempts.Where(a => !a.Succeeded).ToList();
            var failure = failed.FirstOrDefault(a => a.Outcome.ErrorType is not null) ?? failed.FirstOrDefault();

            observations.Add(new LedgerRun(
                runId, at, test.Uid, test.DisplayName, test.Outcome.ToString(), test.AttemptCount)
            {
                Key = keys[test.Uid],
                TotalMs = measured
                    ? (long)durations.Sum(d => d?.TotalMilliseconds ?? 0)
                    : null,
                FirstMs = durations[0] is { } first ? (long)first.TotalMilliseconds : null,
                Failure = failure?.Outcome.ErrorType,

                // bobcat#936: the same attempt's message and the first frames of its stack, so a
                // flaky failure can be diagnosed from the ledger without the run's own log.
                FailureMessage = bounded(failure?.Outcome.ErrorMessage),
                FailureStack = FailureStack.Excerpt(failure?.Outcome.StackTrace),
                ClearedBy = test.Outcome == Bobcat.Resilience.RunOutcome.PassOnRetry && test.Attempts.Count > 1
                    ? test.Attempts[^2].Disposition.Kind.ToString()
                    : null,
                StallInduced = test.Attempts.Any(a => a.StallInduced),

                // bobcat#1036: the seed a broken AnyHistory rule names in that attempt's message
                HistorySeed = HistorySeeds.In(failure?.Outcome.ErrorMessage)
            });
        }

        return observations;
    }

    /// <summary>
    /// The most of a failure's message the ledger keeps — the whole of an ordinary one, inner
    /// exceptions' messages included, while a message that dumps a payload cannot swell a file every
    /// CI run downloads and uploads.
    /// </summary>
    public const int FailureMessageLimit = 2000;

    private static string? bounded(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;

        var trimmed = message.Replace("\r\n", "\n").TrimEnd();
        return trimmed.Length <= FailureMessageLimit ? trimmed : trimmed[..FailureMessageLimit] + "…";
    }
}
