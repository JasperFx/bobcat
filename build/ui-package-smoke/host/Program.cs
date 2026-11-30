// The Bobcat.Ui package smoke (bobcat#871): compose the console the way a host with endpoints of
// its own does, from the PACKAGE, and check it from the outside.
//
//   dotnet run -p:BobcatUiVersion=<version> -- <run fixture .ndjson> <event model fixture .json>
//
// `./build.sh UiPackageSmoke` packs Bobcat.Ui with its page embedded and runs this against it. The
// in-repository suites reference Bobcat.Ui as a project, so none of them notices a package that
// ships without its page, a dependency the nuspec forgot, or a composition call that only works
// when the console is the whole application. This does.
//
// It listens on an ephemeral loopback port and keeps its data in a temp directory, so it runs
// beside a developer's own console and never touches ~/.bobcat. Exit 0 when every check passes.
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bobcat.Ui;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Hosting;
using Bobcat.Ui.Runs;
using JasperFx.CodeGeneration;
using Wolverine;
using Wolverine.Http;
using Wolverine.SignalR;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: <run fixture .ndjson> <event model fixture .json>");
    return 2;
}

var runFixture = args[0];
var modelFixture = args[1];
var data = Directory.CreateTempSubdirectory("bobcat-ui-package-smoke-").FullName;

var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Configuration["Monitor:DataPath"] = data;

// The composing host's own Wolverine: its assembly is the application assembly, and the console
// joins it. BobcatUiHost.Configure is the standalone host's and is deliberately not called.
builder.Host.UseWolverine(opts =>
{
    opts.ServiceName = "PackageSmoke";
    opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Dynamic;
    opts.IncludeBobcatUi();
});

builder.Services.AddWolverineHttp();
builder.Services.AddBobcatUi(builder.Configuration, idleShutdown: false);

var app = builder.Build();
app.UseBobcatUiActivity();
app.UseBobcatUiSpa();
app.MapWolverineEndpoints(opts => opts.RejectUnparseableQueryValues = true);
app.MapWolverineSignalRHub(BobcatUiHost.HubRoute);

await app.StartAsync();

var url = app.Urls.First();
var failures = 0;
using var http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(60) };

Console.WriteLine($"== Bobcat.Ui {typeof(ConsoleComposition).Assembly.GetName().Version} composed on {url} (data: {data})");

