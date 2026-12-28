using System.Text.Json;
using Bobcat.Runtime;
using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>
/// bobcat#984. A soak's failure mode is a rate nobody should believe — runs that were never made,
/// a crash counted as a failure, a dead environment counted as a flake — so most of these are about
/// what must not be counted.
/// </summary>
public class SoakTests
{
    private static FakeWorkerFactory suite(Func<string, int, FakeWorker, WorkerTestState?> outcome, params WorkerTest[] tests)
        => new() { Tests = tests, Outcome = outcome };

    private static readonly WorkerTest one = FakeWorkerFactory.InClass("Ns.Alpha", "one");
    private static readonly WorkerTest two = FakeWorkerFactory.InClass("Ns.Beta", "two");

    private static WorkerTestState failsEveryTenth(string uid, int attempt, FakeWorker _)
        => uid == one.Uid && attempt % 10 == 0 ? WorkerTestState.Failed : WorkerTestState.Passed;

    // --------------------------------------------------------------- how it repeats

    [Fact]
    public async Task a_serial_soak_repeats_every_test_in_one_process_and_never_retries()
    {
        var factory = suite((u, a, w) => failsEveryTenth(u, a, w), one, two);

        var results = await new Soak(factory) { Times = 50 }.Run();

        var worker = factory.RunningWorkers.ShouldHaveSingleItem();
        worker.Runs.Count.ShouldBe(50);
        worker.Runs.ShouldAllBe(uids => uids!.Count == 2);
        worker.Disposed.ShouldBeTrue();

        results.Tests.Select(t => (t.DisplayName, t.Failed, t.Runs)).ShouldBe([("Ns.Alpha.one", 5, 50), ("Ns.Beta.two", 0, 50)]);
        results.Tests[0].FailureRate.ShouldBe(0.1);
        results.Tests[0].Failures.ShouldHaveSingleItem().Repetitions.ShouldBe([10, 20, 30, 40, 50]);
        results.ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task fresh_processes_give_every_repetition_its_own()
    {
        var factory = suite((_, _, _) => WorkerTestState.Passed, one);

        await new Soak(factory) { Times = 5, FreshProcesses = true }.Run();

        factory.RunningWorkers.Count.ShouldBe(5);
        factory.RunningWorkers.ShouldAllBe(w => w.Runs.Count == 1 && w.Disposed);
    }

    [Fact]
    public async Task parallel_workers_share_the_repetitions_rather_than_multiplying_them()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [one],
            Outcome = (_, _, _) => WorkerTestState.Passed,
            HoldAfterStart = (_, _) => Task.Delay(2)
        };

        var results = await new Soak(factory) { Times = 40, MaxParallelWorkers = 4 }.Run();

