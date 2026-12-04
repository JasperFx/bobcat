using System.Text.Json;
using Bobcat.Supervisor.Tests;
using Bobcat.Ui.Agent;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Repositories;
using Bobcat.Ui.Runs;
using Microsoft.AspNetCore.Http;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#886: once a finished run has been quiet for its grace period, the registry keeps only its
/// <see cref="RunProjection.Outcomes"/> and reads its scenario detail back from its archive. Every reader must answer
/// exactly as it did while the detail was in memory, and again after a restart that loads the run from its sidecar.
/// </summary>
public class RunSettlingTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-settle-{Guid.NewGuid():N}");
    private readonly string _modelPath = Path.Combine(Path.GetTempPath(), $"bobcat-settle-model-{Guid.NewGuid():N}");
    private readonly FakeTimeProvider _clock = new();
    private static readonly TimeSpan settleAfter = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
        try { Directory.Delete(_modelPath, recursive: true); } catch { }
    }

    private MonitorRunRegistry newRegistry(TimeSpan? settle = null, int cacheRuns = MonitorRunRegistry.DefaultDetailCacheRuns,
        int cacheScenarios = MonitorRunRegistry.DefaultDetailCacheScenarios)
        => new(_dataPath, retention: TimeSpan.Zero, retainedRuns: 0, identity: new FixedSlug(), orphanAfter: TimeSpan.Zero,
            time: _clock, settleAfter: settle ?? settleAfter, detailCacheRuns: cacheRuns, detailCacheScenarios: cacheScenarios);

    private sealed class FixedSlug : IRepositoryIdentity
    {
        public string? SlugFor(string? path) => path == "/repo" ? "jasperfx/calc" : null;
    }

    /// <summary>
    /// A supervised run with everything a detail reader reaches: lanes, steps with cells and an exception, a retry that
    /// failed, one that passed, a touched type, a forwarded test that failed and one that was skipped.
    /// </summary>
    private MonitorEvent[] richRun(Guid runId)
    {
        var at = _clock.GetUtcNow();
        return
        [
            new RunStarted(runId, "Calc", "/repo", "main", "supervised", at, 5, Tag: "gate-1", Session: "s-1"),
            new LaneStarted(runId, 1, ["Calc/adds", "Calc/fails", "Calc/flaky"], at),
            new ScenarioStarted(runId, "Calc/adds", "Calc", "adds", 1, at),
            new StepStarted(runId, "Calc/adds", "sum", "Then", "the sum is 4"),
            new StepFinished(runId, "Calc/adds", "sum", "Passed", 3, null, Cells: [new StepCell("sum", "success", "4", "4")]),
            new ScenarioFinished(runId, "Calc/adds", "CleanPass", 1, 10, null,
                TouchedTypes: [new TouchedType("Calculator", "Calc.Calculator", "Calc")], At: at),

            new ScenarioStarted(runId, "Calc/fails", "Calc", "fails", 1, at),
            new StepStarted(runId, "Calc/fails", "product", "Then", "the product is 6"),
            new StepFinished(runId, "Calc/fails", "product", "Failed", 4, "expected 6, got 8",
                Cells: [new StepCell("product", "failure", "6", "8")], ExceptionType: "Shouldly.ShouldAssertException",
                StackTrace: "at Calc.Specs.fails()"),
            new RetryScheduled(runId, "Calc/fails", 2, "Retry", "assertion failed"),
            new ScenarioStarted(runId, "Calc/fails", "Calc", "fails", 2, at),
            new StepStarted(runId, "Calc/fails", "product", "Then", "the product is 6"),
            new StepFinished(runId, "Calc/fails", "product", "Failed", 4, "expected 6, got 8",
                Cells: [new StepCell("product", "failure", "6", "8")]),
            new ScenarioFinished(runId, "Calc/fails", "Failed", 2, 20, null, At: at, ParentSpecId: "Calc/fails_for"),

            new ScenarioStarted(runId, "Calc/flaky", "Calc", "flaky", 1, at),
            new RetryScheduled(runId, "Calc/flaky", 2, "Retry", "timeout"),
            new ScenarioStarted(runId, "Calc/flaky", "Calc", "flaky", 2, at),
            new ScenarioFinished(runId, "Calc/flaky", "PassOnRetry", 2, 30, null, At: at, Lifecycle: "Acceptance"),

            new TestFinished(runId, "x1", "Other.Tests.plain_fact", "Failed", 5, 1, at, ErrorMessage: "boom", StackTrace: "at plain_fact()"),
            new TestFinished(runId, "x2", "Other.Tests.skipped_fact", "Skipped", 0, 1, at),
            new LaneFinished(runId, 1, 3, false, at),
            new RunFinished(runId, 1, 2, 2, 1, 0, at, AcceptanceFailing: 0, Skipped: 1)
        ];
    }

    /// <summary>Everything a reader of one run can be asked, as text, so three states can be compared exactly.</summary>
    private async Task<Dictionary<string, string>> everyReader(MonitorRunRegistry registry, Guid runId)
    {
        var store = new EventModelStore(_modelPath);
        var id = runId.ToString();
        return new Dictionary<string, string>
        {
            ["/api/runs"] = JsonSerializer.Serialize(RunEndpoints.All(registry), json),
            ["/api/runs/{id}"] = JsonSerializer.Serialize(((IValueHttpResult)RunEndpoints.Find(runId, registry)).Value, json),
            ["export ctrf"] = await AgentQueries.ExportRun(registry, id, "ctrf"),
            ["export junit"] = await AgentQueries.ExportRun(registry, id, "junit"),
            ["export cucumber"] = await AgentQueries.ExportRun(registry, id, "cucumber-messages"),
            ["list-runs"] = AgentQueries.ListRuns(registry),
            ["run-status"] = await AgentQueries.RunStatus(registry, id),
            ["failing-tests"] = await AgentQueries.FailingTests(registry, id),
            ["failing-spec"] = await AgentQueries.FailingSpec(registry, store, id),
            ["failing-spec adds"] = await AgentQueries.FailingSpec(registry, store, id, "Calc/adds"),
            ["flaky-ledger"] = AgentQueries.FlakyLedger(registry),
            ["outcomes"] = JsonSerializer.Serialize(registry.Find(runId)!.Outcomes, json)
        };
    }

    private static void shouldAnswerTheSame(Dictionary<string, string> actual, Dictionary<string, string> expected)
    {
        foreach (var (reader, answer) in expected)
        {
            actual[reader].ShouldBe(answer, $"{reader} answered differently");
        }
    }

    [Fact]
    public async Task a_settled_runs_detail_is_served_from_its_archive_once_the_in_memory_copy_is_gone()
    {
        var runId = Guid.NewGuid();
        Dictionary<string, string> live;
        using (var registry = newRegistry())
        {
            registry.Record(richRun(runId));
            live = await everyReader(registry, runId);
            // The detail the settled run must still serve: a failing cell, an exception, a retried-away attempt
            live["/api/runs/{id}"].ShouldContain("expected 6, got 8");
            live["failing-spec"].ShouldContain("Shouldly.ShouldAssertException");
            live["failing-tests"].ShouldContain("\"actual\": \"8\"");
            live["failing-spec"].ShouldContain("assertion failed");
            live["run-status"].ShouldContain("Calc/flaky");

            // Not quiet for long enough yet
            _clock.Advance(TimeSpan.FromSeconds(29));
            registry.SettleQuietRuns().ShouldBeEmpty();
            registry.Find(runId)!.HasDetail.ShouldBeTrue();

            _clock.Advance(TimeSpan.FromSeconds(2));
            registry.SettleQuietRuns().ShouldBe([runId]);

            // The in-memory copy is gone: no scenarios, no lane uids, only the summary
            var board = registry.Find(runId)!;
            board.HasDetail.ShouldBeFalse();
            board.ResidentScenarios.ShouldBeNull();
            board.Lanes.Single().Uids.ShouldBeEmpty();
            board.ScenarioCount.ShouldBe(5);
            File.Exists(RunSummaryFile.PathFor(_dataPath, runId)).ShouldBeTrue();

            // ...and every reader still answers exactly as it did, from the archive
            shouldAnswerTheSame(await everyReader(registry, runId), live);
            registry.DetailFolds.ShouldBe(1);
            registry.DetailCached.ShouldBe([runId]);
        }

        // A restart loads the run from its sidecar, settled, and answers the same again
        using (var restarted = newRegistry())
        {
            restarted.Find(runId)!.HasDetail.ShouldBeFalse();
            restarted.Find(runId)!.RepositorySlug.ShouldBe("jasperfx/calc");
            shouldAnswerTheSame(await everyReader(restarted, runId), live);
        }
    }

    [Fact]
    public void outcomes_count_what_the_scenarios_hold_with_a_row_per_specification()
    {
        using var registry = newRegistry();
        var runId = Guid.NewGuid();
        registry.Record(richRun(runId));

        var outcomes = registry.Find(runId)!.Outcomes;
        outcomes.Counts.ShouldBe(new RunCounts(Scenarios: 5, Finished: 5, Running: 0, CleanPass: 2, PassOnRetry: 1,
            Failed: 2, Aborted: 0, AcceptanceFailing: 0, Skipped: 1, Retried: 2));
        outcomes.Specifications.Select(x => x.Uid).ShouldBe(["Calc/adds", "Calc/fails", "Calc/flaky"]);
        outcomes.Specifications[1].ParentSpecId.ShouldBe("Calc/fails_for");
        outcomes.Specifications[2].Lifecycle.ShouldBe("Acceptance");

        // The step's message stands in for a scenario that sent none, and a forwarded test is named by its display name
        outcomes.Failures.Select(x => (x.Uid, x.Name, x.Message)).ShouldBe([
            ("Calc/fails", "Calc/fails", "expected 6, got 8"),
            ("x1", "Other.Tests.plain_fact", "boom")
        ]);
        outcomes.Retried.Select(x => (x.Uid, x.Attempts)).ShouldBe([("Calc/fails", 2), ("Calc/flaky", 2)]);
    }

    [Fact]
    public void a_restart_does_not_open_an_archive_whose_sidecar_still_matches_it()
    {
        var runId = Guid.NewGuid();
        RunOutcomes outcomes;
        using (var registry = newRegistry())
        {
            registry.Record(richRun(runId));
            outcomes = registry.Find(runId)!.Outcomes;
            _clock.Advance(TimeSpan.FromMinutes(1));
            registry.SettleQuietRuns();
        }

        // Garbage of the same length: a replay would find no event and drop the run
        var archive = Path.Combine(_dataPath, $"{runId}.ndjson");
        File.WriteAllBytes(archive, Enumerable.Repeat((byte)'x', (int)new FileInfo(archive).Length).ToArray());

        using var restarted = newRegistry();
        JsonSerializer.Serialize(restarted.Find(runId)!.Outcomes, json).ShouldBe(JsonSerializer.Serialize(outcomes, json));
    }

    [Fact]
    public void a_sidecar_that_no_longer_matches_its_archive_is_replayed_and_rewritten()
    {
        var runId = Guid.NewGuid();
        using (var registry = newRegistry())
        {
            registry.Record(richRun(runId));
            _clock.Advance(TimeSpan.FromMinutes(1));
            registry.SettleQuietRuns();
        }

        // An event the registry never saw, appended behind its back: the archive is longer than the sidecar says
        var straggler = new ScenarioFinished(runId, "Calc/late", "CleanPass", 1, 1, null, At: _clock.GetUtcNow());
        File.AppendAllText(Path.Combine(_dataPath, $"{runId}.ndjson"),
            JsonSerializer.Serialize<MonitorEvent>(straggler, json) + Environment.NewLine);

        using (var restarted = newRegistry())
        {
            restarted.Find(runId)!.Outcomes.Counts.Scenarios.ShouldBe(6);
            restarted.Find(runId)!.HasDetail.ShouldBeFalse();
        }

        // Rewritten at that start, so the next one reads it
        var archiveLength = new FileInfo(Path.Combine(_dataPath, $"{runId}.ndjson")).Length;
        File.ReadAllText(RunSummaryFile.PathFor(_dataPath, runId)).ShouldContain($"\"archiveLength\":{archiveLength}");
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"schema\":99}")]
    public void a_corrupt_or_foreign_sidecar_is_ignored(string sidecar)
    {
        var runId = Guid.NewGuid();
        using (var registry = newRegistry())
        {
            registry.Record(richRun(runId));
            _clock.Advance(TimeSpan.FromMinutes(1));
            registry.SettleQuietRuns();
        }

        File.WriteAllText(RunSummaryFile.PathFor(_dataPath, runId), sidecar);

        using var restarted = newRegistry();
        restarted.Find(runId)!.Outcomes.Counts.Scenarios.ShouldBe(5);
        File.ReadAllText(RunSummaryFile.PathFor(_dataPath, runId)).ShouldContain("\"schema\":1");
    }

    [Fact]
    public void a_late_event_folds_the_archive_back_and_the_run_settles_again()
    {
        using var registry = newRegistry();
        var runId = Guid.NewGuid();
        registry.Record(richRun(runId));
        _clock.Advance(TimeSpan.FromMinutes(1));
        registry.SettleQuietRuns();

        // A worker's straggler, after the supervisor's run_finished
        registry.Record([new ScenarioFinished(runId, "Calc/late", "CleanPass", 1, 1, null, At: _clock.GetUtcNow())]);

        var woken = registry.Find(runId)!;
        woken.HasDetail.ShouldBeTrue();
        woken.ResidentScenarios!.Select(x => x.Uid).ShouldContain("Calc/late");
        woken.ResidentScenarios!.Single(x => x.Uid == "Calc/fails").Steps.ShouldNotBeEmpty();
        woken.RepositorySlug.ShouldBe("jasperfx/calc");
        File.Exists(RunSummaryFile.PathFor(_dataPath, runId)).ShouldBeFalse();

        _clock.Advance(TimeSpan.FromMinutes(1));
        registry.SettleQuietRuns().ShouldBe([runId]);
        registry.ReadDetail(runId, run => run.ResidentScenarios!.Select(x => x.Uid).ToList()).Value!.ShouldContain("Calc/late");

        using var restarted = new MonitorRunRegistry(_dataPath, TimeSpan.Zero, 0, new FixedSlug(), TimeSpan.Zero, _clock,
            settleAfter);
        restarted.Find(runId)!.Outcomes.Counts.Scenarios.ShouldBe(6);
    }

    [Fact]
    public async Task concurrent_readers_of_one_settled_run_share_one_fold()
    {
        using var registry = newRegistry();
        var runId = Guid.NewGuid();
        registry.Record(richRun(runId));
        _clock.Advance(TimeSpan.FromMinutes(1));
        registry.SettleQuietRuns();

        var reads = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => registry.ReadDetailAsync(runId, run => run.ResidentScenarios!.Count)));

        reads.ShouldAllBe(x => x.State == RunDetailState.Read && x.Value == 5);
        registry.DetailFolds.ShouldBe(1);
    }

    [Fact]
    public async Task ingestion_never_waits_on_a_settled_runs_detail_read()
    {
        using var registry = newRegistry();
        var settled = Guid.NewGuid();
        registry.Record(richRun(settled));
        _clock.Advance(TimeSpan.FromMinutes(1));
        registry.SettleQuietRuns();

        using var holding = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var read = registry.ReadDetailAsync(settled, run =>
        {
            holding.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return run.ResidentScenarios!.Count;
        });

        holding.Wait(TimeSpan.FromSeconds(10)).ShouldBeTrue();
        var other = Guid.NewGuid();
        var ingest = Task.Run(() => registry.Record([new RunStarted(other, "Orders", "/repo", "main", "in-process", _clock.GetUtcNow(), 1)]));
        (await Task.WhenAny(ingest, Task.Delay(TimeSpan.FromSeconds(10)))).ShouldBeSameAs(ingest);

        release.Set();
        (await read).Value.ShouldBe(5);
    }

    [Fact]
    public async Task a_settled_run_whose_archive_is_gone_keeps_its_summary_and_says_so()
    {
        using var registry = newRegistry();
        var runId = Guid.NewGuid();
        registry.Record(richRun(runId));
        _clock.Advance(TimeSpan.FromMinutes(1));
        registry.SettleQuietRuns();

        File.Delete(Path.Combine(_dataPath, $"{runId}.ndjson"));

        var read = registry.ReadDetail(runId, run => run.ResidentScenarios!.Count);
        read.State.ShouldBe(RunDetailState.ArchiveMissing);
        read.Problem.ShouldNotBeNull().ShouldContain("archive");

        registry.Find(runId)!.Outcomes.Counts.Scenarios.ShouldBe(5);
        var notFound = RunEndpoints.Find(runId, registry);
        ((IStatusCodeHttpResult)notFound).StatusCode.ShouldBe(404);
        JsonSerializer.Serialize(((IValueHttpResult)notFound).Value, json).ShouldContain("archive");
        (await AgentQueries.RunStatus(registry, runId.ToString())).ShouldContain("\"error\"");

        registry.ReadDetail(Guid.NewGuid(), run => run.ResidentScenarios!.Count).State.ShouldBe(RunDetailState.NotOnBoard);
    }

    [Fact]
    public void with_settling_off_a_finished_run_keeps_its_detail_in_memory()
    {
        using var registry = newRegistry(settle: TimeSpan.Zero);
        var runId = Guid.NewGuid();
        registry.Record(richRun(runId));
        _clock.Advance(TimeSpan.FromHours(1));

        registry.SettlingEnabled.ShouldBeFalse();
        registry.SettleQuietRuns().ShouldBeEmpty();
        registry.Find(runId)!.HasDetail.ShouldBeTrue();
        registry.Find(runId)!.ResidentScenarios!.Count.ShouldBe(5);
        File.Exists(RunSummaryFile.PathFor(_dataPath, runId)).ShouldBeFalse();
    }

    [Fact]
    public void a_live_run_never_settles_however_quiet()
    {
        using var registry = newRegistry();
        var runId = Guid.NewGuid();
        registry.Record([new RunStarted(runId, "Calc", "/repo", "main", "in-process", _clock.GetUtcNow(), 1)]);
        _clock.Advance(TimeSpan.FromHours(1));

        registry.SettleQuietRuns().ShouldBeEmpty();
        registry.Find(runId)!.HasDetail.ShouldBeTrue();
    }

    [Fact]
    public void ejecting_a_settled_run_takes_its_sidecar_and_the_age_sweep_clears_a_stray_one()
    {
        var runId = Guid.NewGuid();
        var stray = RunSummaryFile.PathFor(_dataPath, Guid.NewGuid());
        using (var registry = newRegistry())
        {
            registry.Record(richRun(runId));
            _clock.Advance(TimeSpan.FromMinutes(1));
            registry.SettleQuietRuns();
            registry.Remove(runId).ShouldBeTrue();
            File.Exists(RunSummaryFile.PathFor(_dataPath, runId)).ShouldBeFalse();
            File.WriteAllText(stray, "{}");
        }

        using var aging = new MonitorRunRegistry(_dataPath, TimeSpan.FromDays(14), 0, new FixedSlug(), TimeSpan.Zero, _clock, settleAfter);
        File.Exists(stray).ShouldBeFalse();
    }

    [Fact]
    public void the_detail_cache_keeps_the_most_recently_read_runs_and_never_one_over_its_budget()
    {
        using var registry = newRegistry(cacheRuns: 2, cacheScenarios: 12);
        var runs = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        foreach (var runId in runs) registry.Record(richRun(runId));
        _clock.Advance(TimeSpan.FromMinutes(1));
        registry.SettleQuietRuns().Count.ShouldBe(3);

        foreach (var runId in runs) registry.ReadDetail(runId, run => run.ResidentScenarios!.Count).Value.ShouldBe(5);
        registry.DetailCached.ShouldBe([runs[1], runs[2]], ignoreOrder: true);

        using var tight = new MonitorRunRegistry(_dataPath, TimeSpan.Zero, 0, new FixedSlug(), TimeSpan.Zero, _clock,
            settleAfter, detailCacheScenarios: 4);
        tight.ReadDetail(runs[0], run => run.ResidentScenarios!.Count).Value.ShouldBe(5);
        tight.DetailCached.ShouldBeEmpty();
    }

    [Fact]
    public void a_host_compiled_against_the_1_2_8_constructor_still_binds()
    {
        typeof(MonitorRunRegistry).GetConstructor([
            typeof(string), typeof(TimeSpan?), typeof(int?), typeof(IRepositoryIdentity), typeof(TimeSpan?), typeof(TimeProvider)
        ]).ShouldNotBeNull();
    }
}
