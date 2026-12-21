using Shouldly;

namespace Bobcat.Supervisor.Tests.JUnitPlatform;

/// <summary>
/// The JUnit Platform worker and its client against a real JVM and a real Jupiter suite
/// (<c>jvm/sample-suite</c>, bobcat#982): every case the client has to map faithfully onto the
/// supervisor's outcomes.
/// </summary>
public class JUnitPlatformWorkerClientTests
{
    private static async Task<JUnitPlatformWorkerClient> launch(IReadOnlyDictionary<string, string>? environment = null)
    {
        var suite = await JvmSample.Built();
        return await JUnitPlatformWorkerClient.Launch(suite, JvmSample.WorkerJar, environment);
    }

    [JvmFact]
    public async Task discovery_lists_each_test_with_a_stable_id_a_unique_name_its_class_and_its_tags()
    {
        await using var worker = await launch();
        var tests = await worker.Discover();

        var adds = tests.Single(t => t.Uid == JvmSample.Uid("Passing", "adds()"));
        // Jupiter's own display name is "adds()", shared by every class that has one; the ledger keys
        // durations by display name, so the worker qualifies it.
        adds.DisplayName.ShouldBe("bobcat.sample.Passing.adds()");
        adds.TestClass.ShouldBe("bobcat.sample.Passing");
        adds.TestMethod.ShouldBe("adds");

        // A parameterized method is one test: its invocations exist only once it runs.
        tests.ShouldContain(t => t.Uid == JvmSample.Uid("Parameterized", "second row fails(int)", "test-template"));
        tests.ShouldNotContain(t => t.Uid.Contains("test-template-invocation"));

        var inner = tests.Single(t => t.Uid.EndsWith("[method:inside()]"));
        inner.TestClass.ShouldBe("bobcat.sample.Outer$Inner");

        // @Tag("retry-2") is the JVM spelling of [Trait("Retry", "2")].
        var flaky = tests.Single(t => t.Uid == JvmSample.Uid("Flaky", "fails once()"));
        flaky.Traits["Retry"].ShouldBe("2");
        flaky.Traits[JUnitPlatformTags.TagsTrait].ShouldBe("retry-2");

        worker.ProcessId.ShouldNotBeNull();
        worker.SampleWorkingSet().ShouldNotBeNull().ShouldBeGreaterThan(0);
        worker.StartupTime.ShouldNotBeNull();
        worker.Ready!["engines"]!.AsArray().Select(e => e!.GetValue<string>()).ShouldContain("junit-jupiter");
    }

    [JvmFact]
    public async Task a_run_reports_exactly_what_it_asked_for_with_every_case_mapped()
    {
        await using var worker = await launch();
        var updates = new List<WorkerTestUpdate>();
        worker.OnTestUpdate(update => { lock (updates) updates.Add(update); });

        string[] asked =
        [
            JvmSample.Uid("Passing", "adds()"),
            JvmSample.Uid("Passing", "writes to stdout()"),
            JvmSample.Uid("Failing", "assertion fails()"),
            JvmSample.Uid("Failing", "throws()"),
            JvmSample.Uid("Parameterized", "second row fails(int)", "test-template"),
            JvmSample.Uid("Parameterized", "repeated()", "test-template"),
            JvmSample.Uid("BrokenSetup", "first()"),
            JvmSample.Uid("Skips", "disabled()"),
            JvmSample.Uid("Skips", "assumption fails()"),
            "[engine:junit-jupiter]/[class:bobcat.sample.Outer]/[nested-class:Inner]/[method:inside()]",
            "[engine:junit-jupiter]/[class:bobcat.sample.Gone]/[method:renamed()]"
        ];

        var result = await worker.Run(asked);

        result.Crashed.ShouldBeFalse();
        result.ProcessId.ShouldBe(worker.ProcessId);
        result.Outcomes.Select(o => o.Uid).ShouldBe(asked, ignoreOrder: true);

        WorkerOutcome outcome(string uid) => result.Outcomes.Single(o => o.Uid == uid);

        var adds = outcome(asked[0]);
        adds.State.ShouldBe(WorkerTestState.Passed);
        adds.Duration.ShouldNotBeNull();

        // Bytes a test writes to file descriptor 1 must not break the protocol.
        outcome(asked[1]).State.ShouldBe(WorkerTestState.Passed);

        var assertion = outcome(asked[2]);
        assertion.State.ShouldBe(WorkerTestState.Failed);
        assertion.ErrorType.ShouldBe("org.opentest4j.AssertionFailedError");
        assertion.ErrorMessage.ShouldContain("arithmetic");
        assertion.StackTrace.ShouldContain("bobcat.sample.Failing");

        var thrown = outcome(asked[3]);
        thrown.State.ShouldBe(WorkerTestState.Error);
        thrown.ErrorType.ShouldBe("java.lang.IllegalStateException");

        // Worst invocation wins, and the message names the row.
        var parameterized = outcome(asked[4]);
        parameterized.State.ShouldBe(WorkerTestState.Failed);
        parameterized.ErrorMessage.ShouldContain("row 2");

        outcome(asked[5]).State.ShouldBe(WorkerTestState.Passed);

        // A @BeforeAll that threw: JUnit reports nothing for the tests, the worker says why.
        var broken = outcome(asked[6]);
        broken.State.ShouldBe(WorkerTestState.Error);
        broken.ErrorMessage.ShouldContain("the fixture could not start");

        outcome(asked[7]).State.ShouldBe(WorkerTestState.Skipped);
        outcome(asked[8]).State.ShouldBe(WorkerTestState.Skipped);
        outcome(asked[9]).State.ShouldBe(WorkerTestState.Passed);

        // A uid that resolves to nothing must not fail the rest (JUnit 6 makes it a critical
        // discovery issue for the whole engine); it is indeterminate, said by name.
        var gone = outcome(asked[10]);
        gone.State.ShouldBe(WorkerTestState.Indeterminate);
        gone.ErrorMessage.ShouldContain("could not find this test");

        lock (updates)
        {
            updates.ShouldContain(u => u.Uid == asked[0] && u.InProgress);
            updates.ShouldContain(u => u.Uid == asked[0] && u.State == WorkerTestState.Passed);
            updates.Single(u => u.Uid == asked[2] && !u.InProgress).ErrorMessage.ShouldContain("arithmetic");
        }
    }