        results.Tests.Single().Runs.ShouldBe(40);
        factory.RunningWorkers.Select(w => w.Launch.Lane).Order().ShouldBe([0, 1, 2, 3]);
    }

    [Fact]
    public async Task an_isolated_test_is_soaked_alone_in_a_fresh_process_each_time()
    {
        var alone = FakeWorkerFactory.InClass("Ns.Gamma", "alone", "Isolated=true");
        var factory = suite((_, _, _) => WorkerTestState.Passed, one, alone);

        var results = await new Soak(factory) { Times = 3, MaxParallelWorkers = 2 }.Run();

        var isolated = factory.RunningWorkers.Where(w => w.Launch.Purpose == WorkerPurpose.Isolated).ToList();
        isolated.Count.ShouldBe(3);
        isolated.ShouldAllBe(w => w.Runs.Single()!.Single() == alone.Uid);

        var lanes = factory.RunningWorkers.Except(isolated);
        lanes.SelectMany(w => w.Runs).ShouldAllBe(uids => !uids!.Contains(alone.Uid));
        results.Tests.Single(t => t.Uid == alone.Uid).Isolated.ShouldBeTrue();
    }

    // ------------------------------------------------------------------ when it stops

    [Fact]
    public async Task a_test_that_has_failed_enough_is_dropped_and_the_others_carry_on()
    {
        var factory = suite((uid, _, _) => uid == one.Uid ? WorkerTestState.Failed : WorkerTestState.Passed, one, two);

        var results = await new Soak(factory) { Times = 20, StopAfterFailures = 3 }.Run();

        results.Tests[0].Runs.ShouldBe(3);
        results.Tests[0].StoppedEarly.ShouldBeTrue();
        results.Tests[1].Runs.ShouldBe(20);
        results.Tests[1].StoppedEarly.ShouldBeFalse();
    }

    [Fact]
    public async Task a_spent_time_budget_still_runs_every_test_once_and_says_it_ran_out()
    {
        var alone = FakeWorkerFactory.InClass("Ns.Gamma", "alone", "Isolated=true");
        var factory = suite((_, _, _) => WorkerTestState.Passed, one, alone);

        var results = await new Soak(factory) { Times = 100, TimeBudget = TimeSpan.Zero }.Run();

        results.Tests.Select(t => t.Runs).ShouldBe([1, 1]);
        results.OutOfTime.ShouldBeTrue();
        results.ExitCode.ShouldBe(0);
        SoakReport.ToText(results).ShouldContain("The time budget ran out");
    }

    [Fact]
    public async Task a_cancelled_soak_returns_what_it_had_learned()
    {
        using var cancel = new CancellationTokenSource();
        var factory = suite((_, _, _) => WorkerTestState.Passed, one);

        var results = await new Soak(factory)
        {
            Times = 100,
            Progress = (finished, _) => { if (finished == 7) cancel.Cancel(); }
        }.Run(cancel.Token);

        results.Interrupted.ShouldBeTrue();
        results.Tests.Single().Runs.ShouldBe(7);
        results.ExitCode.ShouldBe(2);
        factory.RunningWorkers.Single().Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task a_hang_is_a_failure_and_costs_the_others_nothing()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [one, two],
            Outcome = (_, _, _) => WorkerTestState.Passed,
            // Only in the first worker: the fresh one after the kill behaves
            HoldAfterStart = (uid, worker) => uid == one.Uid && worker.Index == 1
                ? Task.Delay(Timeout.Infinite)
                : Task.CompletedTask
        };

        var results = await new Soak(factory) { Times = 5, StallThreshold = TimeSpan.FromMilliseconds(100) }.Run();

        factory.RunningWorkers.Count.ShouldBe(2);
        factory.RunningWorkers[0].KilledReason.ShouldNotBeNull();

        var hung = results.Tests[0];
        (hung.Failed, hung.Passed).ShouldBe((1, 4));
        hung.Failures.Single().Example!.ShouldStartWith("Stalled: no verdict after");

        // Never reached in the killed repetition, which is our doing and not evidence about it
        var innocent = results.Tests[1];
        (innocent.Failed, innocent.Passed, innocent.NoVerdict).ShouldBe((0, 4, 0));
    }

    // ------------------------------------------------------------ what is not a failure

    [Fact]
    public async Task a_crash_is_no_verdict_and_the_next_repetition_gets_a_new_worker()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [one],
            Outcome = (_, attempt, _) => attempt == 2 ? null : WorkerTestState.Passed,
            Fault = worker => worker.Index == 1 && worker.Runs.Count == 2 ? "exit 70" : null
        };

        var results = await new Soak(factory) { Times = 4 }.Run();

        var test = results.Tests.Single();
        (test.Passed, test.Failed, test.NoVerdict).ShouldBe((3, 0, 1));
        test.NoVerdictReason.ShouldBe("exit 70");
        factory.RunningWorkers.Count.ShouldBe(2);

        // Three clean runs, but the soak cannot call it stable
        results.ExitCode.ShouldBe(2);
    }

    [Fact]
    public async Task a_lost_environment_aborts_rather_than_counting_every_later_run()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [one],
            Outcome = (_, attempt, _) => attempt >= 3 ? WorkerTestState.Error : WorkerTestState.Passed,
            ErrorType = (_, _) => "Bobcat.Engine.SpecCatastrophicException",
            ErrorMessageFor = (_, _) => "the broker is gone"
        };

        var results = await new Soak(factory) { Times = 100 }.Run();

        results.AbortReason!.ShouldContain("repetition 3");
        results.AbortReason!.ShouldContain("the broker is gone");
        results.Tests.Single().Failed.ShouldBe(0);
        factory.RunningWorkers.Single().Runs.Count.ShouldBe(3);
        results.ExitCode.ShouldBe(2);
    }

    [Fact]
    public async Task skips_are_not_runs()
    {
        var results = await new Soak(suite((uid, _, _) => uid == one.Uid ? WorkerTestState.Skipped : WorkerTestState.Passed, one, two))
        {
            Times = 5
        }.Run();

        results.Tests[0].Runs.ShouldBe(0);
        results.Tests[0].FailureRate.ShouldBeNull();
        results.ExitCode.ShouldBe(0);

        // But a soak in which nothing ran at all has shown nothing
        (await new Soak(suite((_, _, _) => WorkerTestState.Skipped, one)) { Times = 5 }.Run()).ExitCode.ShouldBe(2);
        (await new Soak(suite((_, _, _) => WorkerTestState.Passed)) { Times = 5 }.Run()).ExitCode.ShouldBe(2);
    }

    // ------------------------------------------------------------------- selection

    [Fact]
    public async Task selecting_what_the_suite_cannot_name_aborts_before_running()
    {
        var factory = suite((_, _, _) => WorkerTestState.Passed, one);

        var results = await new Soak(factory) { Specifications = SpecSelection.Of(["Alpha/one"]) }.Run();

        results.AbortReason!.ShouldContain("no spec manifest");
        results.ExitCode.ShouldBe(2);
        factory.RunningWorkers.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_filter_narrows_a_suite_that_has_no_identities()
    {
        var results = await new Soak(suite((_, _, _) => WorkerTestState.Passed, one, two))
        {
            Times = 2, Filter = test => test.DisplayName.EndsWith("two", StringComparison.Ordinal)
        }.Run();

        results.Tests.ShouldHaveSingleItem().Uid.ShouldBe(two.Uid);
    }

    /// <summary>The sample in docs/bobcat-tool.md, compiled and run.</summary>
    [Fact]
    public async Task a_soak_host_of_your_own()
    {
        var factory = suite((_, _, _) => WorkerTestState.Passed, one);
        var output = new StringWriter();

        // #region soak-host
        // The factory carries what each lane connects to, exactly as it does for a Supervisor
        var soak = new Soak(factory)
        {
            Times = 100,
            MaxParallelWorkers = 4,
            StopAfterFailures = 10,
            TimeBudget = TimeSpan.FromMinutes(10),
            Filter = test => test.DisplayName.Contains("Alpha")
        };

        var results = await soak.Run();
        output.WriteLine(SoakReport.ToText(results)); // or ToJson
        var exitCode = results.ExitCode;              // 0 stable, 1 something failed, 2 not established
        // #endregion soak-host

        exitCode.ShouldBe(0);
        output.ToString().ShouldContain("0 of 100 runs failed");
    }

    // ------------------------------------------------------------------- interleaved

    private static readonly WorkerTest[] others =
        [.. Enumerable.Range(1, 30).Select(i => FakeWorkerFactory.InClass($"Ns.Other{i:00}", "neighbour"))];

    [Fact]
    public async Task interleaved_runs_the_selected_test_among_a_fresh_sample_of_the_others_and_counts_only_it()
    {
        var factory = suite((_, _, _) => WorkerTestState.Passed, [one, .. others]);

        var results = await new Soak(factory)
        {
            Times = 6, Neighbours = 5, Seed = 42, Filter = test => test.Uid == one.Uid
        }.Run();

        results.Tests.ShouldHaveSingleItem().Runs.ShouldBe(6);
        results.Seed.ShouldBe(42);
        results.Neighbours.ShouldBe(5);
        results.NeighbourPool.ShouldBe(30);

        var requests = factory.RunningWorkers.Single().Runs.Select(r => r!).ToList();
        requests.Count.ShouldBe(6);
        requests.ShouldAllBe(r => r.Count == 6 && r.Contains(one.Uid) && r.Distinct().Count() == 6);
        requests.Select(r => string.Join(",", r.Order())).Distinct().Count().ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task the_same_seed_draws_the_same_neighbours_whichever_lane_runs_the_repetition()
    {
        async Task<List<string>> draw(int seed, int workers)
        {
            var factory = suite((_, _, _) => WorkerTestState.Passed, [one, .. others]);
            await new Soak(factory)
            {
                Times = 8, Neighbours = 4, Seed = seed, MaxParallelWorkers = workers, Filter = test => test.Uid == one.Uid
            }.Run();

            return [.. factory.RunningWorkers.SelectMany(w => w.Runs).Select(r => string.Join(",", r!.Order())).Order()];
        }

        (await draw(7, 1)).ShouldBe(await draw(7, 3));
        (await draw(7, 1)).ShouldNotBe(await draw(8, 1));
    }

    [Fact]
    public async Task a_failure_names_the_neighbour_that_failed_just_before_it()
    {
        var culprit = others[0];
        var factory = new FakeWorkerFactory
        {
            Tests = [one, .. others],
            Outcome = (uid, _, worker) => uid == culprit.Uid ? WorkerTestState.Failed
                // Fails exactly when the culprit already ran in this request, before it
                : uid == one.Uid && worker.Runs[^1]!.TakeWhile(x => x != one.Uid).Contains(culprit.Uid) ? WorkerTestState.Failed
                : WorkerTestState.Passed
        };

        var results = await new Soak(factory)
        {
            Times = 40, Neighbours = 10, Seed = 1, Filter = test => test.Uid == one.Uid
        }.Run();

        var test = results.Tests.ShouldHaveSingleItem();
        test.Failed.ShouldBeGreaterThan(0);
        var failure = test.Failures.ShouldHaveSingleItem();
        failure.FailedNeighbours.ShouldHaveSingleItem().ShouldBe(new SoakNeighbour(culprit.DisplayName, test.Failed));

        var text = SoakReport.ToText(results);
        text.ShouldContain($"Interleaved: 10 of 30 other test(s) in every repetition, not counted; seed 1 (--seed 1 replays it)");
        text.ShouldContain($"{test.Failed} of {test.Failed} just after a neighbour failed: {culprit.DisplayName}");
        SoakLedger.From(results, "s").ShouldHaveSingleItem().Mode.ShouldBe("interleaved");
    }

    [Fact]
    public async Task an_isolated_test_gets_no_neighbours_and_no_neighbour_is_ever_isolated()
    {
        var alone = FakeWorkerFactory.InClass("Ns.Gamma", "alone", "Isolated=true");
        var loner = FakeWorkerFactory.InClass("Ns.Delta", "loner", "Isolated=true");
        var factory = suite((_, _, _) => WorkerTestState.Passed, [one, alone, loner, .. others]);

        var results = await new Soak(factory)
        {
            Times = 3, Neighbours = 50, Filter = test => test.Uid == one.Uid || test.Uid == alone.Uid
        }.Run();

        results.NeighbourPool.ShouldBe(30);
        var requests = factory.RunningWorkers.SelectMany(w => w.Runs).Select(r => r!).ToList();
        requests.Where(r => r.Contains(alone.Uid)).ShouldAllBe(r => r.Count == 1);
        requests.ShouldAllBe(r => !r.Contains(loner.Uid));
        requests.Where(r => r.Contains(one.Uid)).ShouldAllBe(r => r.Count == 31);
    }

    // ------------------------------------------------------------------- the ledger

    [Fact]
    public async Task a_soaks_ledger_records_say_how_each_test_was_run_and_how_it_failed()
    {
        var alone = FakeWorkerFactory.InClass("Ns.Gamma", "alone", "Isolated=true");
        var factory = new FakeWorkerFactory
        {
            Tests = [one, two, alone],
            Outcome = (uid, attempt, _) => uid == one.Uid && attempt % 4 == 0 ? WorkerTestState.Failed
                : uid == two.Uid ? WorkerTestState.Skipped
                : WorkerTestState.Passed,
            ErrorType = (_, _) => "System.TimeoutException",
            ErrorMessageFor = (_, _) => "timed out"
        };

        var results = await new Soak(factory) { Times = 8, MaxParallelWorkers = 2, Commit = "abc1234" }.Run();
        var records = SoakLedger.From(results, "s1");

        // A test with no verdict has nothing to record
        records.Select(x => x.DisplayName).ShouldBe([one.DisplayName, alone.DisplayName], ignoreOrder: true);

        var flaky = records.Single(x => x.DisplayName == one.DisplayName);
        flaky.SoakId.ShouldBe("s1");
        flaky.At.ShouldBe(results.StartedAt);
        flaky.Mode.ShouldBe("parallel");
        flaky.Workers.ShouldBe(2);
        flaky.Runs.ShouldBe(8);
        flaky.Failed.ShouldBe(results.Tests.Single(t => t.Uid == one.Uid).Failed);
        flaky.Failed.ShouldBeGreaterThan(0);
        flaky.Commit.ShouldBe("abc1234");
        flaky.RangeLow.ShouldBe(results.Tests.Single(t => t.Uid == one.Uid).Range!.Low);
        flaky.Causes.ShouldHaveSingleItem().ShouldBe(new Bobcat.Ledger.LedgerSoakCause("System.TimeoutException", "timed out", flaky.Failed));

        var isolated = records.Single(x => x.DisplayName == alone.DisplayName);
        isolated.Mode.ShouldBe("isolated");
        isolated.Workers.ShouldBe(1);
        isolated.Causes.ShouldBeEmpty();
    }

    // ------------------------------------------------------------------- the report

    [Fact]
    public async Task failures_that_differ_only_in_what_varies_are_one_failure()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [one],
            Outcome = (_, _, _) => WorkerTestState.Failed,
            ErrorType = (_, attempt) => attempt == 4 ? "System.InvalidOperationException" : "System.TimeoutException",
            ErrorMessageFor = (_, attempt) => $"order {Guid.NewGuid()} took {attempt} seconds"
        };

        var results = await new Soak(factory) { Times = 5 }.Run();

        results.Tests.Single().Failures.Select(f => (f.ErrorType, f.Count)).ShouldBe(
            [("System.TimeoutException", 4), ("System.InvalidOperationException", 1)]);
    }

    [Theory]
    [InlineData(0, 100, 0, 0.037)]
    [InlineData(0, 200, 0, 0.0188)]
    [InlineData(3, 200, 0.0051, 0.0432)]
    [InlineData(100, 100, 0.963, 1)]
    public void the_range_is_the_wilson_interval(int failures, int runs, double low, double high)
    {
        var range = FailureRange.For(failures, runs);

        range.Low.ShouldBe(low, 0.0005);
        range.High.ShouldBe(high, 0.0005);
    }

    [Fact]
    public async Task the_report_states_the_rate_the_causes_and_a_line_to_paste()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [one],
            Outcome = (u, a, w) => failsEveryTenth(u, a, w),
            ErrorType = (_, _) => "System.TimeoutException",
            ErrorMessageFor = (_, _) => "the broker did not answer",
            Duration = (_, attempt) => TimeSpan.FromMilliseconds(attempt)
        };

        var results = await new Soak(factory) { Times = 200, Commit = "abc1234" }.Run();
        var text = SoakReport.ToText(results);

        text.ShouldContain("20 of 200 runs failed (10%, 95% range 6.6% to 14.9%)");
        text.ShouldContain("x20 System.TimeoutException: the broker did not answer");
        text.ShouldContain("repetition 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 and 10 more");
        text.ShouldContain("median 100ms, p95 190ms, slowest 200ms (repetition 200)");
        text.ShouldContain(" at abc1234: 20 of 200 runs failed (10%, 95% range 6.6% to 14.9%), serial in one process; System.TimeoutException x20");
        text.ShouldNotContain("copies of themselves");

        var json = JsonDocument.Parse(SoakReport.ToJson(results)).RootElement;
        var test = json.GetProperty("tests")[0];
        test.GetProperty("failureRate").GetDouble().ShouldBe(0.1);
        test.GetProperty("durations").GetProperty("slowestRepetition").GetInt32().ShouldBe(200);
        test.GetProperty("failures")[0].GetProperty("repetitions").GetArrayLength().ShouldBe(20);
        json.GetProperty("exitCode").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task a_failure_in_parallel_comes_with_the_warning_about_shared_databases()
    {
        var results = await new Soak(suite((_, _, _) => WorkerTestState.Failed, one)) { Times = 2, MaxParallelWorkers = 2 }.Run();

        SoakReport.ToText(results).ShouldContain("against copies of themselves");
    }
}
