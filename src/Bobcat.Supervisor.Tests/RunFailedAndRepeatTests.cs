using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>
/// bobcat#572: <c>bobcat run</c> always leaves <c>obj/bobcat/last-run.json</c> behind, and
/// <c>--failed</c> / <c>--repeat</c> run from it. Driven through the <c>bobcat</c> executable
/// against <c>Bobcat.Supervisor.ProjectedWorker</c>, whose <c>Basics/always fails</c> is red on
/// purpose — the file is the tool's, so a class nothing ships would prove nothing.
/// </summary>
/// <remarks>
/// One class, so its tests run one at a time: they share the worker project's state file. The
/// supervised runs of bobcat#546 (<c>--retries</c>, <c>--workers</c>, <c>--stall</c>) are here for
/// the same reason.
/// </remarks>
public class RunFailedAndRepeatTests : IDisposable
{
    /// <summary>The <c>bobcat</c> tool, whose assembly is <c>Bobcat.Cli</c> (see Bobcat.Console.csproj).</summary>
    private static readonly string tool = Path.Combine(
        Path.GetDirectoryName(WorkerHosts.Locate("Bobcat.Console"))!,
        OperatingSystem.IsWindows() ? "Bobcat.Cli.exe" : "Bobcat.Cli");

    private static readonly string configuration = Path.GetFileName(
        Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!);