    [JvmFact]
    public async Task one_worker_serves_several_runs_and_each_run_reports_only_its_own_tests()
    {
        await using var worker = await launch();

        var first = await worker.Run([JvmSample.Uid("Passing", "adds()")]);
        var second = await worker.Run([JvmSample.Uid("Failing", "throws()")]);

        first.Outcomes.ShouldHaveSingleItem().State.ShouldBe(WorkerTestState.Passed);
        second.Outcomes.ShouldHaveSingleItem().State.ShouldBe(WorkerTestState.Error);
    }

    [JvmFact]
    public async Task a_jvm_that_dies_mid_run_leaves_its_test_indeterminate_with_the_exit_code_and_last_words()
    {
        await using var worker = await launch(new Dictionary<string, string> { ["BOBCAT_SAMPLE_CRASH"] = "1" });

        var exits = JvmSample.Uid("Crashes", "exits the jvm()");
        var neverReached = JvmSample.Uid("Passing", "adds()");
        var result = await worker.Run([exits, neverReached]);

        result.Crashed.ShouldBeTrue();
        result.ExitCode.ShouldBe(17);
        result.Fault.ShouldContain("exited with code 17");
        result.Fault.ShouldContain("about to call System.exit(17)");

        // Silence is not a verdict: neither the test that was running nor the one never reached failed.
        result.Outcomes.ShouldAllBe(o => o.State == WorkerTestState.Indeterminate);
        result.Outcomes.ShouldAllBe(o => o.ErrorMessage!.Contains("exited with code 17"));
    }

    [JvmFact]
    public async Task kill_ends_a_wedged_worker_and_its_run_completes_indeterminate()
    {
        await using var worker = await launch(new Dictionary<string, string> { ["BOBCAT_SAMPLE_SLEEP_MS"] = "60000" });

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.OnTestUpdate(update => { if (update.InProgress) started.TrySetResult(); });

        var sleeps = JvmSample.Uid("Slow", "sleeps()");
        var run = worker.Run([sleeps]);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await worker.Kill("stalled");
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30));

        result.Crashed.ShouldBeTrue();
        result.Outcomes.ShouldHaveSingleItem().State.ShouldBe(WorkerTestState.Indeterminate);
    }

    [JvmFact]
    public async Task a_classpath_without_the_junit_launcher_is_refused_at_launch_with_the_fix()
    {
        await JvmSample.Built();
        var scratch = JvmSample.ScratchDirectory();
        var classpath = Path.Combine(scratch, "classpath.txt");

        // The sample's classpath minus junit-platform-launcher: what a Gradle 9 build that never
        // declared testRuntimeOnly("org.junit.platform:junit-platform-launcher") gives the worker.
        var entries = JvmSample.Suite().ReadClasspath().Where(e => !Path.GetFileName(e).StartsWith("junit-platform-launcher"));
        await File.WriteAllLinesAsync(classpath, entries);

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => JUnitPlatformWorkerClient.Launch(new JvmTestSuite("no-launcher", classpath), JvmSample.WorkerJar));

        error.Message.ShouldContain("junit-platform-launcher");
    }
}
