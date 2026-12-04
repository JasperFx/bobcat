using System.Text.Json;
using Bobcat.Ui.Runs;
using Microsoft.AspNetCore.Http.HttpResults;
using Shouldly;
using Client = Bobcat.Monitoring;
using Wire = Bobcat.Ui.Contracts;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#878: four facts the ingest wire already carried and the run projection dropped —
/// <c>ScenarioProjection.ParentSpecId</c> and <c>Lifecycle</c>, <c>RunProjection.AcceptanceFailing</c>
/// and <c>DroppedEvents</c> — now ride ingest, the archive a run is rebuilt from, and the JSON the
/// console serves, so a host composing the console reads them off its public surface. Events are
/// written by the PUBLISHER's records and read back through JSON, the way a real batch arrives.
/// </summary>
public class RunProjectionHostFactsTests : IDisposable
{
    private static readonly JsonSerializerOptions web = new(JsonSerializerDefaults.Web);
    private static readonly Guid runId = Guid.Parse("9a1f1a1e-0000-0000-0000-000000000878");
    private static readonly DateTimeOffset t0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private const string method = "Calc/adds";
    private const string row = "Calc/adds (a: 1, b: 2)";

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-878-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    /// <summary>What a publisher sends, serialized by its own records and read by the console's.</summary>
    private static Wire.MonitorEvent[] published(params Client.MonitorEvent[] events)
        => events
            .Select(e => JsonSerializer.Deserialize<Wire.MonitorEvent>(JsonSerializer.Serialize(e, web), web)!)
            .ToArray();

    private static Wire.MonitorEvent[] run()
        => published(
            new Client.RunStarted(runId, "Calc", "/repo", "main", "in-process", t0, 3),

            // One row of a theory: its own identity, and its method's beside it.
            new Client.ScenarioStarted(runId, row, "Calc", "adds (a: 1, b: 2)", 1, t0, ParentSpecId: method),
            new Client.ScenarioFinished(runId, row, "CleanPass", 1, 12, null, At: t0.AddSeconds(1), ParentSpecId: method),

            // An Acceptance spec that is not passing yet, outside strict mode.
            new Client.ScenarioStarted(runId, "Calc/divides", "Calc", "divides", 1, t0),
            new Client.ScenarioFinished(runId, "Calc/divides", "AcceptanceFailing", 1, 8, "not yet",
                At: t0.AddSeconds(2), Lifecycle: "Acceptance"),

            // An ordinary Regression spec: neither fact.
            new Client.ScenarioStarted(runId, "Calc/subtracts", "Calc", "subtracts", 1, t0),
            new Client.ScenarioFinished(runId, "Calc/subtracts", "CleanPass", 1, 5, null, At: t0.AddSeconds(3)),

            new Client.RunFinished(runId, 0, 2, 0, 0, 0, t0.AddSeconds(4), AcceptanceFailing: 1, DroppedEvents: 37));

    private static void shouldCarryTheFacts(RunProjection projection)
    {
        projection.AcceptanceFailing.ShouldBe(1);
        projection.DroppedEvents.ShouldBe(37);

        var theoryRow = projection.ResidentScenarios!.Single(s => s.Uid == row);
        theoryRow.ParentSpecId.ShouldBe(method);
        theoryRow.Lifecycle.ShouldBeNull();

        var acceptance = projection.ResidentScenarios!.Single(s => s.Uid == "Calc/divides");
        acceptance.Lifecycle.ShouldBe("Acceptance");
        acceptance.Outcome.ShouldBe("AcceptanceFailing");
        acceptance.ParentSpecId.ShouldBeNull();

        var regression = projection.ResidentScenarios!.Single(s => s.Uid == "Calc/subtracts");
        regression.ParentSpecId.ShouldBeNull();
        regression.Lifecycle.ShouldBeNull();
    }

    [Fact]
    public void ingest_folds_the_four_facts_onto_the_projection()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        registry.Record(run());

