using Bobcat.Ledger;
using Bobcat.Monitoring;
using Bobcat.Rendering;
using Bobcat.Runtime;
using Bobcat.Supervisor;
using JasperFx.CommandLine;
using Spectre.Console;

namespace Bobcat.Console.Specs;

public class SoakInput : SpecTargetInput
{
    [Description("Soak the specifications that failed or errored in this project's last `bobcat run`")]
    [FlagAlias("failed", true)]
    public bool FailedFlag { get; set; }

    [Description("How many times to run each specification; 100 by default")]
    [FlagAlias("times", true)]
    public int TimesFlag { get; set; } = 100;

    [Description("Share the repetitions between N worker processes; 1 (serial) by default. Specifications then run against copies of themselves")]
    public int WorkersFlag { get; set; } = 1;

    [Description("Start a new process for every repetition, instead of repeating in one")]
    [FlagAlias("fresh", true)]
    public bool FreshFlag { get; set; }

    [Description("Start no further repetition after this long (90s, 10m, 1h)")]
    [FlagAlias("for", true)]
    public string? ForFlag { get; set; }

    [Description("Stop repeating a specification once it has failed this many times")]
    [FlagAlias("stop-after", true)]
    public int? StopAfterFlag { get; set; }

    [Description("Count a specification in flight longer than this as a failure and kill its worker (90s, 5m, 1h); 5m by default")]
    [FlagAlias("stall", true)]
    public string? StallFlag { get; set; }

    [Description("Print the report as JSON on standard output; everything else goes to standard error")]
    public bool JsonFlag { get; set; }

    [Description("Also write the JSON report to this file")]
    public string? OutFlag { get; set; }

    [Description("Interleaved: run each repetition among 20 of the suite's other tests (see --neighbours), whose verdicts are not counted")]
    [FlagAlias("interleaved", true)]
    public bool InterleavedFlag { get; set; }

    [Description("Interleaved: how many of the suite's other tests to run in every repetition; implies --interleaved")]
    [FlagAlias("neighbours", true)]
    public int? NeighboursFlag { get; set; }

    [Description("Interleaved: the seed the neighbours are drawn from, to replay a soak's; the report prints the one it used")]
    [FlagAlias("seed", true)]
    public int? SeedFlag { get; set; }

    [Description("Record each specification's soak in this test ledger file, created if missing; `bobcat flakiness` reads it")]
    [FlagAlias("ledger", true)]
    public string? LedgerFlag { get; set; }

    [Description("Where the suite's soak captures go (`SoakCaptures.Register`); beside the ledger by default, else obj/bobcat/soak-captures")]
    [FlagAlias("captures", true)]
    public string? CapturesFlag { get; set; }

    /// <summary>
    /// Where this soak's captures go (bobcat#1029): <c>--captures</c>, else <c>{ledger}.captures/{soak}</c> beside
    /// the ledger, so they travel with it, else under the project's <c>obj/bobcat</c>. Made only when written to.
    /// </summary>
    internal string CaptureDirectory(string projectDirectory, string soakId)
    {
        if (CapturesFlag is { Length: > 0 } captures) return Path.Combine(Path.GetFullPath(captures), soakId);

        if (LedgerFlag is { Length: > 0 } ledger)
        {
            var path = Path.GetFullPath(ledger);
            return Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".captures", soakId);
        }

