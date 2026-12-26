using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>
/// bobcat#989 — the gate fails (or warns) on the two signals that a suite has silently stopped
/// testing: a test project in the solution that no unit runs, and a unit whose discovered count
/// falls, or whose skipped count rises, since its last run with no reason given. No test host:
/// project files on disk and fake workers.
/// </summary>
public class GateChecksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bobcat-gate-checks-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];

    public GateChecksTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private const string xunitHost =
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>" +
        "<ItemGroup><PackageReference Include=\"xunit.v3\" /></ItemGroup></Project>";

    private const string library =
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";

    /// <summary>A project file under <c>src/{name}</c>, with the host file where the SDK would put it.</summary>
    private string project(string name, string content = xunitHost)
    {
        var directory = Path.Combine(_root, "src", name);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name + ".csproj");
        File.WriteAllText(path, content);

        var host = Path.Combine(directory, "bin", "Debug", "net10.0", OperatingSystem.IsWindows() ? name + ".exe" : name);
        Directory.CreateDirectory(Path.GetDirectoryName(host)!);
        File.WriteAllText(host, "");
        return path;
    }

    private string slnx(params string[] projects)
    {
        var path = Path.Combine(_root, "repo.slnx");
        File.WriteAllText(path,
            "<Solution>\n" +
            string.Concat(projects.Select(p => $"  <Project Path=\"{Path.GetRelativePath(_root, p).Replace('/', '\\')}\" />\n")) +
            "</Solution>\n");
        return path;
    }

    private GateDeclaration gate() => new()
    {
        SkipBuild = true,
        PublishToMonitor = false,
        DurationsPath = null,
        CountsPath = Path.Combine(_root, ".bobcat", "gate-counts.json"),
        WorkerBudget = 2,
        Log = line => { lock (_log) _log.Add(line); }
    };

    private static FakeWorkerFactory workers(int passing, int skipped = 0)
        => new()
        {
            Tests = Enumerable.Range(1, passing).Select(i => FakeWorkerFactory.InClass("Suite", $"passes{i}"))
                .Concat(Enumerable.Range(1, skipped).Select(i => FakeWorkerFactory.InClass("Suite", $"skipped{i}")))
                .ToList(),
            Outcome = (uid, _, _) => uid.Contains("skipped") ? WorkerTestState.Skipped : WorkerTestState.Passed
        };

    // ─── which projects are test projects ───────────────────────────

    [Fact]
    public void a_test_project_is_read_from_its_project_file()
    {
        GateCoverage.LooksLikeTestProject(project("XunitHost")).ShouldBeTrue();
        GateCoverage.LooksLikeTestProject(project("Library", library)).ShouldBeFalse();
        GateCoverage.LooksLikeTestProject(project("Nunit",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"NUnit\" Version=\"4.3.0\" /></ItemGroup></Project>")).ShouldBeTrue();
        GateCoverage.LooksLikeTestProject(project("MsTestSdk", "<Project Sdk=\"MSTest.Sdk/3.8.0\"></Project>")).ShouldBeTrue();
        GateCoverage.LooksLikeTestProject(project("Flagged",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>")).ShouldBeTrue();

        // A helper library on the platform's packages is not a host: it says so, or it only
        // references the extensibility half.
        GateCoverage.LooksLikeTestProject(project("ComplianceHelpers",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestingPlatformApplication>false</IsTestingPlatformApplication></PropertyGroup>" +
            "<ItemGroup><PackageReference Include=\"xunit.v3\" /></ItemGroup></Project>")).ShouldBeFalse();
        GateCoverage.LooksLikeTestProject(project("Extensions",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"xunit.v3.extensibility.core\" /></ItemGroup></Project>")).ShouldBeFalse();
    }

    [Fact]
    public void test_projects_are_read_from_an_slnx_an_sln_or_a_directory()
    {
        var tests = project("CoreTests");
        var lib = project("Core", library);
        var solution = slnx(tests, lib);

        GateCoverage.TestProjectsIn(solution, GateCoverage.LooksLikeTestProject).ShouldBe([tests]);

        var sln = Path.Combine(_root, "repo.sln");
        File.WriteAllText(sln,
            "Microsoft Visual Studio Solution File, Format Version 12.00\n" +
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"CoreTests\", \"src\\CoreTests\\CoreTests.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n" +
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Core\", \"src\\Core\\Core.csproj\", \"{22222222-2222-2222-2222-222222222222}\"\nEndProject\n");
        GateCoverage.TestProjectsIn(sln, GateCoverage.LooksLikeTestProject).ShouldBe([tests]);

        // A directory is searched, never its build output.
        File.WriteAllText(Path.Combine(_root, "src", "CoreTests", "bin", "Stray.csproj"), xunitHost);
        GateCoverage.TestProjectsIn(_root, GateCoverage.LooksLikeTestProject).ShouldBe([tests]);
    }

    // ─── a test project that runs nowhere ───────────────────────────

    [Fact]
    public void every_test_project_is_declared_left_out_with_a_reason_or_reported_as_running_nowhere()
    {
        var core = project("CoreTests");
        var manual = project("DaemonTests.ManualOnly");
        var nightly = project("NightlyTests");
        var lib = project("Core", library);

        var declaration = gate();
        declaration.UngatedProjects = GateCheck.Warn;
        declaration.Project(core);
        declaration.NotGated("NightlyTests", "runs in the nightly workflow");
        declaration.NotGated("RenamedAwayTests", "was renamed");

        var coverage = GateCoverage.Check(declaration, slnx(core, manual, nightly, lib));

        coverage.TestProjects.ShouldBe(["CoreTests", "DaemonTests.ManualOnly", "NightlyTests"]);
        coverage.Gated.ShouldBe(["CoreTests"]);
        coverage.NotGated.ShouldBe(new Dictionary<string, string> { ["NightlyTests"] = "runs in the nightly workflow" });
        coverage.Ungated.ShouldBe(["DaemonTests.ManualOnly"]);
        coverage.UnknownNotGated.ShouldBe(["RenamedAwayTests"]);
        coverage.Clean.ShouldBeFalse();
        coverage.Failure.ShouldBeNull();      // Warn reports; it never fails

        var text = coverage.ToText();
        text.ShouldContain("Test projects: 3 in repo.slnx; 1 gated, 1 left out with a reason, 1 running nowhere");
        text.ShouldContain("! DaemonTests.ManualOnly runs nowhere");
        text.ShouldContain("- NightlyTests is not gated: runs in the nightly workflow");
        text.ShouldContain("! NotGated names RenamedAwayTests, which is no test project in repo.slnx");
    }

    [Fact]
    public async Task under_fail_a_test_project_that_runs_nowhere_aborts_the_gate_before_anything_is_launched()
    {
        var core = project("CoreTests");
        var manual = project("DaemonTests.ManualOnly");
        var factory = workers(3);

        var declaration = gate();
        declaration.UngatedProjects = GateCheck.Fail;
        declaration.TestProjectsIn = slnx(core, manual);
        declaration.Project(core);
        declaration.WorkerFactory = _ => factory;

        var results = await declaration.Run(TestContext.Current.CancellationToken);

        results.ExitCode.ShouldBe(2);
        results.AbortReason.ShouldNotBeNull().ShouldContain("1 test project(s) in repo.slnx run nowhere: DaemonTests.ManualOnly");
        results.Units.ShouldHaveSingleItem().Verdict.ShouldBe(GateVerdict.NotRun);
        factory.Launched.ShouldBeEmpty();
        results.ToText().ShouldContain("! DaemonTests.ManualOnly runs nowhere");
    }

    [Fact]
    public async Task left_out_with_a_reason_the_gate_runs_and_the_report_shows_the_reason()
    {
        var core = project("CoreTests");
        var manual = project("DaemonTests.ManualOnly");

        var declaration = gate();
        declaration.UngatedProjects = GateCheck.Fail;
        declaration.Solution = slnx(core, manual);
        declaration.NotGated("DaemonTests.ManualOnly", "needs a person at the keyboard");
        declaration.Project(core);
        declaration.WorkerFactory = _ => workers(3);

        var results = await declaration.Run(TestContext.Current.CancellationToken);

        var text = results.ToText();
        results.ExitCode.ShouldBe(0, text);
        results.Coverage.ShouldNotBeNull().Clean.ShouldBeTrue();
        text.ShouldContain("- DaemonTests.ManualOnly is not gated: needs a person at the keyboard");
    }

    [Fact]
    public async Task the_coverage_check_is_off_by_default_and_needs_somewhere_to_read_when_on()
    {
        new GateDeclaration().UngatedProjects.ShouldBe(GateCheck.Off);

        var declaration = gate();
        declaration.UngatedProjects = GateCheck.Warn;
        declaration.Project(project("CoreTests"));

        (await Should.ThrowAsync<InvalidOperationException>(() => declaration.Run(TestContext.Current.CancellationToken)))
            .Message.ShouldContain("nowhere to read its test projects from");
    }

    [Fact]
    public void a_project_is_declared_or_left_out_never_both_and_never_without_a_reason()
    {
        var declaration = gate();
        declaration.Project(project("CoreTests"));

        Should.Throw<ArgumentException>(() => declaration.NotGated("CoreTests", "why not"));
        Should.Throw<ArgumentException>(() => declaration.NotGated("OtherTests", " "));

        declaration.NotGated("OtherTests", "runs elsewhere");
        Should.Throw<ArgumentException>(() => declaration.Project(project("OtherTests")));
    }

    // ─── counts that move without a reason ──────────────────────────

    [Fact]
    public void a_change_is_a_drop_past_the_tolerance_a_rise_in_skips_past_it_or_a_unit_that_ran_nothing()
    {
        var before = new UnitCounts(100, 2);

        GateCountChange.Compare("u", before, new UnitCounts(100, 2), 0, 0, null).ShouldBeNull();
        GateCountChange.Compare("u", before, new UnitCounts(120, 0), 0, 0, null).ShouldBeNull();   // more tests, fewer skips: fine
        GateCountChange.Compare("u", before, new UnitCounts(97, 2), 3, 0, null).ShouldBeNull();    // inside the tolerance
        GateCountChange.Compare("u", before, new UnitCounts(96, 2), 3, 0, null).ShouldNotBeNull().DiscoveredDrop.ShouldBe(4);
        GateCountChange.Compare("u", before, new UnitCounts(100, 5), 0, 3, null).ShouldBeNull();
        GateCountChange.Compare("u", before, new UnitCounts(100, 6), 0, 3, null).ShouldNotBeNull().SkippedRise.ShouldBe(4);

        // A first run is judged only on running nothing.
        GateCountChange.Compare("u", null, new UnitCounts(5, 5), 0, 0, null).ShouldBeNull();
        GateCountChange.Compare("u", null, new UnitCounts(0, 0), 0, 0, null).ShouldNotBeNull().RanNothing.ShouldBeTrue();

        GateCountChange.Compare("u", before, new UnitCounts(90, 9), 0, 0, null)!.Describe()
            .ShouldBe("discovered 100 → 90 (10 fewer); skipped 2 → 9 (7 more)");
        GateCountChange.Compare("u", before, new UnitCounts(0, 0), 0, 0, null)!.Describe()
            .ShouldBe("ran no tests (discovered 100 last time)");
    }

    [Fact]
    public async Task by_default_a_drop_is_reported_the_exit_code_is_unchanged_and_the_record_moves()
    {
        var core = project("CoreTests");

        var first = gate();
        first.Project(core);
        first.WorkerFactory = _ => workers(5);
        var baseline = await first.Run(TestContext.Current.CancellationToken);
        baseline.ExitCode.ShouldBe(0);
        baseline.CountChanges.ShouldBeEmpty();
        GateCounts.Load(first.CountsPath!).For("CoreTests.net10.0").ShouldBe(new UnitCounts(5, 0));

        var second = gate();
        second.CountChanges.ShouldBe(GateCheck.Warn);
        second.Project(core);
        second.WorkerFactory = _ => workers(3);
        var results = await second.Run(TestContext.Current.CancellationToken);

        var text = results.ToText();
        results.ExitCode.ShouldBe(0, text);
        results.CountChanges.ShouldHaveSingleItem().DiscoveredDrop.ShouldBe(2);
        text.ShouldContain("! CoreTests.net10.0 discovered 5 → 3 (2 fewer), with no reason given");
        GateCounts.Load(second.CountsPath!).For("CoreTests.net10.0").ShouldBe(new UnitCounts(3, 0));
    }

    [Fact]
    public async Task under_fail_an_unexplained_change_fails_the_gate_until_a_reason_is_given()
    {
        var core = project("CoreTests");

        GateDeclaration declare(int passing, int skipped, string? reason = null)
        {
            var declaration = gate();
            declaration.CountChanges = GateCheck.Fail;
            declaration.Project(core);
            declaration.WorkerFactory = _ => workers(passing, skipped);
            if (reason is not null) declaration.ExplainCountChange("CoreTests", reason);
            return declaration;
        }

        (await declare(10, 0).Run(TestContext.Current.CancellationToken)).ExitCode.ShouldBe(0);

        // Two tests gone and two more skipped: red, every unit having passed.
        var red = await declare(6, 2).Run(TestContext.Current.CancellationToken);
        var text = red.ToText();
        red.ExitCode.ShouldBe(1, text);
        red.Units.ShouldHaveSingleItem().Verdict.ShouldBe(GateVerdict.Passed);
        text.ShouldContain("discovered 10 → 8 (2 fewer); skipped 0 → 2 (2 more), with no reason given");
        text.ShouldContain("COUNTS FAILED: 1 unit(s) changed their test counts with no reason given");
        text.ShouldContain("1 unexplained count change(s).");

        // Running it again does not turn it green: the record kept the old counts.
        GateCounts.Load(Path.Combine(_root, ".bobcat", "gate-counts.json")).For("CoreTests.net10.0").ShouldBe(new UnitCounts(10, 0));
        (await declare(6, 2).Run(TestContext.Current.CancellationToken)).ExitCode.ShouldBe(1);

        // A reason explains it: green, the reason in the report, and the record moves.
        var explained = await declare(6, 2, "GH-123 retired the legacy saga tests").Run(TestContext.Current.CancellationToken);
        var explainedText = explained.ToText();
        explained.ExitCode.ShouldBe(0, explainedText);
        explained.CountChanges.ShouldHaveSingleItem().Explained.ShouldBeTrue();
        explainedText.ShouldContain("- CoreTests.net10.0 discovered 10 → 8 (2 fewer); skipped 0 → 2 (2 more): GH-123 retired the legacy saga tests");
        GateCounts.Load(Path.Combine(_root, ".bobcat", "gate-counts.json")).For("CoreTests.net10.0").ShouldBe(new UnitCounts(8, 2));

        // Left in the declaration once the counts have settled, the reason is reported as unused.
        var settled = await declare(6, 2, "GH-123 retired the legacy saga tests").Run(TestContext.Current.CancellationToken);
        settled.ExitCode.ShouldBe(0);
        settled.UnusedCountReasons.ShouldBe(["CoreTests"]);
        settled.ToText().ShouldContain("? a reason is given for CoreTests, but its counts did not move");
    }

    [Fact]
    public async Task a_unit_that_runs_no_test_is_a_change_even_on_its_first_run()
    {
        var declaration = gate();
        declaration.CountChanges = GateCheck.Fail;
        declaration.Project(project("EmptyTests"));
        declaration.WorkerFactory = _ => workers(0);

        var results = await declaration.Run(TestContext.Current.CancellationToken);

        var text = results.ToText();
        results.ExitCode.ShouldBe(1, text);
        results.CountChanges.ShouldHaveSingleItem().RanNothing.ShouldBeTrue();
        text.ShouldContain("! EmptyTests.net10.0 ran no tests, with no reason given");
    }

    [Fact]
    public async Task off_reports_nothing_and_keeps_no_record()
    {
        var declaration = gate();
        declaration.CountChanges = GateCheck.Off;
        declaration.Project(project("EmptyTests"));
        declaration.WorkerFactory = _ => workers(0);

        var results = await declaration.Run(TestContext.Current.CancellationToken);

        results.ExitCode.ShouldBe(0);
        results.CountChanges.ShouldBeEmpty();
        File.Exists(declaration.CountsPath!).ShouldBeFalse();
    }
}
