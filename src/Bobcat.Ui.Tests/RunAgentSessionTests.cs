using System.Text.Json;
using Bobcat.Ui.Agent;
using Bobcat.Ui.Runs;
using Microsoft.AspNetCore.Http.HttpResults;
using Shouldly;
using Client = Bobcat.Monitoring;
using Wire = Bobcat.Ui.Contracts;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#881: the agent session a run was started by (<c>run_started.session</c>, bobcat#389) rides
/// ingest onto <see cref="RunProjection.Session"/>, survives the archive a restarted console rebuilds
/// from, is served on the run JSON and the agent query, and narrows <c>/api/runs?session=</c> and
/// <c>/api/agent/runs?session=</c>. Events are written by the PUBLISHER's records and read back through
/// JSON, the way a real batch arrives.
/// </summary>
public class RunAgentSessionTests : IDisposable
{
    private static readonly JsonSerializerOptions web = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset t0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid mine = Guid.Parse("88100000-0000-0000-0000-000000000001");
    private static readonly Guid theirs = Guid.Parse("88100000-0000-0000-0000-000000000002");
    private static readonly Guid nobodys = Guid.Parse("88100000-0000-0000-0000-000000000003");

    private const string mySession = "cd187946-6842-4c6a-8b4d-15c853151017";
    private const string theirSession = "agent-7f3";

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-881-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static Wire.MonitorEvent[] published(params Client.MonitorEvent[] events)
        => events
            .Select(e => JsonSerializer.Deserialize<Wire.MonitorEvent>(JsonSerializer.Serialize(e, web), web)!)
            .ToArray();

    private static Wire.MonitorEvent[] runs()
        => published(
            new Client.RunStarted(mine, "Calc", "/repo", "main", "in-process", t0, 1, Tag: "node-1", Session: mySession),
            new Client.ScenarioStarted(mine, "Calc/adds", "Calc", "adds", 1, t0),
            new Client.ScenarioFinished(mine, "Calc/adds", "CleanPass", 1, 12, null, At: t0.AddSeconds(1)),
            new Client.RunFinished(mine, 0, 1, 0, 0, 0, t0.AddSeconds(2)),

            new Client.RunStarted(theirs, "Calc", "/repo", "main", "in-process", t0.AddMinutes(1), 1, Tag: "node-1", Session: theirSession),
            new Client.RunFinished(theirs, 0, 0, 0, 0, 0, t0.AddMinutes(2)),

            // A person's run: no session at all.
            new Client.RunStarted(nobodys, "Calc", "/repo", "main", "in-process", t0.AddMinutes(3), 1),
            new Client.RunFinished(nobodys, 0, 0, 0, 0, 0, t0.AddMinutes(4)));

    private static void shouldCarryTheSessions(MonitorRunRegistry registry)
    {
        registry.Find(mine).ShouldNotBeNull().Session.ShouldBe(mySession);
        registry.Find(theirs).ShouldNotBeNull().Session.ShouldBe(theirSession);
        registry.Find(nobodys).ShouldNotBeNull().Session.ShouldBeNull();
    }

    [Fact]
    public void ingest_puts_the_session_on_the_public_projection()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        registry.Record(runs());

        shouldCarryTheSessions(registry);
    }

    [Fact]
    public void the_session_survives_the_archive_a_restarted_console_rebuilds_from()
    {
        using (var first = new MonitorRunRegistry(_dataPath))
        {
            first.Record(runs());
        }

        using var restarted = new MonitorRunRegistry(_dataPath);
        shouldCarryTheSessions(restarted);

        var archive = System.Text.Encoding.UTF8.GetString(restarted.ReadArchive(mine).ShouldNotBeNull());
        archive.ShouldContain($"\"session\":\"{mySession}\"");
    }

    [Fact]
    public void an_older_publisher_s_run_reads_as_no_session()
    {
        // A run_started line in the shape a publisher from before bobcat#389 wrote: no session member.
        Directory.CreateDirectory(_dataPath);
        File.WriteAllLines(Path.Combine(_dataPath, $"{nobodys}.ndjson"),
        [
            $$"""{"type":"run_started","runId":"{{nobodys}}","suite":"Calc","repository":"/repo","branch":"main","mode":"in-process","startedAt":"2026-11-30T12:00:00+00:00","totalScenarios":1}""",
            $$"""{"type":"run_finished","runId":"{{nobodys}}","exitCode":0,"passed":0,"failed":0,"passedOnRetry":0,"indeterminate":0,"finishedAt":"2026-11-30T12:00:01+00:00"}"""
        ]);

        using var registry = new MonitorRunRegistry(_dataPath);

        registry.Find(nobodys).ShouldNotBeNull().Session.ShouldBeNull();
        RunEndpoints.All(registry).ShouldHaveSingleItem().Session.ShouldBeNull();
        RunEndpoints.All(registry, session: mySession).ShouldBeEmpty();
    }

    [Fact]
    public void the_run_list_and_the_run_detail_serve_the_session()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        registry.Record(runs());

        RunEndpoints.All(registry).Select(r => r.Session).ShouldBe([null, theirSession, mySession]);

        var detail = RunEndpoints.Find(mine, registry).ShouldBeOfType<Ok<RunDetail>>().Value.ShouldNotBeNull();
        detail.Run.Session.ShouldBe(mySession);
        JsonSerializer.Serialize(detail, web).ShouldContain($"\"session\":\"{mySession}\"");
    }

    [Fact]
    public void the_run_list_narrows_to_one_session()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        registry.Record(runs());

        RunEndpoints.All(registry, session: mySession).ShouldHaveSingleItem().RunId.ShouldBe(mine);
        RunEndpoints.All(registry, session: theirSession).ShouldHaveSingleItem().RunId.ShouldBe(theirs);
        RunEndpoints.All(registry, session: "nobody-ran-this").ShouldBeEmpty();

        // An exact match, not a search: a prefix of a session is not that session.
        RunEndpoints.All(registry, session: mySession[..8]).ShouldBeEmpty();
    }

    [Fact]
    public void the_session_and_the_tag_filters_both_apply()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        registry.Record(runs());

        RunEndpoints.All(registry, tag: "node-1").Length.ShouldBe(2);
        RunEndpoints.All(registry, tag: "node-1", session: theirSession).ShouldHaveSingleItem().RunId.ShouldBe(theirs);
        RunEndpoints.All(registry, tag: "node-2", session: theirSession).ShouldBeEmpty();

        // The pre-#881 signature, kept for a host compiled against an earlier Bobcat.Ui.
        RunEndpoints.All(registry, "node-1").Length.ShouldBe(2);
    }

    [Fact]
    public void the_agent_run_list_carries_and_filters_on_the_session()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        registry.Record(runs());

        var all = JsonDocument.Parse(AgentQueries.ListRuns(registry)).RootElement.EnumerateArray().ToArray();
        all.Length.ShouldBe(3);
        all.Select(r => r.GetProperty("session").GetString()).ShouldBe([null, theirSession, mySession]);
        all[2].GetProperty("tag").GetString().ShouldBe("node-1");

        var narrowed = JsonDocument.Parse(AgentQueries.ListRuns(registry, mySession)).RootElement.EnumerateArray().ToArray();
        narrowed.ShouldHaveSingleItem().GetProperty("runId").GetGuid().ShouldBe(mine);

        JsonDocument.Parse(AgentQueries.ListRuns(registry, "nobody-ran-this")).RootElement.GetArrayLength().ShouldBe(0);
    }
}