        return Path.Combine(projectDirectory, "obj", "bobcat", "soak-captures", soakId);
    }

    internal void RouteConsole()
    {
        if (JsonFlag) routeConsoleToStandardError();
    }

    /// <summary>The flag that is wrong, in a sentence; null when none is.</summary>
    internal string? Refusal(out TimeSpan? budget, out TimeSpan stall)
    {
        budget = null;
        stall = Supervision.DefaultStall;

        if (TimesFlag < 1) return "--times must be 1 or more.";
        if (WorkersFlag < 1) return "--workers must be 1 or more.";
        if (StopAfterFlag is < 1) return "--stop-after must be 1 or more.";
        if (NeighboursFlag is < 1) return "--neighbours must be 1 or more.";
        if (SeedFlag is not null && Neighbours is null) return "--seed draws the neighbours of an interleaved soak; add --interleaved or --neighbours.";

        if (ForFlag is not null)
        {
            if (!Supervision.TryParseDuration(ForFlag, out var limit)) return notADuration("--for", ForFlag);
            budget = limit;
        }

        if (StallFlag is not null && !Supervision.TryParseDuration(StallFlag, out stall))
        {
            return notADuration("--stall", StallFlag);
        }

        var narrowed = FeatureFlag.Any() || ScenarioFlag.Any() || SpecSelectionFlow.CoordinatesOf(this).NarrowsAnything;
        if (FailedFlag && narrowed)
        {
            return "--failed chooses what to soak from the last run; it cannot be combined with --feature, --scenario, "
                   + "--slice, --chapter, --domain, --pattern, --rule or --trait.";
        }

        // A bare `bobcat soak` would be the whole suite a hundred times over, which nobody types on purpose.
        return FailedFlag || narrowed
            ? null
            : "Say what to soak: --failed, --feature, --scenario, --slice, --chapter, --domain, --pattern, --rule or --trait.";
    }

    /// <summary>The neighbours an interleaved soak asks for; null when it is not interleaved.</summary>
    internal int? Neighbours => NeighboursFlag ?? (InterleavedFlag ? DefaultNeighbours : null);

    /// <summary>What <c>--interleaved</c> asks for without <c>--neighbours</c>.</summary>
    internal const int DefaultNeighbours = 20;

    private static string notADuration(string flag, string value)
        => $"{flag} '{value}' is not a duration; write it as 90s, 5m, 1h, 500ms or 00:05:00.";
}

/// <summary>
/// <c>bobcat soak</c> — run chosen specifications many times with retries off and say how often each
/// fails, how, and how sure that figure is (bobcat#984, <see cref="Soak"/>).
/// </summary>
/// <remarks>
/// It leaves <c>obj/bobcat/last-run.json</c> alone, so <c>--failed</c> means the same thing before and
/// after it, and publishes no run to a console: a hundred repetitions would be a hundred run cards. What it
/// found goes to every console as one soak record per specification instead (<c>POST /api/soaks</c>, bobcat#1029).
/// With <c>--ledger</c> it writes one soak record per specification to a test ledger, a record kind
/// of its own that no duration, trend or hint is read from.
/// </remarks>
[Description("Run chosen specifications many times and report how often each one fails", Name = "soak")]
public class SoakCommand : JasperFxAsyncCommand<SoakInput>
{
    public SoakCommand()
    {
        Usage("Soak the spec project found from the current directory").NoArguments();
        Usage("Soak a spec project").Arguments(x => x.Project);
    }

