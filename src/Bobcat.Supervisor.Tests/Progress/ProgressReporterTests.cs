using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Bobcat.Supervisor.Progress;
using Shouldly;

namespace Bobcat.Supervisor.Tests.Progress;

/// <summary>
/// bobcat#905: a build script reports its whole procedure to critterstack's progress routes, over
/// the documented wire only, and never fails the build for it — not when nothing answers, not when the
/// console is a plain <c>bobcat ui</c> without the routes, not when the progress was finished elsewhere.
/// Every test runs against <see cref="ProgressStubHost"/> on an OS-assigned port, never 5525.
/// </summary>
public class ProgressReporterTests
{
    private static ProgressOptions to(string url, Action<ProgressOptions>? more = null)
    {
        var options = new ProgressOptions { Urls = [url], Session = "session-905", Repository = "JasperFx/critterwatch" };
        more?.Invoke(options);
        return options;
    }

    [Fact]
    public async Task a_procedure_is_started_declared_reported_and_finished_in_order_on_the_documented_wire()
    {
        using var host = new ProgressStubHost();
        var log = new List<string>();

        await using (var progress = ProgressReporter.Start("PushGate", to(host.Url, o =>
                     {
                         o.By = "build/push-gate";
                         o.Plan = "critterwatch-1-2";
                         o.Node = "push-gate";
                         o.Log = log.Add;
                         o.Steps.Add(new ProgressStep("frontend", "Frontend checks"));
                         o.Steps.Add(new ProgressStep("suites", "Gate suites",
                             Steps: [new ProgressStep("core", "CoreTests", "critterwatch-1-2/push-gate/core")]));
                     })))
        {
            progress.Id.ShouldStartWith("pushgate-");
            progress.Running("frontend");
            progress.Done("frontend", exitCode: 0, note: "lint and unit");
            progress.AddSteps("suites", new ProgressStep("explorer", "EventStoreExplorerTests"));
            progress.Count("explorer", 37, 120, "tests");
            progress.Count("explorer", 3, null);
            progress.Message("Resetting Docker", speak: true);
            progress.Failed("docker reset", exitCode: 1);
            await progress.Finish(ProgressFinish.Failed, "Docker reset failed", 1);

            // Finished: a report after it is never sent (the console would answer 409).
            progress.Running("frontend");
        }

        var requests = host.Requests;
        var id = requests[0].Body["id"]!.GetValue<string>();
        requests.Select(r => r.Path).ShouldBe([
            "/api/progress",
            $"/api/progress/{id}/report",
            $"/api/progress/{id}/report",
            $"/api/progress/{id}/steps",
            $"/api/progress/{id}/report",
            $"/api/progress/{id}/report",
            $"/api/progress/{id}/report",
            $"/api/progress/{id}/report",
            $"/api/progress/{id}/finish"
        ]);

        var start = requests[0].Body;
        start["v"]!.GetValue<int>().ShouldBe(1);
        start["name"]!.GetValue<string>().ShouldBe("PushGate");
        start["session"]!.GetValue<string>().ShouldBe("session-905");
        start["plan"]!.GetValue<string>().ShouldBe("critterwatch-1-2");
        start["node"]!.GetValue<string>().ShouldBe("push-gate");
        start["repository"]!.GetValue<string>().ShouldBe("JasperFx/critterwatch");
        start["by"]!.GetValue<string>().ShouldBe("build/push-gate");
        start["steps"]![1]!["steps"]![0]!["runTag"]!.GetValue<string>().ShouldBe("critterwatch-1-2/push-gate/core");

        requests[1].Body.ToJsonString().ShouldBe("""{"v":1,"step":"frontend","state":"running"}""");
        requests[2].Body.ToJsonString().ShouldBe("""{"v":1,"step":"frontend","state":"done","exitCode":0,"note":"lint and unit"}""");
        requests[3].Body.ToJsonString().ShouldBe("""{"v":1,"steps":[{"id":"explorer","title":"EventStoreExplorerTests"}],"parent":"suites"}""");
        requests[4].Body.ToJsonString().ShouldBe("""{"v":1,"step":"explorer","done":37,"total":120,"unit":"tests"}""");
        // An unknown total is SENT as null: on this wire a missing total keeps the last one.
        requests[5].Body.ToJsonString().ShouldBe("""{"v":1,"step":"explorer","done":3,"total":null}""");
        requests[6].Body.ToJsonString().ShouldBe("""{"v":1,"message":"Resetting Docker","speak":true}""");
        // A step id out of shape is made one, never refused.
        requests[7].Body.ToJsonString().ShouldBe("""{"v":1,"step":"docker-reset","state":"failed","exitCode":1}""");
        requests[8].Body.ToJsonString().ShouldBe("""{"v":1,"state":"failed","message":"Docker reset failed","exitCode":1}""");

        log.ShouldBeEmpty();
    }

