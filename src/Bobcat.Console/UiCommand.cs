using Microsoft.Extensions.DependencyInjection;
using Bobcat.Ui;
using Bobcat.Ui.Hosting;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bobcat.Console;

public class UiInput
{
    [Description("Port to listen on; defaults to 5525, the address every Bobcat publisher probes")]
    [FlagAlias("port", 'p')]
    public int PortFlag { get; set; } = BobcatUiHost.DefaultPort;

    [Description("Do not open a browser")]
    public bool NoBrowserFlag { get; set; }

    [Description("Force the page's theme in every browser: light, dark or system. Wins over the pick a browser remembers; the header's switch still changes it for one tab")]
    public string? ThemeFlag { get; set; }

    [Description("Stop after a stretch with nothing connected and nothing publishing (Monitor:IdleMinutes, default two hours). For a console nobody is watching")]
    public bool IdleShutdownFlag { get; set; }

    [Description("A spec project (.csproj, its directory, or a built .dll) whose specifications the Specifications tab shows, read from its build with nothing run; repeatable. The spec projects under the current directory by default")]
    [FlagAlias("specs", true)]
    public IEnumerable<string> SpecsFlag { get; set; } = [];
}

/// <summary>
/// bobcat#524 — <c>bobcat ui</c>: the run board and the Event Model canvas, served until Ctrl+C.
/// </summary>
/// <remarks>
/// <para>
/// Off unless somebody runs it. Every publisher probes 5525 once at startup and skips publishing,
/// for the whole run, when nothing answers — so a console that is not running costs a test run one
/// failed HTTP call and nothing else.
/// </para>
/// <para>
/// What it keeps while it runs is what the console always kept: one NDJSON archive per run and
/// one Event Model document per source, under <c>~/.bobcat/monitor/runs</c>
/// (<c>BOBCAT_MONITOR_DATA</c> moves it). A restarted console replays them.
/// </para>
/// </remarks>
[Description("Open the Bobcat UI: live test runs and the Event Model, in the browser", Name = "ui")]
public class UiCommand : JasperFxAsyncCommand<UiInput>
{
    public UiCommand()
    {
        Usage("Serve the Bobcat UI on 5525 and open it in the browser");
    }

    public override async Task<bool> Execute(UiInput input)
    {
        var url = BobcatUiHost.UrlFor(input.PortFlag);

        // bobcat#899: refused by name before anything starts, rather than serving the remembered theme.
        string? theme;
        try
        {
            theme = UiTheme.Parse(input.ThemeFlag);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new InvalidUsageException(
                $"--theme '{input.ThemeFlag}' is not a theme; use light, dark or system.");
        }

        // bobcat#871: the address has one owner at a time, and when that owner is already a console
        // there is nothing for this one to do. Asked before anything is built, so standing aside is
        // one line and exit 0 rather than a failed bind.
        if (await ConsoleProbe.Find(url) is { } console)
        {
            System.Console.WriteLine(StandingAsideFor(console));

            // That console serves its own theme; the page's query forces one in any browser.
            if (theme is not null)
            {
                System.Console.WriteLine($"--theme applies to a console this command starts; for {theme} on that one, open {BobcatUiHost.HomePageFor(console.Url)}?theme={theme}");
            }

            return true;
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            // The tool's own directory: there is no appsettings to find, and the current directory
            // is wherever the person happened to be.
            ContentRootPath = AppContext.BaseDirectory
        });

        builder.WebHost.UseUrls(url);

        // A terminal is the UI's log: the address and the stop key, then only what goes wrong.
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        BobcatUiHost.Configure(builder, idleShutdown: input.IdleShutdownFlag);

        // bobcat#967: the Specifications tab, from each spec project's build
        var specs = input.SpecsFlag.ToList();
        builder.Services.AddSingleton<Bobcat.Ui.Specifications.ISpecificationSource>(
            new Specs.SpecProjectSpecifications(specs.Count > 0 ? specs : [Environment.CurrentDirectory]));

        await using var app = BobcatUiHost.Map(builder.Build(), theme);

        try
        {
            await app.StartAsync();
        }
        catch (IOException e)
        {
            // What holds the port did not answer as a console (ConsoleProbe above), or took the port
            // in the moment between the question and the bind.
            System.Console.Error.WriteLine(
                $"Could not listen on {url}: {e.Message}. Something else holds the port, and it is not a Bobcat console. " +
                "Stop it, or pass --port.");
            return false;
        }

        System.Console.WriteLine($"Bobcat UI on {url} — the run board at {BobcatUiHost.HomePageFor(url)}, the Event Model at {BobcatUiHost.EventModelPageFor(url)}");
        System.Console.WriteLine("Ctrl+C to stop.");

        if (!input.NoBrowserFlag && !Browser.Open(BobcatUiHost.HomePageFor(url)))
        {
            System.Console.WriteLine($"Could not open a browser; go to {BobcatUiHost.HomePageFor(url)}");
        }

        await app.WaitForShutdownAsync();
        return true;
    }

    /// <summary>
    /// The one line <c>bobcat ui</c> prints when a console already listens on its address.
    /// </summary>
    public static string StandingAsideFor(ListeningConsole console)
    {
        var version = console.Version.Length == 0 ? "" : $" {console.Version}";
        return $"A console is already listening on {console.Url} ({console.Tool}{version}), so this one is standing aside: " +
               $"runs and the Event Model published there are at {BobcatUiHost.HomePageFor(console.Url)}. " +
               "It may be another `bobcat ui` or critterstack, which serves every `bobcat ui` route. " +
               "For a second console, pass --port <port> and name it in BOBCAT_MONITOR_URL.";
    }
}