    public override async Task<bool> Execute(SoakInput input)
    {
        input.RouteConsole();

        if (input.Refusal(out var budget, out var stall) is { } refusal)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(refusal)}[/]");
            return false;
        }

        var project = await input.ProjectAsync();

        IReadOnlyList<string>? failed = null;
        if (input.FailedFlag)
        {
            if (SpecSelectionFlow.LastRunOf(project) is not { } last) return false;

            failed = SpecSelectionFlow.FailedIn(last, project, out var answered);
            if (failed is null) return answered;
        }

        if (!await project.BuildAsync(input.NoBuildFlag)) return false;

        var chosen = failed is null
            ? await SpecSelectionFlow.ChooseAsync(project, input)
            : await SpecSelectionFlow.IdentitiesAsync(project, failed);
        if (chosen is null) return false;

        // Blank is unset to each of these. The host inherits this process's environment, and a results
        // file, a render or a run card per repetition is not what a CI job that sets them meant.
        var factory = new MtpWorkerFactory(project.HostPath, new Dictionary<string, string>
        {
            ["BOBCAT_MONITOR"] = "0",
            [ResultsFile.EnvironmentVariable] = "",
            [ProjectedSpecConsole.EnvironmentVariable] = "0"
        });

        var soakId = Guid.NewGuid().ToString("N");
        var soak = new Soak(factory)
        {
            CaptureDirectory = input.CaptureDirectory(project.Directory, soakId),
            Times = input.TimesFlag,
            MaxParallelWorkers = input.WorkersFlag,
            FreshProcesses = input.FreshFlag,
            TimeBudget = budget,
            StopAfterFailures = input.StopAfterFlag,
            StallThreshold = stall,
            Specifications = SpecSelection.Of(chosen.Identities),
            Neighbours = input.Neighbours,
            Seed = input.SeedFlag,
            Commit = await commitOf(project.Directory)
        };

        // Ctrl+C reports what was learned so far rather than losing an hour of repetitions.
        using var interrupt = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            interrupt.Cancel();
        };
        System.Console.CancelKeyPress += onCancel;

        SoakResults results;
        try
        {
            var name = Markup.Escape(project.Name);
            if (AnsiConsole.Profile.Capabilities.Interactive && !System.Console.IsOutputRedirected)
            {
                results = await AnsiConsole.Status().StartAsync($"Soaking {name}…", context =>
                {
                    soak.Progress = (finished, times) => context.Status($"Soaking {name}: {finished} of {times} repetitions");
                    return soak.Run(interrupt.Token);
                });
            }
            else
            {
                // A log keeps every line, so it gets a line per tenth rather than one per repetition.
                soak.Progress = (finished, times) =>
                {
                    if (finished * 10 / times > (finished - 1) * 10 / times)
                    {
                        AnsiConsole.MarkupLine($"[dim]Soaking {name}: {finished} of {times} repetitions[/]");
                    }
                };
                results = await soak.Run(interrupt.Token);
            }
        }
        finally
        {
            System.Console.CancelKeyPress -= onCancel;
        }

        var json = SoakReport.ToJson(results);
        System.Console.WriteLine(input.JsonFlag ? json : SoakReport.ToText(results));

        if (input.OutFlag is { Length: > 0 } file)
        {
            var path = Path.GetFullPath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, json);
            AnsiConsole.MarkupLine($"[dim]report: {Markup.Escape(path)}[/]");
        }

        var ledgerPath = input.LedgerFlag is { Length: > 0 } ledgerFile ? Path.GetFullPath(ledgerFile) : null;
        var records = SoakLedger.From(results, soakId, ledgerPath is null ? null : Path.GetDirectoryName(ledgerPath));
        if (ledgerPath is not null) recordIn(ledgerPath, records);

        // bobcat#1029: beside each test's retry history on every console, never as runs. An absent console costs nothing.
        await SoakPublisher.PublishAsync(SoakLedger.Publication(results, records, soakId, project.Name, project.Directory));

        return results.ExitCode == 0;
    }

    /// <summary>
    /// The soak's records into the ledger (bobcat#984): their own kind, beside the runs and never among them,
    /// so the durations that balance the lanes are untouched. A ledger that cannot be read is reported and
    /// left alone, rather than overwritten with this soak alone.
    /// </summary>
    private static void recordIn(string path, IReadOnlyList<LedgerSoak> records)
    {
        try
        {
            TestLedger.Load(path).RecordSoaks(records).Save(path);
            AnsiConsole.MarkupLine($"[dim]ledger: {records.Count} soak record(s) in {Markup.Escape(path)}[/]");
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or Bobcat.Engine.BobcatConfigurationException or IOException)
        {
            AnsiConsole.MarkupLine($"[red]The ledger at {Markup.Escape(path)} could not be updated: {Markup.Escape(e.Message)}[/]");
        }
    }

    /// <summary>The short commit the project was built from; null outside a git checkout or without git.</summary>
    private static async Task<string?> commitOf(string directory)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("git", ["-C", directory, "rev-parse", "--short", "HEAD"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var git = System.Diagnostics.Process.Start(start)!;
            var output = await git.StandardOutput.ReadToEndAsync();
            await git.WaitForExitAsync();
            return git.ExitCode == 0 && output.Trim() is { Length: > 0 } commit ? commit : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
