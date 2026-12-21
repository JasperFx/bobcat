using Bobcat.Ledger;
using Bobcat.Resilience;
using Shouldly;

namespace Bobcat.Supervisor.Tests.JUnitPlatform;

/// <summary>
/// A JVM suite under the supervisor, end to end (bobcat#982): lanes each with their own environment,
/// an opt-in retry alone in a fresh JVM and reported as flaky, a stall, the heartbeat, and a second
/// run balanced from the first run's ledger — the issue's "done when", against the sample suite.
/// </summary>
public class JUnitPlatformSupervisorTests
{
    private static readonly string[] supervisedClasses = ["Passing", "Outer", "Flaky", "Slow"];

    private sealed class Observer : ISupervisorObserver
    {
        public List<SupervisorHeartbeat> Heartbeats { get; } = [];
        public List<WorkerLaunchContext> Launched { get; } = [];

        public void Heartbeat(SupervisorHeartbeat heartbeat)
        {
            lock (Heartbeats) Heartbeats.Add(heartbeat);
        }

        public void WorkerStarted(WorkerLaunchContext worker)
        {
            lock (Launched) Launched.Add(worker);
        }
    }

    private static Supervisor supervisorFor(JvmTestSuite suite, string output, string state, List<string> log) =>
        new(new JUnitPlatformWorkerFactory(suite)
        {
            WorkerJar = JvmSample.WorkerJar,
            // The lane's own resource, by environment variable, exactly as a .NET lane gets its database.
            EnvironmentFor = worker => new Dictionary<string, string>
            {
                ["BOBCAT_SAMPLE_LANE"] = worker.Lane.ToString(),
                ["BOBCAT_SAMPLE_OUT"] = output,
                ["BOBCAT_SAMPLE_STATE"] = state,
                ["BOBCAT_SAMPLE_SLEEP_MS"] = "2500"
            }
        })
        {
            MaxParallelWorkers = 2,
            TestFilter = test => supervisedClasses.Any(c => JUnitPlatformWorkerFactory.OutermostClass(test) == "bobcat.sample." + c),
            RetryBudget = new RetryBudget { MaxAttemptsPerTest = 3 },
            StallThreshold = TimeSpan.FromMilliseconds(500),
            HeartbeatInterval = TimeSpan.FromMilliseconds(250),
            Log = line => { lock (log) log.Add(line); }
        };

    [JvmFact]
    public async Task a_jvm_suite_runs_on_two_lanes_with_an_opt_in_retry_a_stall_and_a_heartbeat()
    {
        var suite = await JvmSample.Built();
        var output = JvmSample.ScratchDirectory();
        var state = JvmSample.ScratchDirectory();
        var log = new List<string>();
        var observer = new Observer();

        var supervisor = supervisorFor(suite, output, state, log);
        supervisor.AddObserver(observer);
        var results = await supervisor.Run();

        results.ExitCode.ShouldBe(0, string.Join(Environment.NewLine, log));
        results.Lanes.ShouldBe(2);

        // The opt-in retry: @Tag("retry-2") failed once, passed alone in a fresh JVM, and is reported
        // as a pass on retry — never folded into a clean pass.
        var flaky = results.PassedOnRetry.ShouldHaveSingleItem();
        flaky.DisplayName.ShouldBe("bobcat.sample.Flaky.fails once()");
        flaky.AttemptCount.ShouldBe(2);
        results.CleanPasses.ShouldNotContain(t => t.Uid == flaky.Uid);

        // A @Nested class runs in the JVM its enclosing class runs in.
        var outerLane = results.LanePlan.Single(l => l.Uids.Contains(JvmSample.Uid("Outer", "outside()")));
        outerLane.Uids.ShouldContain("[engine:junit-jupiter]/[class:bobcat.sample.Outer]/[nested-class:Inner]/[method:inside()]");

        // Each lane's worker got its own lane number.
        observer.Launched.Where(w => w.Purpose == WorkerPurpose.Lane).Select(w => w.Lane).Distinct().Order().ShouldBe([0, 1]);
        Directory.GetFiles(output, "lane-*").ShouldHaveSingleItem().ShouldNotContain("lane-none");

        // Stall and heartbeat: reporting, not action.
        results.StalledTests.ShouldContain(s => s.DisplayName == "bobcat.sample.Slow.sleeps()");
        observer.Heartbeats.ShouldNotBeEmpty();
        log.ShouldContain(line => line.Contains("STALLED"));

        // The ledger: the flake is recorded as one, with what cleared it.
        var observations = SupervisorLedger.From(results, "run-1", DateTimeOffset.UtcNow);
        var recorded = observations.Single(o => o.Uid == flaky.Uid);
        recorded.Outcome.ShouldBe(nameof(RunOutcome.PassOnRetry));
        recorded.ClearedBy.ShouldBe(nameof(DispositionKind.RetryInFreshProcess));

        var ledger = TestLedger.Empty().Record(observations);
        ledger.Tests.Keys.ShouldContain("bobcat.sample.Flaky.fails once()");

        // The second run balances its lanes on the first run's durations, matched by display name.
        var second = supervisorFor(suite, JvmSample.ScratchDirectory(), state, log);
        second.KnownTestDurations = TestLedger.FromJson(ledger.ToJson()).KnownDurations();
        var rerun = await second.Run();

        rerun.ExitCode.ShouldBe(0);
        rerun.DurationCoverage.ShouldNotBeNull();
        rerun.DurationCoverage!.Matched.ShouldBe(rerun.DurationCoverage.Tests);
        rerun.PassedOnRetry.ShouldBeEmpty();
    }

    [JvmFact]
    public async Task a_failure_with_no_retry_tag_is_never_retried_and_fails_the_run()
    {
        var suite = await JvmSample.Built();
        var supervisor = new Supervisor(JvmSample.Factory(suite))
        {
            TestFilter = test => test.TestClass == "bobcat.sample.Failing",
            RetryBudget = new RetryBudget { MaxAttemptsPerTest = 3 }
        };

        var results = await supervisor.Run();

        results.ExitCode.ShouldBe(1);
        results.Failed.Count.ShouldBe(2);
        results.Failed.ShouldAllBe(t => t.AttemptCount == 1);
    }

    [JvmFact]
    public async Task a_worker_that_dies_leaves_its_tests_indeterminate_and_the_run_exits_2()
    {
        var suite = await JvmSample.Built();
        var supervisor = new Supervisor(JvmSample.Factory(suite, new Dictionary<string, string> { ["BOBCAT_SAMPLE_CRASH"] = "1" }))
        {
            TestFilter = test => test.TestClass == "bobcat.sample.Crashes"
        };

        var results = await supervisor.Run();

        results.ExitCode.ShouldBe(2);
        results.Indeterminate.ShouldHaveSingleItem();
        results.WorkerFaults.ShouldNotBeEmpty();
    }
}