    private static readonly string project = Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(WorkerHosts.ProjectedWorker)!, "..", "..", "..", "Bobcat.Supervisor.ProjectedWorker.csproj"));

    private static readonly string lastRun = Path.Combine(Path.GetDirectoryName(project)!, "obj", "bobcat", "last-run.json");

    // bobcat#1036's replay runs against the samples, whose AnyHistory rule is armed by an environment variable
    private static readonly string samples = Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(WorkerHosts.Locate("Bobcat.Xunit.Samples"))!, "..", "..", "..", "Bobcat.Xunit.Samples.csproj"));

    private static readonly string samplesLastRun = Path.Combine(Path.GetDirectoryName(samples)!, "obj", "bobcat", "last-run.json");

    public RunFailedAndRepeatTests() => forget();

    public void Dispose() => forget();

    private static void forget()
    {
        if (File.Exists(lastRun)) File.Delete(lastRun);
        if (File.Exists(samplesLastRun)) File.Delete(samplesLastRun);
    }

    private static Task<(int ExitCode, string Output, string Error)> samplesRun(
        IReadOnlyDictionary<string, string> environment, params string[] arguments)
        => run([tool, "run", samples, "--no-build", "--configuration", configuration, .. arguments], environment);

    private static Task<(int ExitCode, string Output, string Error)> bobcat(params string[] arguments)
        => bobcat(new Dictionary<string, string>(), arguments);

    private static Task<(int ExitCode, string Output, string Error)> bobcat(
        IReadOnlyDictionary<string, string> environment, params string[] arguments)
        => command("run", environment, arguments);

    private static Task<(int ExitCode, string Output, string Error)> command(
        string name, IReadOnlyDictionary<string, string> environment, params string[] arguments)
        => run([tool, name, project, "--no-build", "--configuration", configuration, .. arguments], environment);

    private static async Task<(int ExitCode, string Output, string Error)> run(
        string[] commandLine, IReadOnlyDictionary<string, string>? environment = null)
    {
        environment ??= new Dictionary<string, string>();
        var start = new ProcessStartInfo(commandLine[0])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        foreach (var argument in commandLine.Skip(1)) start.ArgumentList.Add(argument);

        start.Environment["BOBCAT_MONITOR"] = "0";
        foreach (var (key, value) in environment) start.Environment[key] = value;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);

        return (process.ExitCode, await output, await error);
    }

    private static JsonNode recorded() => JsonNode.Parse(File.ReadAllText(lastRun))!;

    private static string[] strings(JsonNode? array) => array!.AsArray().Select(x => x!.GetValue<string>()).ToArray();

    private static string[] scenariosIn(string resultsJson)
    {
        using var document = JsonDocument.Parse(resultsJson);
        return document.RootElement.GetProperty("scenarios").EnumerateArray()
            .Select(x => x.GetProperty("id").GetString()!)
            .ToArray();
    }

    [Fact]
    public async Task a_run_records_what_failed_and_failed_reruns_exactly_that()
    {
        var first = await bobcat("--feature", "Basics");
        first.ExitCode.ShouldNotBe(0, first.Output);

        var state = recorded();
        strings(state["failed"]).ShouldBe(["Basics/always fails"]);
        state["resultsRead"]!.GetValue<bool>().ShouldBeTrue();
        state["exitCode"]!.GetValue<int>().ShouldBe(2);
        strings(state["arguments"]!["selection"]).ShouldContain("Basics/passes");
        strings(state["arguments"]!["selection"]).ShouldNotContain(x => !x.StartsWith("Basics/"));

        // Reserved for seeded order (C8): present now so --repeat needs no format change later
        state.AsObject().ContainsKey("seed").ShouldBeTrue();

        var rerun = await bobcat("--failed", "--json");
        rerun.ExitCode.ShouldNotBe(0, rerun.Error);
        scenariosIn(rerun.Output).ShouldBe(["Basics/always fails"]);

        // The rerun is itself the last run now, narrowed to what it ran
        strings(recorded()["arguments"]!["selection"]).ShouldBe(["Basics/always fails"]);
    }

    /// <summary>
    /// bobcat#1036: a broken <c>AnyHistory</c> rule's seed is kept with the failure in <c>last-run.json</c>, and
    /// <c>--failed</c> and <c>--repeat</c> start the rule from it, so the history that broke it is the first one
    /// checked. An explicit <c>BOBCAT_HISTORY_SEED</c> still wins.
    /// </summary>
    [Fact]
    public async Task failed_replays_a_broken_history_from_the_seed_it_broke_on()
    {
        var armed = new Dictionary<string, string> { ["BOBCAT_HISTORY_PROBE"] = "true" };
        var first = await samplesRun(armed, "--feature", "Any account", "--json");
        first.ExitCode.ShouldNotBe(0, first.Error);
        first.Output.ShouldNotContain("the first history");

        var seeds = JsonNode.Parse(File.ReadAllText(samplesLastRun))!["historySeeds"]!.AsArray();
        var seed = seeds.ShouldHaveSingleItem()!;
        seed["id"]!.GetValue<string>().ShouldBe("Any account/a history stays short");
        seed["rule"]!.GetValue<string>().ShouldBe("a history stays short");
        var number = seed["seed"]!.GetValue<int>();
        number.ShouldBeGreaterThan(1);

        // The results file carries it beside the failure too
        using (var document = JsonDocument.Parse(first.Output))
        {
            document.RootElement.GetProperty("scenarios")[0].GetProperty("historySeeds")[0].GetProperty("seed").GetInt32().ShouldBe(number);
        }

        var replay = await samplesRun(armed, "--failed", "--json");
        replay.ExitCode.ShouldNotBe(0, replay.Error);
        replay.Error.ShouldContain($"BOBCAT_HISTORY_SEED={number}");
        replay.Output.ShouldContain("the first history");
        replay.Output.ShouldContain($"BOBCAT_HISTORY_SEED={number}");

        var repeat = await samplesRun(armed, "--repeat");
        repeat.ExitCode.ShouldNotBe(0, repeat.Output);
        repeat.Output.ShouldContain("the first history");

        // An explicit seed still wins
        var chosen = await samplesRun(new Dictionary<string, string>(armed) { ["BOBCAT_HISTORY_SEED"] = "1" }, "--failed", "--json");
        chosen.Output.ShouldNotContain("the first history");
    }

    [Fact]
    public async Task repeat_replays_the_selection_and_flags()
    {
        var first = await bobcat("--feature", "Basics", "--scenario", "also passes", "--json");
        first.ExitCode.ShouldBe(0, first.Error);
        strings(recorded()["failed"]).ShouldBeEmpty();

        // --json is replayed too: standard output is the results file again
        var again = await bobcat("--repeat");
        again.ExitCode.ShouldBe(0, again.Error);
        scenariosIn(again.Output).ShouldBe(["Basics/also passes"]);
    }

    /// <summary>
    /// bobcat#541: <c>--html</c> writes the page from the run's results, and is replayed by
    /// <c>--repeat</c>. The page is a template only a tool packed with EmbedFrontend carries, so a
    /// plain build says why there is no page instead — and either way the run's verdict is the
    /// specifications', never the page's. ui-smoke.yml opens a page the packed tool wrote.
    /// </summary>
    [Fact]
    public async Task html_writes_the_results_page_or_says_why_it_cannot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bobcat-run-html", Guid.NewGuid().ToString("N"));
        var page = Path.Combine(directory, "results.html");
        try
        {
            var run = await bobcat("--feature", "Basics", "--scenario", "also passes", "--html", page);
            run.ExitCode.ShouldBe(0, run.Output);

            if (File.Exists(page))
            {
                File.ReadAllText(page).ShouldContain("Basics");
            }
            else
            {
                string.Join(' ', run.Output.Split((char[])['\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries))
                    .ShouldContain("built without its web pages");
            }

            recorded()["arguments"]!["html"]!.GetValue<string>().ShouldBe(page);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// bobcat#984: <c>bobcat soak</c> over the real worker. The flaky probe fails its first execution
    /// only, so ten repetitions in one process are exactly one failure in ten.
    /// </summary>
    [Fact]
    public async Task soak_measures_how_often_a_specification_fails()
    {
        var directory = Directory.CreateTempSubdirectory("bobcat-soak-").FullName;
        try
        {
            var environment = new Dictionary<string, string>
            {
                ["BOBCAT_FLAKY_STATE"] = Path.Combine(directory, "flaky"),
                ["BOBCAT_RESULTS"] = Path.Combine(directory, "results")
            };
            var file = Path.Combine(directory, "reports", "soak.json");
            var ledger = Path.Combine(directory, "ledger", "ledger.json");

            var soak = await command("soak", environment, "--scenario", "flaky until", "--times", "10", "--json", "--out", file,
                "--ledger", ledger);

            soak.ExitCode.ShouldNotBe(0, soak.Error);
            var test = JsonNode.Parse(soak.Output)!["tests"]!.AsArray().ShouldHaveSingleItem()!;
            test["runs"]!.GetValue<int>().ShouldBe(10, soak.Output);
            test["failed"]!.GetValue<int>().ShouldBe(1, soak.Output);
            test["failures"]![0]!["errorType"]!.GetValue<string>().ShouldBe("System.InvalidOperationException");
            File.ReadAllText(file).ShouldBe(soak.Output.TrimEnd());

            // No results file per repetition, though the environment asked for them, and no last run
            Directory.Exists(environment["BOBCAT_RESULTS"]).ShouldBeFalse();
            File.Exists(lastRun).ShouldBeFalse();

            // bobcat#984: a soak record in the ledger, among no runs, which `bobcat flakiness` reads back
            var recorded = Bobcat.Ledger.TestLedger.Load(ledger);
            recorded.Tests.ShouldBeEmpty();
            recorded.Soaks.ShouldHaveSingleItem().Value.ShouldHaveSingleItem().Failed.ShouldBe(1);

            var flakiness = await run([tool, "flakiness", ledger, "--json"]);
            flakiness.ExitCode.ShouldBe(0, flakiness.Error);
            var line = JsonNode.Parse(flakiness.Output)!["tests"]!.AsArray().ShouldHaveSingleItem()!;
            line["latestSoak"]!["runs"]!.GetValue<int>().ShouldBe(10);
            line["latestSoak"]!["causes"]![0]!["type"]!.GetValue<string>().ShouldBe("System.InvalidOperationException");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// bobcat#1029: the suite's own capture (<c>SoakCaptureSpecs</c>' order board) runs in the worker as each
    /// failed attempt closes, lands beside the ledger, and the ledger's soak record links it.
    /// </summary>
    [Fact]
    public async Task soak_keeps_the_suites_capture_of_each_failed_attempt_beside_the_ledger()
    {
        var directory = Directory.CreateTempSubdirectory("bobcat-soak-capture-").FullName;
        try
        {
            var ledger = Path.Combine(directory, "ledger.json");
            var soak = await run([tool, "soak", samples, "--no-build", "--configuration", configuration,
                "--feature", "Order board", "--times", "2", "--json", "--ledger", ledger],
                new Dictionary<string, string> { ["BOBCAT_SOAK_PROBE"] = "true" });

            soak.ExitCode.ShouldBe(1, soak.Error);
            var test = JsonNode.Parse(soak.Output)!["tests"]!.AsArray().ShouldHaveSingleItem()!;
            test["failed"]!.GetValue<int>().ShouldBe(2, soak.Output);

            var captures = test["captures"]!.AsArray();
            captures.Select(c => c!["repetition"]!.GetValue<int>()).ShouldBe([1, 2], soak.Output);
            captures.ShouldAllBe(c => c!["source"]!.GetValue<string>() == "suite" && c["error"] == null);

            var first = captures[0]!["directory"]!.GetValue<string>();
            first.ShouldStartWith(Path.Combine(directory, "ledger.captures"));
            File.ReadAllText(Path.Combine(first, "order-board.txt")).ReplaceLineEndings("\n").ShouldBe("order-1\norder-2\norder-1");

            var record = Bobcat.Ledger.TestLedger.Load(ledger).Soaks.ShouldHaveSingleItem().Value.ShouldHaveSingleItem();
            var link = record.Captures.Select(c => c.Path).ToList();
            link.Count.ShouldBe(2);
            link.ShouldAllBe(path => path.StartsWith("ledger.captures/", StringComparison.Ordinal));
            Directory.Exists(Path.Combine(directory, link[0])).ShouldBeTrue();

            // Outside a soak the same failure captures nothing
            var ordinary = await samplesRun(new Dictionary<string, string> { ["BOBCAT_SOAK_PROBE"] = "true" }, "--feature", "Order board");
            ordinary.ExitCode.ShouldNotBe(0, ordinary.Error);
            Directory.GetDirectories(directory).Select(Path.GetFileName).ShouldBe(["ledger.captures"]);
        }
        finally
        {
            forget();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task soak_failed_soaks_what_the_last_run_left_red_and_leaves_that_record_alone()
    {
        await bobcat("--feature", "Basics");
        var before = File.ReadAllText(lastRun);

        var soak = await command("soak", new Dictionary<string, string>(), "--failed", "--times", "3", "--workers", "2");

        soak.ExitCode.ShouldNotBe(0, soak.Error);
        soak.Output.ShouldContain("Soak: 1 test(s)");
        soak.Output.ShouldContain("Basics.always_fails");
        soak.Output.ShouldContain("3 of 3 runs failed");
        File.ReadAllText(lastRun).ShouldBe(before);
    }

    [Fact]
    public async Task soak_counts_a_real_hang_and_a_real_crash_for_what_they_are()
    {
        var armed = new Dictionary<string, string> { ["BOBCAT_HANG"] = "true", ["BOBCAT_CRASH"] = "true" };

        var hang = command("soak", armed, "--scenario", "hangs when armed", "--times", "5", "--stop-after", "1", "--stall", "1s", "--json");
        var crash = command("soak", armed, "--scenario", "kills the worker", "--times", "2", "--json");

        var hung = JsonNode.Parse((await hang).Output)!["tests"]![0]!;
        hung["failed"]!.GetValue<int>().ShouldBe(1);
        hung["stoppedEarly"]!.GetValue<bool>().ShouldBeTrue();
        hung["failures"]![0]!["example"]!.GetValue<string>().ShouldStartWith("Stalled");

        var crashed = JsonNode.Parse((await crash).Output)!["tests"]![0]!;
        crashed["runs"]!.GetValue<int>().ShouldBe(0);
        crashed["noVerdict"]!.GetValue<int>().ShouldBe(2);
        crashed["failureRate"].ShouldBeNull();
        (await crash).ExitCode.ShouldNotBe(0);
    }

    [Fact]
    public async Task an_interleaved_soak_counts_only_what_it_was_asked_for_and_says_how_to_replay_it()
    {
        // bobcat#984: the real worker's other specifications as neighbours, Basics/always fails among them
        var soak = await command("soak", new Dictionary<string, string>(),
            "--scenario", "passes", "--times", "3", "--neighbours", "4", "--seed", "5", "--json");

        soak.ExitCode.ShouldBe(0, soak.Output + soak.Error);
        var report = JsonNode.Parse(soak.Output)!;
        report["seed"]!.GetValue<int>().ShouldBe(5);
        report["neighbours"]!.GetValue<int>().ShouldBe(4);
        report["neighbourPool"]!.GetValue<int>().ShouldBeGreaterThan(4);
        // Only what --scenario selected is reported (passes and also_passes), never a neighbour
        var tests = report["tests"]!.AsArray().Select(x => x!).ToList();
        tests.Select(x => x["displayName"]!.GetValue<string>()).ShouldAllBe(name => name.EndsWith("passes"));
        tests.ShouldAllBe(x => x["runs"]!.GetValue<int>() == 3);
        tests[0]["evidence"]!.GetValue<string>().ShouldContain("interleaved with 4 other tests (seed 5)");

        var seedAlone = await command("soak", new Dictionary<string, string>(), "--scenario", "passes", "--seed", "5");
        seedAlone.ExitCode.ShouldNotBe(0);
        seedAlone.Output.ShouldContain("--seed draws the neighbours of an interleaved soak");
    }

    [Fact]
    public async Task soak_refuses_a_whole_suite_and_a_flag_that_makes_no_sense()
    {
        var bare = await command("soak", new Dictionary<string, string>());
        bare.ExitCode.ShouldNotBe(0);
        bare.Output.ShouldContain("Say what to soak");

        var zero = await command("soak", new Dictionary<string, string>(), "--scenario", "passes", "--times", "0");
        zero.ExitCode.ShouldNotBe(0);
        zero.Output.ShouldContain("--times must be 1 or more");
    }

    [Fact]
    public async Task an_identity_the_suite_no_longer_has_is_refused_by_name()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lastRun)!);
        File.WriteAllText(lastRun, """
            {
              "version": 1,
              "timestamp": "2026-10-16T00:00:00+00:00",
              "exitCode": 2,
              "resultsRead": true,
              "failed": [ "Basics/always fails", "Basics/renamed since" ],
              "arguments": { "framework": "net10.0", "configuration": "Debug", "selection": [] },
              "seed": null
            }
            """);

        var refused = await bobcat("--failed");

        refused.ExitCode.ShouldNotBe(0);
        refused.Output.ShouldContain("Basics/renamed since");
        refused.Output.ShouldNotContain("Specifications failed");

        // Nothing ran, so nothing was recorded over it
        strings(recorded()["failed"]).ShouldContain("Basics/renamed since");
    }

    [Fact]
    public async Task nothing_failed_says_so_and_exits_zero()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lastRun)!);
        File.WriteAllText(lastRun, """
            { "version": 1, "timestamp": "2026-10-16T00:00:00+00:00", "exitCode": 0, "resultsRead": true,
              "failed": [], "arguments": { "selection": [] }, "seed": null }
            """);

        var result = await bobcat("--failed");

        result.ExitCode.ShouldBe(0);
        result.Output.ShouldContain("Nothing failed");
    }

    [Fact]
    public async Task failed_with_no_last_run_is_refused()
    {
        var result = await bobcat("--failed");

        result.ExitCode.ShouldNotBe(0);
        result.Output.ShouldContain("no last run");
    }

    [Fact]
    public async Task a_refusal_is_printed_when_the_terminal_type_has_no_width()
    {
        // TERM=linux with no terminal: .NET reports a console width of -1, and Spectre printed nothing
        var environment = new Dictionary<string, string> { ["TERM"] = "linux" };

        var result = await bobcat(environment, "--failed");
        result.ExitCode.ShouldNotBe(0);
        result.Output.ShouldContain("no last run");

        // --json moves every message to standard error, through a console of its own
        var json = await bobcat(environment, "--failed", "--json");
        json.ExitCode.ShouldNotBe(0);
        json.Error.ShouldContain("no last run");
    }

    private static Dictionary<string, string> flakyState(out string path)
    {
        path = Path.Combine(Path.GetTempPath(), $"bobcat-flaky-{Guid.NewGuid():N}");
        return new Dictionary<string, string> { ["BOBCAT_FLAKY_STATE"] = path };
    }

    [Fact]
    public async Task retries_makes_the_run_supervised_and_a_pass_on_retry_is_not_a_failure()
    {
        var environment = flakyState(out var state);
        try
        {
            var run = await bobcat(environment, "--scenario", "flaky until second attempt", "--retries", "2");

            run.ExitCode.ShouldBe(0, run.Output);
            run.Output.ShouldContain("1 passed on retry");
            run.Output.ShouldContain("Passed on retry (not clean passes)");

            // The first attempt's results file says it failed; the retry's says it passed, and wins
            strings(recorded()["failed"]).ShouldBeEmpty();
            recorded()["arguments"]!["retries"]!.GetValue<int>().ShouldBe(2);
        }
        finally
        {
            File.Delete(state);
        }
    }

    [Fact]
    public async Task without_retries_a_retry_trait_retries_nothing()
    {
        var environment = flakyState(out var state);
        try
        {
            var run = await bobcat(environment, "--scenario", "flaky until second attempt");

            run.ExitCode.ShouldNotBe(0, run.Output);
            strings(recorded()["failed"]).ShouldBe(["Fussy/flaky until second attempt"]);
            recorded()["arguments"]!["retries"].ShouldBeNull();
        }
        finally
        {
            File.Delete(state);
        }
    }

    [Fact]
    public async Task workers_runs_the_selection_in_lanes_and_repeat_replays_it()
    {
        var run = await bobcat("--feature", "Basics", "--workers", "2", "--stall", "90s");

        run.ExitCode.ShouldNotBe(0, run.Output);
        run.Output.ShouldContain("3 passed, 1 failed");
        strings(recorded()["failed"]).ShouldBe(["Basics/always fails"]);

        var arguments = recorded()["arguments"]!;
        arguments["workers"]!.GetValue<int>().ShouldBe(2);
        arguments["stall"]!.GetValue<string>().ShouldBe("90s");
        arguments["stallAction"]!.GetValue<string>().ShouldBe("report");

        var again = await bobcat("--repeat");
        again.ExitCode.ShouldNotBe(0, again.Output);
        again.Output.ShouldContain("3 passed, 1 failed");
        recorded()["arguments"]!["workers"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task a_stall_is_named_and_abort_stops_the_run()
    {
        var run = await bobcat(new Dictionary<string, string> { ["BOBCAT_HANG"] = "true" },
            "--scenario", "hangs when armed", "--stall", "2s", "--stall-action", "abort");

        run.ExitCode.ShouldNotBe(0, run.Output);
        run.Output.ShouldContain("Stalled (in flight past the stall threshold)");
        run.Output.ShouldContain("The run was aborted");
    }

    /// <summary>
    /// The features each results file in <paramref name="directory"/> holds, in the order the files'
    /// brackets started. A supervised worker writes one file per request, so under a random order
    /// (one request per class) this is the order the classes ran in — the rendered console sorts
    /// by feature and says nothing about it.
    /// </summary>
    private static string[] featuresByStart(string directory)
        => Directory.EnumerateFiles(directory, "*.json")
            .Where(f => !f.EndsWith(".schema.json", StringComparison.Ordinal))
            .Select(f =>
            {
                using var document = JsonDocument.Parse(File.ReadAllText(f));
                var run = document.RootElement.GetProperty("run");
                var features = document.RootElement.GetProperty("scenarios").EnumerateArray()
                    .Select(s => s.GetProperty("feature").GetString()!).Distinct().Single();
                return (StartedAt: run.GetProperty("startedAt").GetDateTimeOffset(), Feature: features,
                    Order: run.TryGetProperty("order", out var o) ? o.GetString() : null,
                    Seed: run.TryGetProperty("seed", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : (int?)null);
            })
            .OrderBy(x => x.StartedAt)
            .Select(x => $"{x.Feature} ({x.Order}, {x.Seed})")
            .ToArray();

    /// <summary>
    /// bobcat#578: a random order runs the classes in the seed's order (one request per class, so the
    /// framework's own collection order — <c>Basics</c> before <c>Fussy</c> in this worker — does not
    /// decide), says its seed, stamps it on every worker's results file, and <c>--repeat</c> runs the
    /// same order from <c>last-run.json</c>.
    /// </summary>
    [Fact]
    public async Task order_random_runs_the_classes_in_the_seeds_order_and_repeat_reproduces_it()
    {
        // Two classes, three scenarios: "passes" matches Basics/passes and Basics/also passes. One
        // --scenario with two values: a second --scenario flag replaces the first in JasperFx's parser.
        string[] selection = ["--scenario", "passes", "flaky until second attempt"];

        // A seed that puts Fussy first: the worker's own orderer always runs Basics first, so this
        // is the case only the supervisor's per-class requests can produce.
        var seed = Enumerable.Range(1, 100).First(s => WorkPlan.Shuffle(["Basics", "Fussy"], s)[0] == "Fussy");
        var basicsFirst = Enumerable.Range(1, 100).First(s => WorkPlan.Shuffle(["Basics", "Fussy"], s)[0] == "Basics");

        var results = Path.Combine(Path.GetTempPath(), "bobcat-run-order", Guid.NewGuid().ToString("N"));
        try
        {
            var run = await bobcat([.. selection, "--order", "random", "--seed", seed.ToString(), "--results", Path.Combine(results, "first")]);
            run.ExitCode.ShouldBe(0, run.Output);
            run.Output.ShouldContain($"Order: random, seed {seed}");
            run.Output.ShouldContain("3 passed");
            featuresByStart(Path.Combine(results, "first")).ShouldBe([$"Fussy (random, {seed})", $"Basics (random, {seed})"]);

            recorded()["seed"]!.GetValue<int>().ShouldBe(seed);
            recorded()["arguments"]!["order"]!.GetValue<string>().ShouldBe("random");

            var again = await bobcat("--repeat", "--results", Path.Combine(results, "again"));
            again.ExitCode.ShouldBe(0, again.Output);
            again.Output.ShouldContain($"Order: random, seed {seed}");
            featuresByStart(Path.Combine(results, "again")).ShouldBe([$"Fussy (random, {seed})", $"Basics (random, {seed})"]);
            recorded()["seed"]!.GetValue<int>().ShouldBe(seed);

            // The other way round for a seed that keeps Basics first, so the order is the seed's and not an accident.
            var reversed = await bobcat([.. selection, "--order", "random", "--seed", basicsFirst.ToString(), "--results", Path.Combine(results, "reversed")]);
            reversed.ExitCode.ShouldBe(0, reversed.Output);
            featuresByStart(Path.Combine(results, "reversed")).ShouldBe([$"Basics (random, {basicsFirst})", $"Fussy (random, {basicsFirst})"]);

            // And a declared run is one request, one file, with no order of its own.
            var declared = await bobcat([.. selection, "--workers", "1", "--results", Path.Combine(results, "declared")]);
            declared.ExitCode.ShouldBe(0, declared.Output);
            Directory.EnumerateFiles(Path.Combine(results, "declared"), "*.json").Count(f => !f.EndsWith(".schema.json")).ShouldBe(1);
            using var document = JsonDocument.Parse(File.ReadAllText(Directory.EnumerateFiles(Path.Combine(results, "declared"), "*.json").Single(f => !f.EndsWith(".schema.json"))));
            document.RootElement.GetProperty("run").TryGetProperty("order", out var order).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(results)) Directory.Delete(results, recursive: true);
        }
    }

    /// <summary>
    /// bobcat#577: <c>--distribution lazy</c> pulls one class per request (so one results file per
    /// class, each saying it was lazy), says so at the top of the run, and <c>--repeat</c> runs lazy again.
    /// </summary>
    [Fact]
    public async Task distribution_lazy_pulls_one_class_per_request_and_repeat_replays_it()
    {
        string[] selection = ["--scenario", "passes", "flaky until second attempt"];
        var results = Path.Combine(Path.GetTempPath(), "bobcat-run-lazy", Guid.NewGuid().ToString("N"));
        try
        {
            var run = await bobcat([.. selection, "--distribution", "lazy", "--results", Path.Combine(results, "first")]);
            run.ExitCode.ShouldBe(0, run.Output);
            run.Output.ShouldContain(RunReport.DistributionLine);
            run.Output.ShouldContain("3 passed");

            var files = Directory.EnumerateFiles(Path.Combine(results, "first"), "*.json")
                .Where(f => !f.EndsWith(".schema.json", StringComparison.Ordinal)).ToList();
            files.Count.ShouldBe(2);
            foreach (var file in files)
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                document.RootElement.GetProperty("run").GetProperty("distribution").GetString().ShouldBe("lazy");
            }

            recorded()["arguments"]!["distribution"]!.GetValue<string>().ShouldBe("lazy");
            recorded()["arguments"]!["workers"]!.GetValue<int>().ShouldBe(1);

            var again = await bobcat("--repeat");
            again.ExitCode.ShouldBe(0, again.Output);
            again.Output.ShouldContain(RunReport.DistributionLine);
            recorded()["arguments"]!["distribution"]!.GetValue<string>().ShouldBe("lazy");

            // Eager, the default, says nothing and records nothing.
            var eager = await bobcat([.. selection, "--workers", "1"]);
            eager.ExitCode.ShouldBe(0, eager.Output);
            eager.Output.ShouldNotContain("Distribution:");
            recorded()["arguments"]!["distribution"].ShouldBeNull();
        }
        finally
        {
            if (Directory.Exists(results)) Directory.Delete(results, recursive: true);
        }
    }

    [Fact]
    public async Task order_random_without_a_seed_mints_one_and_records_it()
    {
        var run = await bobcat("--scenario", "also passes", "--order", "random");

        run.ExitCode.ShouldBe(0, run.Output);
        run.Output.ShouldContain("Order: random, seed ");

        var seed = recorded()["seed"]!.GetValue<int>();
        run.Output.ShouldContain($"seed {seed}");
        recorded()["arguments"]!["order"]!.GetValue<string>().ShouldBe("random");
    }

    [Fact]
    public async Task a_declared_run_records_no_seed_and_no_order()
    {
        var run = await bobcat("--scenario", "also passes", "--workers", "1");

        run.ExitCode.ShouldBe(0, run.Output);
        run.Output.ShouldNotContain("Order:");
        recorded()["seed"].ShouldBeNull();
        recorded()["arguments"]!["order"].ShouldBeNull();
    }

    [Theory]
    [InlineData("--stall", "soon", "is not a duration")]
    [InlineData("--stall-action", "explode", "is not one of report, kill-and-retry, abort")]
    [InlineData("--workers", "0", "--workers must be 1 or more")]
    [InlineData("--order", "sideways", "--order 'sideways' is not one of declared, random")]
    [InlineData("--seed", "5", "--seed needs --order random")]
    [InlineData("--shard", "2of4", "--shard '2of4' is not a shard")]
    [InlineData("--shard", "0/4", "the leg must be between 1 and 4")]
    [InlineData("--shard", "5/4", "the leg must be between 1 and 4")]
    [InlineData("--shard", "1/0", "the number of legs must be 1 or more")]
    [InlineData("--distribution", "sideways", "--distribution 'sideways' is not one of eager, lazy")]
    public async Task a_bad_supervision_flag_is_refused_before_anything_runs(string flag, string value, string message)
    {
        var refused = await bobcat(flag, value);

        refused.ExitCode.ShouldNotBe(0);
        refused.Output.ShouldContain(message);
        File.Exists(lastRun).ShouldBeFalse();
    }

    /// <summary>
    /// The features each results file in <paramref name="directory"/> holds, as a sorted set.
    /// </summary>
    private static string[] featuresIn(string directory)
        => Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.json")
                .Where(f => !f.EndsWith(".schema.json", StringComparison.Ordinal))
                .SelectMany(f =>
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(f));
                    document.RootElement.GetProperty("run").GetProperty("shard").GetString().ShouldNotBeNull();
                    return document.RootElement.GetProperty("scenarios").EnumerateArray()
                        .Select(s => s.GetProperty("feature").GetString()!).ToList();
                })
                .Distinct()
                .Order(StringComparer.Ordinal)
                .ToArray()
            : [];

    /// <summary>
    /// bobcat#576: two legs of one selection run disjoint classes that between them are all of it,
    /// each says which leg it was (console, report, results file, last-run.json), and <c>--repeat</c>
    /// runs the same leg. With two classes, a third leg has nothing to run, and that passes.
    /// </summary>
    [Fact]
    public async Task two_shards_cover_every_class_once_and_repeat_replays_the_leg()
    {
        // Basics holds two of these scenarios and Fussy one, so a count balance puts Basics on leg 1.
        string[] selection = ["--scenario", "passes", "flaky until second attempt"];
        var results = Path.Combine(Path.GetTempPath(), "bobcat-run-shard", Guid.NewGuid().ToString("N"));
        try
        {
            var first = await bobcat([.. selection, "--shard", "1/2", "--results", Path.Combine(results, "1")]);
            first.ExitCode.ShouldBe(0, first.Output);
            first.Output.ShouldContain("Shard 1/2: 1 of 2 class(es) (2 of 3 test(s)), legs balanced by test count");
            recorded()["arguments"]!["shard"]!.GetValue<string>().ShouldBe("1/2");

            var second = await bobcat([.. selection, "--shard", "2/2", "--results", Path.Combine(results, "2")]);
            second.ExitCode.ShouldBe(0, second.Output);
            second.Output.ShouldContain("Shard 2/2: 1 of 2 class(es) (1 of 3 test(s))");

            featuresIn(Path.Combine(results, "1")).ShouldBe(["Basics"]);
            featuresIn(Path.Combine(results, "2")).ShouldBe(["Fussy"]);

            // The leg recorded last was 2/2; --repeat runs exactly that leg again.
            var again = await bobcat("--repeat", "--results", Path.Combine(results, "again"));
            again.ExitCode.ShouldBe(0, again.Output);
            again.Output.ShouldContain("Shard 2/2:");
            featuresIn(Path.Combine(results, "again")).ShouldBe(["Fussy"]);

            // More legs than classes: the third has nothing to run, which is the split working.
            var third = await bobcat([.. selection, "--shard", "3/3", "--results", Path.Combine(results, "3")]);
            third.ExitCode.ShouldBe(0, third.Output);
            third.Output.ShouldContain("Shard 3/3: 0 of 2 class(es) (0 of 3 test(s))");
            featuresIn(Path.Combine(results, "3")).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(results)) Directory.Delete(results, recursive: true);
        }
    }

    [Theory]
    [InlineData("--failed", "--failed reruns what failed in the last run")]
    [InlineData("--repeat", "--repeat replays the last run's --shard")]
    public async Task shard_is_refused_with_failed_and_repeat(string flag, string message)
    {
        var refused = await bobcat(flag, "--shard", "1/2");

        refused.ExitCode.ShouldNotBe(0);
        refused.Output.ShouldContain(message);
        File.Exists(lastRun).ShouldBeFalse();
    }

    [Fact]
    public async Task a_missing_ledger_balances_by_count_and_is_recorded()
    {
        var ledger = Path.Combine(Path.GetTempPath(), "bobcat-run-ledger", Guid.NewGuid().ToString("N"), "ledger.json");

        var run = await bobcat("--scenario", "also passes", "--ledger", ledger);

        run.ExitCode.ShouldBe(0, run.Output);
        run.Output.ShouldContain("balanced by test count");
        recorded()["arguments"]!["ledger"]!.GetValue<string>().ShouldBe(ledger);
    }

    [Fact]
    public async Task an_unreadable_ledger_is_refused()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bobcat-run-ledger", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var ledger = Path.Combine(directory, "ledger.json");
        await File.WriteAllTextAsync(ledger, "this is not a ledger");
        try
        {
            var run = await bobcat("--scenario", "also passes", "--ledger", ledger);

            run.ExitCode.ShouldNotBe(0);
            run.Output.ShouldContain("could not be read");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task json_is_refused_for_a_supervised_run()
    {
        var refused = await bobcat("--workers", "2", "--json");

        refused.ExitCode.ShouldNotBe(0);
        refused.Error.ShouldContain("--results <dir>");
        File.Exists(lastRun).ShouldBeFalse();
    }

    /// <summary>bobcat#992: the gate's count check for a <c>bobcat run</c> in CI, against a file kept in the repository.</summary>
    [Fact]
    public async Task counts_are_recorded_then_checked_and_a_drop_fails()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bobcat-run-counts", Guid.NewGuid().ToString("N"));
        var counts = Path.Combine(directory, "test-counts.json");
        const string unit = "Bobcat.Supervisor.ProjectedWorker.net10.0";
        try
        {
            // The worker is red on purpose, and its counts are good all the same
            var record = await bobcat("--counts", counts, "--record-counts");
            record.Output.ShouldContain($"Counts recorded: {unit} discovered ");
            var recordedCounts = GateCounts.Read(counts).For(unit).ShouldNotBeNull();

            var same = await bobcat("--counts", counts);
            same.Output.ShouldContain($"Counts passed: {unit} discovered {recordedCounts.Discovered}, skipped {recordedCounts.Skipped}, as recorded.");

            GateCounts.Empty().Record(unit, recordedCounts with { Discovered = recordedCounts.Discovered + 5 }).Save(counts);

            // --repeat checks again, though what it replays is the run before
            var dropped = await bobcat("--repeat");
            dropped.ExitCode.ShouldNotBe(0);
            dropped.Output.ShouldContain($"COUNTS FAILED: {unit} discovered {recordedCounts.Discovered + 5} → {recordedCounts.Discovered} (5 fewer)");

            // One leg judges the whole suite, not its own share of it
            var leg = await bobcat("--counts", counts, "--shard", "1/2");
            leg.Output.ShouldContain($"COUNTS FAILED: {unit} discovered {recordedCounts.Discovered + 5} → {recordedCounts.Discovered} (5 fewer)");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("--feature", "Basics", "--counts is about the whole suite")]
    [InlineData("--trait", "Retry=2", "--counts is about the whole suite")]
    [InlineData("--retries", "1", "There is no count record at")]
    public async Task counts_are_refused_before_anything_runs(string flag, string value, string message)
    {
        var counts = Path.Combine(Path.GetTempPath(), "bobcat-run-counts", Guid.NewGuid().ToString("N"), "test-counts.json");

        var refused = await bobcat("--counts", counts, flag, value);

        refused.ExitCode.ShouldNotBe(0);
        refused.Output.ShouldContain(message);
        File.Exists(lastRun).ShouldBeFalse();
        File.Exists(counts).ShouldBeFalse();
    }

    [Fact]
    public async Task recording_counts_needs_the_file_and_the_whole_suite()
    {
        var refused = await bobcat("--record-counts");

        refused.ExitCode.ShouldNotBe(0);
        refused.Output.ShouldContain("--record-counts needs --counts <file>");

        var leg = await bobcat("--counts", "unused.json", "--record-counts", "--shard", "1/2");
        leg.ExitCode.ShouldNotBe(0);
        leg.Output.ShouldContain("--record-counts can't record from one leg");
    }
}
