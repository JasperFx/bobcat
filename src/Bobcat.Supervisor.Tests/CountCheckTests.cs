using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>bobcat#992: a suite's counts against a record kept in the repository, outside a gate.</summary>
public class CountCheckTests : IDisposable
{
    private const string Unit = "CoreTests.net10.0";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bobcat-count-check", Guid.NewGuid().ToString("N"));

    private string counts => Path.Combine(_root, "test-counts.json");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private void given(int discovered, int skipped)
        => GateCounts.Empty().Record(Unit, new UnitCounts(discovered, skipped)).Save(counts);

    private static async Task<SupervisorResults> run(int passing, int skipped = 0, RunShard? shard = null,
        WorkerTestState outcome = WorkerTestState.Passed)
    {
        // A class each, so a shard has something to share out
        var factory = new FakeWorkerFactory
        {
            Tests = Enumerable.Range(1, passing).Select(i => FakeWorkerFactory.InClass($"Suite{i}", $"passes{i}"))
                .Concat(Enumerable.Range(1, skipped).Select(i => FakeWorkerFactory.InClass("Skips", $"skipped{i}")))
                .ToList(),
            Outcome = (uid, _, _) => uid.Contains("skipped") ? WorkerTestState.Skipped : outcome
        };

        return await new Supervisor(factory) { Shard = shard }.Run(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task the_same_counts_pass()
    {
        given(5, 1);
        var results = await run(4, 1);

        var check = CountCheck.Against(counts, Unit, results);

        check.Failed.ShouldBeFalse(check.Message);
        check.Message.ShouldBe($"Counts passed: {Unit} discovered 5, skipped 1, as recorded.");
        check.ExitCodeFor(results).ShouldBe(0);
    }

    [Theory]
    [InlineData(3, 1, "discovered 6 → 4 (2 fewer)")]
    [InlineData(3, 3, "skipped 1 → 3 (2 more)")]
    [InlineData(0, 0, "ran no tests (discovered 6 last time)")]
    public async Task a_green_run_that_tests_less_fails(int passing, int skipped, string change)
    {
        given(6, 1);
        var results = await run(passing, skipped);
        results.ExitCode.ShouldBe(0);

        var check = CountCheck.Against(counts, Unit, results);

        check.Failed.ShouldBeTrue();
        check.Message.ShouldContain($"COUNTS FAILED: {Unit} {change}");
        check.ExitCodeFor(results).ShouldBe(1);

        // Checking never moves the record, or the next run would pass
        GateCounts.Read(counts).For(Unit).ShouldBe(new UnitCounts(6, 1));
    }

    [Fact]
    public async Task more_tests_pass_and_say_to_record_them()
    {
        given(5, 1);

        var check = CountCheck.Against(counts, Unit, await run(8, 1));

        check.Failed.ShouldBeFalse();
        check.Message.ShouldContain("discovered 9, skipped 1, better than the recorded discovered 5, skipped 1");
    }

    [Fact]
    public async Task an_unusable_record_is_a_failure_and_never_a_first_run()
    {
        var results = await run(3);

        CountCheck.Against(counts, Unit, results).Message.ShouldContain("There is no count record at");

        GateCounts.Empty().Record("Other.net10.0", new UnitCounts(1, 0)).Save(counts);
        var missing = CountCheck.Against(counts, Unit, results);
        missing.Failed.ShouldBeTrue();
        missing.Message.ShouldContain($"has nothing for {Unit}; it has Other.net10.0.");

        // A merge conflict, which is how a committed file breaks
        await File.WriteAllTextAsync(counts, "<<<<<<< HEAD\n{}", TestContext.Current.CancellationToken);
        CountCheck.Against(counts, Unit, results).Failed.ShouldBeTrue();
        CountCheck.Record(counts, Unit, results).Failed.ShouldBeTrue();
        (await File.ReadAllTextAsync(counts, TestContext.Current.CancellationToken)).ShouldStartWith("<<<<<<<");
    }

    [Fact]
    public async Task recording_keeps_the_other_suites_and_says_what_changed()
    {
        GateCounts.Empty().Record("Zed.net10.0", new UnitCounts(1, 0)).Record(Unit, new UnitCounts(9, 0)).Save(counts);

        var check = CountCheck.Record(counts, Unit, await run(3, 1));

        check.Failed.ShouldBeFalse(check.Message);
        check.Message.ShouldContain("discovered 4, skipped 1, was discovered 9, skipped 0");
        GateCounts.Read(counts).For(Unit).ShouldBe(new UnitCounts(4, 1));
        GateCounts.Read(counts).For("Zed.net10.0").ShouldBe(new UnitCounts(1, 0));

        // Sorted, so a commit shows only what moved
        var text = await File.ReadAllTextAsync(counts, TestContext.Current.CancellationToken);
        text.IndexOf(Unit, StringComparison.Ordinal).ShouldBeLessThan(text.IndexOf("Zed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task counts_that_cannot_be_trusted_are_not_recorded()
    {
        CountCheck.Record(counts, Unit, await run(0)).Message.ShouldContain("ran no tests");
        CountCheck.Record(counts, Unit, await run(3, outcome: WorkerTestState.Indeterminate)).Message.ShouldContain("left results unknown");
        CountCheck.Record(counts, Unit, await run(4, shard: new RunShard(1, 2))).Message.ShouldContain("one leg of a sharded run");

        File.Exists(counts).ShouldBeFalse();
    }

    [Fact]
    public async Task a_leg_of_a_sharded_run_is_judged_on_the_whole_suite()
    {
        given(6, 1);

        foreach (var index in new[] { 1, 2, 3 })
        {
            var leg = await run(5, 1, new RunShard(index, 3));
            leg.Tests.Count.ShouldBeLessThan(6);

            var check = CountCheck.Against(counts, Unit, leg);
            check.Failed.ShouldBeFalse(check.Message);
            check.Message.ShouldContain("in this leg), as recorded");

            CountCheck.Against(counts, Unit, await run(4, 1, new RunShard(index, 3))).Failed.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task an_aborted_run_is_left_to_its_own_exit_code()
    {
        given(6, 1);
        var aborted = new SupervisorResults { Tests = (await run(1)).Tests, AbortReason = "the database is gone" };

        var check = CountCheck.Against(counts, Unit, aborted);

        check.Failed.ShouldBeFalse();
        check.Message.ShouldContain("Counts not checked");
        check.ExitCodeFor(aborted).ShouldBe(2);
    }

    /// <summary>The docs' sample: the check in a supervisor host of your own.</summary>
    [Fact]
    public async Task from_a_host()
    {
        GateCounts.Empty().Record("MyApp.Tests.net10.0", new UnitCounts(3, 0)).Save(counts);
        var countsFile = counts;
        var supervisor = new Supervisor(new FakeWorkerFactory { Tests = [FakeWorkerFactory.InClass("Suite", "passes")], Outcome = (_, _, _) => WorkerTestState.Passed });
        var recording = false;

        // #region count-check-host
        var results = await supervisor.Run();

        // The file is committed; `recording` is a parameter of your build
        var counted = recording
            ? CountCheck.Record(countsFile, "MyApp.Tests.net10.0", results)
            : CountCheck.Against(countsFile, "MyApp.Tests.net10.0", results);

        Console.WriteLine(counted.Message);
        var exitCode = counted.ExitCodeFor(results);
        // #endregion count-check-host

        counted.Message.ShouldContain("discovered 3 → 1 (2 fewer)");
        exitCode.ShouldBe(1);
    }
}