        shouldCarryTheFacts(registry.Find(runId).ShouldNotBeNull());
    }

    [Fact]
    public void a_theory_row_names_its_method_even_when_only_its_start_said_so()
    {
        // The start and the finish both carry the method's identity; a finish without it (a publisher
        // that sent it once) must not erase what the start said.
        var projection = new RunProjection(runId);
        foreach (var @event in published(
                     new Client.ScenarioStarted(runId, row, "Calc", "adds (a: 1, b: 2)", 1, t0, ParentSpecId: method),
                     new Client.ScenarioFinished(runId, row, "CleanPass", 1, 12, null)))
        {
            projection.Apply(@event);
        }

        projection.ResidentScenarios!.Single().ParentSpecId.ShouldBe(method);
    }

    [Fact]
    public void the_facts_survive_the_archive_a_restarted_console_rebuilds_from()
    {
        using (var first = new MonitorRunRegistry(_dataPath))
        {
            first.Record(run());
        }

        using var restarted = new MonitorRunRegistry(_dataPath);
        shouldCarryTheFacts(restarted.Find(runId).ShouldNotBeNull());

        // And the archive itself, as the NDJSON export hands it out, still says them.
        var archive = System.Text.Encoding.UTF8.GetString(restarted.ReadArchive(runId).ShouldNotBeNull());
        archive.ShouldContain("\"parentSpecId\":\"Calc/adds\"");
        archive.ShouldContain("\"lifecycle\":\"Acceptance\"");
        archive.ShouldContain("\"acceptanceFailing\":1");
        archive.ShouldContain("\"droppedEvents\":37");
    }

    [Fact]
    public void an_archive_written_before_the_facts_existed_still_loads_with_them_unknown()
    {
        // Lines in the shape a publisher older than #545/#569/#767 wrote: none of the four members.
        Directory.CreateDirectory(_dataPath);
        File.WriteAllLines(Path.Combine(_dataPath, $"{runId}.ndjson"),
        [
            $$"""{"type":"run_started","runId":"{{runId}}","suite":"Calc","repository":"/repo","branch":"main","mode":"in-process","startedAt":"2026-11-30T12:00:00+00:00","totalScenarios":1}""",
            $$"""{"type":"scenario_started","runId":"{{runId}}","uid":"Calc/adds","feature":"Calc","scenario":"adds","attempt":1,"at":"2026-11-30T12:00:00+00:00"}""",
            $$"""{"type":"scenario_finished","runId":"{{runId}}","uid":"Calc/adds","outcome":"CleanPass","attempts":1,"durationMs":12,"errorMessage":null}""",
            $$"""{"type":"run_finished","runId":"{{runId}}","exitCode":0,"passed":1,"failed":0,"passedOnRetry":0,"indeterminate":0,"finishedAt":"2026-11-30T12:00:01+00:00"}"""
        ]);

        using var registry = new MonitorRunRegistry(_dataPath);
        var projection = registry.Find(runId).ShouldNotBeNull();

        projection.Finished.ShouldBeTrue();
        projection.Passed.ShouldBe(1);
        projection.AcceptanceFailing.ShouldBeNull();
        projection.DroppedEvents.ShouldBeNull();

        var scenario = projection.ResidentScenarios!.ShouldHaveSingleItem();
        scenario.Outcome.ShouldBe("CleanPass");
        scenario.ParentSpecId.ShouldBeNull();
        scenario.Lifecycle.ShouldBeNull();
    }

    [Fact]
    public void the_console_api_serves_the_facts_in_the_run_list_and_the_run_detail()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        registry.Record(run());

        var summary = RunEndpoints.All(registry).ShouldHaveSingleItem();
        summary.AcceptanceFailing.ShouldBe(1);
        summary.DroppedEvents.ShouldBe(37);

        var detail = RunEndpoints.Find(runId, registry).ShouldBeOfType<Ok<RunDetail>>().Value.ShouldNotBeNull();
        detail.Run.AcceptanceFailing.ShouldBe(1);
        detail.Run.DroppedEvents.ShouldBe(37);
        detail.Scenarios.Single(s => s.Uid == row).ParentSpecId.ShouldBe(method);
        detail.Scenarios.Single(s => s.Uid == "Calc/divides").Lifecycle.ShouldBe("Acceptance");

        // The members' names on the JSON, which is what a client of /api/runs reads.
        var json = JsonSerializer.Serialize(detail, web);
        json.ShouldContain("\"acceptanceFailing\":1");
        json.ShouldContain("\"droppedEvents\":37");
        json.ShouldContain("\"parentSpecId\":\"Calc/adds\"");
        json.ShouldContain("\"lifecycle\":\"Acceptance\"");
    }
}