try
{
    // --- The page: embedded in the package's assembly, every asset it names served, deep links too.
    var home = await http.GetAsync("/");
    var shell = await home.Content.ReadAsStringAsync();
    check("/ serves the built SPA from the package",
        home.StatusCode == HttpStatusCode.OK
        && home.Content.Headers.ContentType?.MediaType == "text/html"
        && shell.Contains("<div id=\"app\"")
        && !shell.Contains("/src/main.ts"),
        $"{(int)home.StatusCode} {home.Content.Headers.ContentType}: was the package packed with EmbedFrontend=true?");

    var assets = Regex.Matches(shell, "(?:src|href)=\"(/[^\"/][^\"]*)\"").Select(m => m.Groups[1].Value).Distinct().ToArray();
    check("the SPA shell names its assets", assets.Length > 0, "no local asset in the shell");
    foreach (var asset in assets)
    {
        var served = await http.GetAsync(asset);
        check($"asset {asset}", served.StatusCode == HttpStatusCode.OK, $"answered {(int)served.StatusCode}");
    }

    foreach (var route in new[] { "/runs", "/event-model" })
    {
        var deep = await http.GetStringAsync(route);
        check($"deep link {route} serves the SPA", deep.Contains("<div id=\"app\""), "not the SPA shell");
    }

    // --- The publisher wire, found by Wolverine in an assembly that is not the application's.
    var ping = JsonDocument.Parse(await http.GetStringAsync("/api/ping")).RootElement;
    check("/api/ping answers as a console", ping.GetProperty("tool").GetString() == "bobcat", ping.GetRawText());

    var found = await ConsoleProbe.Find(url);
    check("ConsoleProbe recognises this host as a console", found is { Tool: "bobcat" }, "not found: `bobcat ui` would not stand aside for it");

    var runs = JsonDocument.Parse(await http.GetStringAsync("/api/runs")).RootElement;
    check("GET /api/runs is an empty JSON array", runs.ValueKind == JsonValueKind.Array && runs.GetArrayLength() == 0, runs.GetRawText());

    var events = File.ReadLines(runFixture).Where(line => line.Length > 0).ToArray();
    var runId = JsonDocument.Parse(events[0]).RootElement.GetProperty("runId").GetString();
    var ingested = await http.PostAsync("/api/ingest", json($"{{\"events\":[{string.Join(',', events)}]}}"));
    check("POST /api/ingest accepts a recorded run", ingested.StatusCode == HttpStatusCode.Accepted, $"answered {(int)ingested.StatusCode}");

    runs = JsonDocument.Parse(await http.GetStringAsync("/api/runs")).RootElement;
    check("the ingested run is in GET /api/runs",
        runs.EnumerateArray().Any(run => run.GetProperty("runId").GetString() == runId), $"no {runId}");

    // --- The Event Model: nothing, one source's half, then a second source's, served merged.
    var none = await http.GetAsync("/api/event-model");
    check("GET /api/event-model is 404 before anything is pushed", none.StatusCode == HttpStatusCode.NotFound, $"answered {(int)none.StatusCode}");

    var pushed = await http.PutAsync("/api/event-model", json(File.ReadAllText(modelFixture)));
    check("PUT /api/event-model stores a descriptor", pushed.StatusCode == HttpStatusCode.NoContent, $"answered {(int)pushed.StatusCode}");

    var model = JsonDocument.Parse(await http.GetStringAsync("/api/event-model")).RootElement;
    check("GET /api/event-model serves it back", model.GetProperty("name").GetString() == "Wallets" && sliceNames(model).Contains("CreditWallet"), model.GetRawText());

    const string specHalf = """{ "name": "Wallets", "slices": [ { "name": "DebitWallet", "pattern": "Command" } ] }""";
    var second = await http.PutAsync("/api/event-model/package-smoke-specs", json(specHalf));
    check("PUT /api/event-model/{source} stores a second source's half", second.StatusCode == HttpStatusCode.NoContent, $"answered {(int)second.StatusCode}");

    model = JsonDocument.Parse(await http.GetStringAsync("/api/event-model")).RootElement;
    var merged = sliceNames(model);
    check("GET /api/event-model merges the halves", merged.Contains("CreditWallet") && merged.Contains("DebitWallet"), string.Join(", ", merged));

    var bad = await http.PutAsync("/api/event-model", json("not a descriptor"));
    check("a body that is not a descriptor is refused", bad.StatusCode == HttpStatusCode.BadRequest, $"answered {(int)bad.StatusCode}");

    // --- The live relay: the hub is mapped where the page looks for it.
    var negotiate = await http.PostAsync($"{BobcatUiHost.HubRoute}/negotiate?negotiateVersion=1", null);
    check($"the SignalR hub answers at {BobcatUiHost.HubRoute}", negotiate.StatusCode == HttpStatusCode.OK, $"answered {(int)negotiate.StatusCode}");

    // --- The host's own layer: an endpoint in THIS assembly, reading the console's stores.
    var layered = JsonDocument.Parse(await http.GetStringAsync("/host/layered")).RootElement;
    check("the host's own endpoint reads the console's stores",
        layered.GetProperty("runs").GetInt32() == 1 && layered.GetProperty("model").GetString() == "Wallets", layered.GetRawText());
}
catch (Exception e)
{
    failures++;
    Console.Error.WriteLine($"FAIL the smoke threw: {e}");
}
finally
{
    await app.StopAsync();
    await app.DisposeAsync();
    try { Directory.Delete(data, recursive: true); } catch (IOException) { }
}

Console.WriteLine(failures == 0 ? "== Bobcat.Ui package smoke passed" : $"== Bobcat.Ui package smoke FAILED ({failures})");
return failures == 0 ? 0 : 1;

void check(string what, bool passed, string otherwise)
{
    if (passed)
    {
        Console.WriteLine($"ok   {what}");
        return;
    }

    failures++;
    Console.Error.WriteLine($"FAIL {what}: {otherwise}");
}

static StringContent json(string body) => new(body, Encoding.UTF8, "application/json");

static string[] sliceNames(JsonElement model)
    => model.GetProperty("slices").EnumerateArray().Select(slice => slice.GetProperty("name").GetString()!).ToArray();

/// <summary>What a composing host layers above the console: its own endpoint over the console's stores.</summary>
public static class LayeredEndpoint
{
    [WolverineGet("/host/layered")]
    public static object Layered(MonitorRunRegistry registry, EventModelStore store)
        => new { runs = registry.All().Count(), model = store.Name };
}
