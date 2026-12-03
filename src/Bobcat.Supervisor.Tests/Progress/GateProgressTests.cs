using Bobcat.Supervisor.Progress;
using Shouldly;

namespace Bobcat.Supervisor.Tests.Progress;

/// <summary>
/// bobcat#905: a gate given a progress reports its build and each unit as steps of it, each unit
/// carrying its run tag so the console follows the unit's run live, and a gate that stops early marks
/// the units it never ran as skipped, with the reason.
/// </summary>
public class GateProgressTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "bobcat-gate-progress-" + Guid.NewGuid().ToString("N"));

    public GateProgressTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); } catch { /* best effort */ }
    }

    private const string unitName = "Bobcat.Supervisor.ProjectedWorker.net10.0";

    private GateDeclaration declaration(ProgressReporter progress, bool trackHealthy = true)
    {
        var host = WorkerHosts.ProjectedWorker;
        File.Exists(host).ShouldBeTrue($"The projected worker was not built at {host}");
        var frameworkDir = Path.GetDirectoryName(host)!;
        var configurationDir = Path.GetDirectoryName(frameworkDir)!;
        var projectDir = Path.GetDirectoryName(Path.GetDirectoryName(configurationDir)!)!;

        var gate = new GateDeclaration
        {
            Configuration = Path.GetFileName(configurationDir),
            SkipBuild = true,
            WorkerBudget = 1,
            RunTagPrefix = null,
            PublishToMonitor = false,
            DurationsPath = null,
            Log = _ => { },
            Progress = progress,
            ProgressParent = "suites"
        };

        gate.Tracks.Add(new Track("worker").Check("the worker is up", () =>
        {
            if (!trackHealthy) throw new InvalidOperationException("the worker track is down");
        }));
        gate.Project(Path.Combine(projectDir, "Bobcat.Supervisor.ProjectedWorker.csproj"))
            .On("worker")
            .Supervise((_, supervisor) => supervisor.TestFilter = test =>
                WorkerHosts.IsNamed(test.DisplayName, "Basics.passes") || WorkerHosts.IsNamed(test.DisplayName, "Basics.also_passes"));

        return gate;
    }

    private static ProgressReporter start(ProgressStubHost host) => ProgressReporter.Start("PushGate", new ProgressOptions
    {
        Id = "push-gate-905",
        Urls = [host.Url],
        Steps = { new ProgressStep("suites", "Gate suites") }
    });

    [Fact]
    public async Task each_unit_is_a_step_under_the_scripts_parent_tagged_with_its_run_and_reported_as_it_goes()
    {
        using var host = new ProgressStubHost();
        await using var progress = start(host);

        var results = await declaration(progress).Run(TestContext.Current.CancellationToken);
        results.ExitCode.ShouldBe(0, results.ToText());

        // With no RunTagPrefix the gate tags its units under the progress id, so the step can follow its run.
        results.Units.ShouldHaveSingleItem().RunTag.ShouldBe($"push-gate-905/{unitName}");

        await progress.FlushAsync();
        var requests = host.Requests;
        requests.Select(r => r.Path).ShouldBe([
            "/api/progress",
            "/api/progress/push-gate-905/steps",
            "/api/progress/push-gate-905/report",
            "/api/progress/push-gate-905/report"
        ]);

        requests[1].Body["parent"]!.GetValue<string>().ShouldBe("suites");
        var step = requests[1].Body["steps"]!.AsArray().ShouldHaveSingleItem()!;
        step["id"]!.GetValue<string>().ShouldBe(unitName);
        step["runTag"]!.GetValue<string>().ShouldBe($"push-gate-905/{unitName}");

        requests[2].Body["state"]!.GetValue<string>().ShouldBe("running");
        requests[3].Body["state"]!.GetValue<string>().ShouldBe("done");
        requests[3].Body["exitCode"]!.GetValue<int>().ShouldBe(0);
        requests[3].Body["note"]!.GetValue<string>().ShouldContain("2 passed");
    }

    [Fact]
    public async Task a_gate_stopped_by_its_preflight_marks_every_unit_skipped_with_the_reason()
    {
        using var host = new ProgressStubHost();
        await using var progress = start(host);

        var results = await declaration(progress, trackHealthy: false).Run(TestContext.Current.CancellationToken);
        results.AbortReason.ShouldNotBeNull();

        await progress.FlushAsync();
        var reports = host.Requests.Where(r => r.Path.EndsWith("/report")).Select(r => r.Body).ToList();
        reports.Count.ShouldBe(2);
        reports[0]["step"]!.GetValue<string>().ShouldBe(unitName);
        reports[0]["state"]!.GetValue<string>().ShouldBe("skipped");
        reports[0]["note"]!.GetValue<string>().ShouldContain("preflight failed");
        reports[1]["message"]!.GetValue<string>().ShouldStartWith("Gate stopped: preflight failed");
    }

    [Fact]
    public async Task a_gate_without_a_progress_reports_nothing_and_keeps_its_untagged_runs()
    {
        using var host = new ProgressStubHost();
        var gate = declaration(null!);
        gate.Progress = null;

        var results = await gate.Run(TestContext.Current.CancellationToken);
        results.Units.ShouldHaveSingleItem().RunTag.ShouldBeNull();
        host.Requests.ShouldBeEmpty();
    }
}
