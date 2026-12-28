using Bobcat.Ledger;
using Shouldly;

namespace Bobcat.Tests.Ledger;

/// <summary>
/// bobcat#984: soak records are a ledger record kind of their own. They fold by the same rules as runs
/// (deterministic, commutative, idempotent) and never reach the durations, trends or hints that runs feed.
/// </summary>
public class TestLedgerSoakTests
{
    private static readonly DateTimeOffset t0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static LedgerSoak soak(string soakId, int day, string test = "Shipping.flaky", int runs = 200, int failed = 3,
        string mode = "parallel", int workers = 4)
        => new(soakId, t0.AddDays(day), test, test, mode, runs, failed)
        {
            Workers = workers,
            RangeLow = 0.005,
            RangeHigh = 0.043,
            Commit = "abc1234",
            Causes = failed == 0 ? [] : [new LedgerSoakCause("System.TimeoutException", "Timed out after {n}ms", failed)]
        };

    private static LedgerRun run(string runId, int day, string test = "Shipping.flaky", string outcome = "CleanPass",
        string? failure = null, long? totalMs = 100)
        => new(runId, t0.AddDays(day), test, test, outcome, outcome == "PassOnRetry" ? 2 : 1)
        {
            TotalMs = totalMs,
            FirstMs = totalMs,
            Failure = failure
        };

    [Fact]
    public void a_soak_record_survives_the_file_and_is_kept_apart_from_the_runs()
    {
        var ledger = TestLedger.Empty().Record([run("r1", 1)]).RecordSoaks([soak("s1", 2)]);

        var read = TestLedger.FromJson(ledger.ToJson());

        read.Tests["Shipping.flaky"].ShouldHaveSingleItem().RunId.ShouldBe("r1");
        var kept = read.LatestSoak("Shipping.flaky").ShouldNotBeNull();
        kept.ShouldBe(soak("s1", 2) with { Key = "Shipping.flaky", Causes = kept.Causes });
        kept.Causes.ShouldHaveSingleItem().ShouldBe(new LedgerSoakCause("System.TimeoutException", "Timed out after {n}ms", 3));
        read.ToJson().ShouldBe(ledger.ToJson());
    }

    [Fact]
    public void a_ledger_with_no_soaks_is_the_bytes_it_was()
    {
        var ledger = TestLedger.Empty().Record([run("r1", 1)]);

        ledger.ToJson().ShouldNotContain("soaks");
        ledger.RecordSoaks([]).ToJson().ShouldBe(ledger.ToJson());
    }

    [Fact]
    public void a_soak_never_feeds_the_durations_or_the_trends()
    {
        var ledger = TestLedger.Empty()
            .Record([run("r1", 1), run("r2", 2), run("r3", 3), run("r4", 4)])
            .RecordSoaks([soak("s1", 5), soak("s2", 6)]);

        ledger.KnownDurations()["Shipping.flaky"].ShouldBe(TimeSpan.FromMilliseconds(100));
        ledger.Trends(minRuns: 4).ShouldBeEmpty();
        ledger.Tests["Shipping.flaky"].Count.ShouldBe(4);

        // A test only ever soaked has no duration at all, rather than a soak's
        TestLedger.Empty().RecordSoaks([soak("s1", 1, "Other.spec")]).KnownDurations().ShouldBeEmpty();
    }

    [Fact]
    public void soaks_fold_in_any_order_any_number_of_times_and_keep_the_newest()
    {
        var soaks = Enumerable.Range(1, 8).Select(day => soak($"s{day}", day)).ToArray();

        var forward = TestLedger.Empty().RecordSoaks(soaks);
        var reversed = TestLedger.Empty().RecordSoaks(soaks.Reverse());
        var twice = forward.Merge(reversed).Merge(forward);

        reversed.ToJson().ShouldBe(forward.ToJson());
        twice.ToJson().ShouldBe(forward.ToJson());
        forward.Soaks["Shipping.flaky"].Select(x => x.SoakId).ShouldBe(["s8", "s7", "s6", "s5", "s4"]);
        forward.LatestSoak("Shipping.flaky")!.SoakId.ShouldBe("s8");
    }

    [Fact]
    public void a_soak_carries_through_a_change_of_retention_and_ages_by_its_own_date()
    {
        var ledger = TestLedger.Empty().Record([run("r1", 1, "Gone.spec")]).RecordSoaks([soak("s1", 10)]);

        TestLedger.Empty(maxRunsPerTest: 2).Merge(ledger).LatestSoak("Shipping.flaky").ShouldNotBeNull();

        var pruned = ledger.PruneTestsNotSeenSince(t0.AddDays(5));
        pruned.Tests.ShouldBeEmpty();
        pruned.LatestSoak("Shipping.flaky").ShouldNotBeNull();
        ledger.PruneTestsNotSeenSince(t0.AddDays(11)).Soaks.ShouldBeEmpty();
    }

    [Fact]
    public void two_tests_sharing_a_display_name_in_one_soak_are_filed_by_uid()
    {
        var ledger = TestLedger.Empty().RecordSoaks(
        [
            new LedgerSoak("s1", t0, "uid-a", "Shared.name", "serial", 10, 0),
            new LedgerSoak("s1", t0, "uid-b", "Shared.name", "serial", 10, 1)
        ]);

        ledger.Soaks.Keys.ShouldBe(["uid-a", "uid-b"]);
    }

    [Fact]
    public void flakiness_shows_a_tests_retry_history_beside_its_latest_soak()
    {
        var ledger = TestLedger.Empty()
            .Record(
            [
                run("r1", 1, outcome: "PassOnRetry", failure: "System.TimeoutException"),
                run("r2", 2),
                run("r3", 3, outcome: "Failed", failure: "System.InvalidOperationException"),
                run("r1", 1, "Steady.spec"),
                run("r1", 1, "Retried.once", outcome: "PassOnRetry", failure: "System.IO.IOException")
            ])
            .RecordSoaks([soak("s1", 4), soak("s2", 5, failed: 0), soak("s1", 4, "Soaked.only", failed: 0)]);

        var lines = ledger.Flakiness();

        // A test that was never retried, never failed and never soaked has nothing to say
        lines.Select(x => x.Key).ShouldBe(["Shipping.flaky", "Retried.once", "Soaked.only"]);

        var flaky = lines[0];
        flaky.Runs.ShouldBe(3);
        flaky.PassedOnRetry.ShouldBe(1);
        flaky.Failed.ShouldBe(1);
        flaky.LastFailure.ShouldBe("System.InvalidOperationException");
        flaky.LatestSoak!.SoakId.ShouldBe("s2");

        lines[1].LatestSoak.ShouldBeNull();
        lines[2].Runs.ShouldBe(0);
        lines[2].LatestSoak!.FailureRate.ShouldBe(0);
    }
}