    [Fact]
    public async Task nothing_answering_costs_the_build_nothing_and_throws_nothing()
    {
        var closed = closedPort();
        var log = new List<string>();
        var clock = Stopwatch.StartNew();

        await using (var progress = ProgressReporter.Start("PushGate", to($"http://127.0.0.1:{closed}", o => o.Log = log.Add)))
        {
            progress.Running("frontend");
            progress.Count("frontend", 1, 2);
            await progress.Step("lint", () => Task.CompletedTask);
            (await progress.Step("tests", () => Task.FromResult(3))).ShouldBe(3);
            await progress.FlushAsync();
            progress.IsReporting.ShouldBeFalse();
        }

        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
        log.ShouldHaveSingleItem().ShouldContain("nothing answered");
    }

    [Fact]
    public async Task a_plain_bobcat_ui_without_the_progress_routes_is_left_alone_after_its_404()
    {
        using var host = new ProgressStubHost(hasProgressRoutes: false);
        var log = new List<string>();

        await using (var progress = ProgressReporter.Start("PushGate", to(host.Url, o => o.Log = log.Add)))
        {
            await progress.FlushAsync();
            progress.Running("frontend");
            progress.Done("frontend");
            await progress.FlushAsync();
            progress.IsReporting.ShouldBeFalse();
        }

        host.Requests.ShouldHaveSingleItem().Path.ShouldBe("/api/progress");
        log.ShouldHaveSingleItem().ShouldContain("no progress routes (404)");
    }

    [Fact]
    public async Task a_progress_finished_elsewhere_stops_the_reports_at_the_first_409()
    {
        using var host = new ProgressStubHost();
        var log = new List<string>();

        await using var progress = ProgressReporter.Start("PushGate", to(host.Url, o => { o.Id = "push-gate-905"; o.Log = log.Add; }));
        await progress.FlushAsync();
        host.FinishElsewhere("push-gate-905");

        progress.Running("a");
        progress.Running("b");
        progress.Running("c");
        await progress.FlushAsync();

        progress.IsReporting.ShouldBeFalse();
        host.Requests.Select(r => r.Path).ShouldBe(["/api/progress", "/api/progress/push-gate-905/report"]);
        log.ShouldHaveSingleItem().ShouldContain("409");
    }

    [Fact]
    public async Task a_client_supplied_id_makes_reporting_before_an_answer_and_restarting_safe()
    {
        using var host = new ProgressStubHost();

        // Reports queued before the start has been answered land behind it, in order.
        var first = ProgressReporter.Start("PushGate", to(host.Url, o => o.Id = "PushGate-Run-7"));
        first.Id.ShouldBe("pushgate-run-7");
        first.Running("frontend");
        await first.FlushAsync();

        // A restarted script starts the same id again and carries on.
        await using var again = ProgressReporter.Start("PushGate", to(host.Url, o => o.Id = "PushGate-Run-7"));
        again.Done("frontend");
        await again.Finish();

        host.Requests.Select(r => r.Path).ShouldBe([
            "/api/progress",
            "/api/progress/pushgate-run-7/report",
            "/api/progress",
            "/api/progress/pushgate-run-7/report",
            "/api/progress/pushgate-run-7/finish"
        ]);
        again.IsReporting.ShouldBeTrue();
        await first.DisposeAsync();
    }

    [Fact]
    public async Task with_the_monitor_switched_off_and_no_address_given_it_reports_nowhere()
    {
        // This suite runs under BOBCAT_MONITOR=0 (TestEnvironment), the same switch that stops a run publishing.
        Environment.GetEnvironmentVariable("BOBCAT_MONITOR").ShouldBe("0");

        await using var progress = ProgressReporter.Start("PushGate");
        progress.Running("frontend");
        progress.IsReporting.ShouldBeFalse();
    }

    [Fact]
    public async Task a_step_the_script_runs_is_marked_from_its_outcome_and_its_own_failure_is_still_its_own()
    {
        using var host = new ProgressStubHost();
        await using var progress = ProgressReporter.Start("PushGate", to(host.Url));

        await Should.ThrowAsync<InvalidOperationException>(() =>
            progress.Step("docker", () => throw new InvalidOperationException("compose is down")));
        await progress.FlushAsync();

        var last = host.Requests[^1].Body;
        last["state"]!.GetValue<string>().ShouldBe("failed");
        last["note"]!.GetValue<string>().ShouldBe("InvalidOperationException: compose is down");
    }

    [Theory]
    [InlineData("Bank.Tests.net10.0", "Bank.Tests.net10.0")]
    [InlineData("docker reset", "docker-reset")]
    [InlineData("", "step")]
    public void step_ids_are_made_the_shape_the_contract_takes(string text, string id)
    {
        ProgressReporter.StepIdFor(text).ShouldBe(id);
        ProgressReporter.StepIdFor(new string('a', 150)).Length.ShouldBe(100);
    }

    [Fact]
    public void a_minted_id_is_the_name_lower_cased_plus_eight_hex_characters()
    {
        ProgressReporter.MintId("Push Gate").ShouldMatch("^push-gate-[0-9a-f]{8}$");
        ProgressReporter.MintId("!!!").ShouldMatch("^progress-[0-9a-f]{8}$");
        ProgressReporter.MintId(new string('x', 200)).Length.ShouldBe(99);
    }

    private static int closedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
