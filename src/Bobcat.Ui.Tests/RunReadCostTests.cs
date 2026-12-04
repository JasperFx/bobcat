using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// What a host reading the registry pays (critterstack#15): the visible scenarios are computed once per change, not
/// once per read (bobcat#885), and a change says which runs it touched (bobcat#887).
/// </summary>
public class RunReadCostTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-runs-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static readonly DateTimeOffset at = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- bobcat#885

    [Fact]
    public void reading_the_scenarios_twice_with_no_change_between_reuses_one_set()
    {
        var run = new RunProjection(Guid.NewGuid());
        run.Apply(new ScenarioStarted(run.RunId, "Calc/adds", "Calc", "adds", 1, at));

        var first = run.ResidentScenarios!;
        run.ResidentScenarios!.ShouldBeSameAs(first);
        run.ScenarioCount.ShouldBe(1);
    }

    [Fact]
    public void a_step_event_leaves_the_set_alone_and_a_new_scenario_replaces_it()
    {
        var run = new RunProjection(Guid.NewGuid());
        run.Apply(new ScenarioStarted(run.RunId, "Calc/adds", "Calc", "adds", 1, at));
        var before = run.ResidentScenarios!;

        run.Apply(new StepStarted(run.RunId, "Calc/adds", "s1", "Given", "a calculator"));
        run.Apply(new StepFinished(run.RunId, "Calc/adds", "s1", "ok", 3, null));
        run.Apply(new RunHeartbeat(run.RunId, at));
        run.ResidentScenarios!.ShouldBeSameAs(before);

        run.Apply(new ScenarioStarted(run.RunId, "Calc/subtracts", "Calc", "subtracts", 1, at));
        run.ResidentScenarios!.ShouldNotBeSameAs(before);
        run.ResidentScenarios!.Select(x => x.Uid).ShouldBe(["Calc/adds", "Calc/subtracts"]);
    }

    [Fact]
    public void the_worker_publishing_a_forwarded_tests_scenario_hides_the_mirror_whichever_arrives_first()
    {
        // The forwarded test arrives first and is visible on its own; once the worker's scenario of the same title
        // arrives, the cached set must be recomputed, or the board counts the test twice
        var run = new RunProjection(Guid.NewGuid());
        run.Apply(new TestFinished(run.RunId, "a1", "Specs.Calc.adds", "Passed", 5, 0, at));
        run.ResidentScenarios!.Select(x => x.Uid).ShouldBe(["a1"]);

        run.Apply(new ScenarioFinished(run.RunId, "Calc/adds", "CleanPass", 1, 5, null));

        run.ResidentScenarios!.Select(x => x.Uid).ShouldBe(["Calc/adds"]);
        run.ScenarioCount.ShouldBe(1);
    }

    [Fact]
    public void a_scenario_the_forwarded_stream_named_first_is_recomputed_when_the_worker_claims_it()
    {
        // One uid, both streams: the forwarded start sets the display name, the worker's start takes the scenario over
        var run = new RunProjection(Guid.NewGuid());
        run.Apply(new TestStarted(run.RunId, "Calc/adds", "Specs.Calc.adds", 0, at));
        run.Apply(new ScenarioStarted(run.RunId, "Calc/other", "Calc", "adds", 1, at));
        var before = run.ResidentScenarios!;

        run.Apply(new ScenarioStarted(run.RunId, "Calc/adds", "Calc", "adds", 1, at));

        run.ResidentScenarios!.ShouldNotBeSameAs(before);
    }

    [Fact]
    public void the_shared_set_cannot_be_changed_by_a_reader()
    {
        var run = new RunProjection(Guid.NewGuid());
        run.Apply(new ScenarioStarted(run.RunId, "Calc/adds", "Calc", "adds", 1, at));

        (run.ResidentScenarios! as IList<ScenarioProjection>)?.IsReadOnly.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- bobcat#887

    [Fact]
    public void a_batch_says_which_runs_it_touched_and_which_finished()
    {
        using var registry = new MonitorRunRegistry(_dataPath, TimeSpan.Zero, 0);
        var finishing = Guid.NewGuid();
        var live = Guid.NewGuid();
        var untouched = Guid.NewGuid();
        registry.Record([new RunStarted(untouched, "Other", "/repo", "main", "in-process", at, 1)]);

        var changes = new List<RunChanges>();
        var bare = 0;
        registry.RunsChanged += changes.Add;
        registry.Changed += () => bare++;

        registry.Record([
            new RunStarted(finishing, "Calc", "/repo", "main", "in-process", at, 1),
            new RunStarted(live, "Orders", "/repo", "main", "in-process", at, 1),
            new ScenarioFinished(finishing, "Calc/adds", "CleanPass", 1, 20, null),
            new RunFinished(finishing, 0, 1, 0, 0, 0, at.AddMinutes(1)),
        ]);

        bare.ShouldBe(1);
        var change = changes.ShouldHaveSingleItem();
        change.Runs.ShouldBe([finishing, live]);
        change.Finished.ShouldBe([finishing]);
        change.Orphaned.ShouldBeEmpty();
        change.Removed.ShouldBeEmpty();

        // A later event for a finished run touches it but does not finish it again
        registry.Record([new RunHeartbeat(finishing, at)]);
        changes[1].Runs.ShouldBe([finishing]);
        changes[1].Finished.ShouldBeEmpty();
    }

    [Fact]
    public void a_batch_says_which_finished_runs_the_board_ejected_to_stay_under_its_cap()
    {
        using var registry = new MonitorRunRegistry(_dataPath, TimeSpan.Zero, retainedRuns: 1);
        var older = Guid.NewGuid();
        registry.Record([
            new RunStarted(older, "Calc", "/repo", "main", "in-process", at, 1),
            new RunFinished(older, 0, 1, 0, 0, 0, at.AddMinutes(1)),
        ]);

        RunChanges? change = null;
        registry.RunsChanged += x => change = x;

        var newer = Guid.NewGuid();
        registry.Record([
            new RunStarted(newer, "Calc", "/repo", "main", "in-process", at.AddMinutes(5), 1),
            new RunFinished(newer, 0, 1, 0, 0, 0, at.AddMinutes(6)),
        ]);

        change.ShouldNotBeNull();
        change.Runs.ShouldBe([newer]);
        change.Finished.ShouldBe([newer]);
        change.Removed.ShouldBe([older]);
    }

    [Fact]
    public void the_orphan_sweep_says_which_runs_it_orphaned()
    {
        var clock = new ManualTime(at);
        using var registry = new MonitorRunRegistry(_dataPath, TimeSpan.Zero, 0, orphanAfter: TimeSpan.FromSeconds(30), time: clock);
        var silent = Guid.NewGuid();
        registry.Record([new RunStarted(silent, "Calc", "/repo", "main", "in-process", at, 1)]);

        RunChanges? change = null;
        registry.RunsChanged += x => change = x;
        clock.Now = at.AddMinutes(1);
        registry.SweepOrphans();

        change.ShouldNotBeNull();
        change.Runs.ShouldBe([silent]);
        change.Orphaned.ShouldBe([silent]);
        change.Finished.ShouldBeEmpty();
    }

    [Fact]
    public void read_runs_reads_only_the_named_runs_and_skips_one_the_board_lacks()
    {
        using var registry = new MonitorRunRegistry(_dataPath, TimeSpan.Zero, 0);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        registry.Record([
            new RunStarted(first, "Calc", "/repo", "main", "in-process", at, 1),
            new RunStarted(second, "Orders", "/repo", "main", "in-process", at, 1),
        ]);

        registry.ReadRuns([second, Guid.NewGuid(), second], runs => runs.Select(x => x.RunId).ToList()).ShouldBe([second]);
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
