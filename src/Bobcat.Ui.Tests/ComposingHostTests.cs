using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Hosting;
using Bobcat.Ui.Runners;
using Bobcat.Ui.Runs;
using JasperFx.CodeGeneration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Wolverine;
using Wolverine.Http;
using Wolverine.SignalR;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#871: Bobcat.Ui is a package another ASP.NET Core host composes. That host has a Wolverine
/// application of its own, so it does not call <see cref="BobcatUiHost.Configure"/>; it calls
/// <see cref="ConsoleComposition.IncludeBobcatUi"/>, <see cref="ConsoleComposition.AddBobcatUi"/>
/// and the pipeline pieces itself. This composes exactly that, with THIS assembly as the
/// application, and pins the surface it used.
/// </summary>
/// <remarks>
/// The packed package gets the same treatment from the outside in <c>./build.sh UiPackageSmoke</c>
/// (build/ui-package-smoke/host). This is the half that runs in every test run.
/// </remarks>
public class ComposingHostTests
{
    private static async Task<(WebApplication App, string DataPath)> composed()
    {
        var data = Directory.CreateTempSubdirectory("bobcat-ui-composing-host-").FullName;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Configuration["Monitor:DataPath"] = data;

        // #region composing-host
        builder.Host.UseWolverine(opts =>
        {
            // The composing host is the application; the console is a guest in it.
            opts.ApplicationAssembly = typeof(ComposingHostTests).Assembly;
            opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Dynamic;

            // The console's endpoints and handlers, and its SignalR relay to the page.
            opts.IncludeBobcatUi();
        });

        builder.Services.AddWolverineHttp();

        // The runs, the Event Model store and the rest of the console's services. The idle
        // ceiling stops the whole application, so a host that does other work leaves it off.
        builder.Services.AddBobcatUi(builder.Configuration, idleShutdown: false);

        var app = builder.Build();
        app.UseBobcatUiActivity();

        // Bobcat's own page, at the root. Leave this out when the host serves a page of its own.
        app.UseBobcatUiSpa();

        app.MapWolverineEndpoints(opts => opts.RejectUnparseableQueryValues = true);
        app.MapWolverineSignalRHub(BobcatUiHost.HubRoute);
        // #endregion

        await app.StartAsync();
        return (app, data);
    }

    [Fact]
    public async Task a_host_with_its_own_wolverine_application_serves_the_console_beside_its_own_endpoints()
    {
        var (app, data) = await composed();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

            // The console's routes, in an assembly Wolverine would not have looked at.
            (await http.GetFromJsonAsync<PingResponse>("/api/ping"))!.Tool.ShouldBe("bobcat");
            (await http.GetFromJsonAsync<object[]>("/api/runs"))!.ShouldBeEmpty();

            const string model = """{ "name": "Wallets", "slices": [ { "name": "CreditWallet", "pattern": "Command" } ] }""";
            var pushed = await http.PutAsync("/api/event-model", new StringContent(model, Encoding.UTF8, "application/json"));
            pushed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await http.GetStringAsync("/api/event-model")).ShouldContain("CreditWallet");

            // bobcat#878: a half comes out of the model over the console's own route, as it went in.
            const string specs = """{ "name": "Wallets", "slices": [ { "name": "WalletBalance", "pattern": "View" } ] }""";
            (await http.PutAsync("/api/event-model/Wallets-Tests", new StringContent(specs, Encoding.UTF8, "application/json")))
                .StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await http.GetStringAsync("/api/event-model")).ShouldContain("WalletBalance");
            (await http.DeleteAsync("/api/event-model/Wallets-Tests?name=Wallets")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await http.GetStringAsync("/api/event-model")).ShouldNotContain("WalletBalance");
            (await http.DeleteAsync("/api/event-model/Wallets-Tests")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            // bobcat#878: what the publisher's run_finished and scenario events carry reaches /api/runs.
            var runId = Guid.NewGuid();
            var at = DateTimeOffset.UtcNow;
            var batch = JsonSerializer.Serialize(new
            {
                events = new Bobcat.Monitoring.MonitorEvent[]
                {
                    new Bobcat.Monitoring.RunStarted(runId, "Calc", "/repo", "main", "in-process", at, 1),
                    new Bobcat.Monitoring.ScenarioStarted(runId, "Calc/adds (a: 1)", "Calc", "adds (a: 1)", 1, at, ParentSpecId: "Calc/adds"),
                    new Bobcat.Monitoring.ScenarioFinished(runId, "Calc/adds (a: 1)", "AcceptanceFailing", 1, 3, "not yet",
                        ParentSpecId: "Calc/adds", Lifecycle: "Acceptance"),
                    new Bobcat.Monitoring.RunFinished(runId, 0, 0, 0, 0, 0, at, AcceptanceFailing: 1, DroppedEvents: 2)
                }
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            (await http.PostAsync("/api/ingest", new StringContent(batch, Encoding.UTF8, "application/json")))
                .StatusCode.ShouldBe(HttpStatusCode.Accepted);

            using var detail = JsonDocument.Parse(await http.GetStringAsync($"/api/runs/{runId}"));
            detail.RootElement.GetProperty("run").GetProperty("acceptanceFailing").GetInt32().ShouldBe(1);
            detail.RootElement.GetProperty("run").GetProperty("droppedEvents").GetInt32().ShouldBe(2);
            var scenario = detail.RootElement.GetProperty("scenarios")[0];
            scenario.GetProperty("parentSpecId").GetString().ShouldBe("Calc/adds");
            scenario.GetProperty("lifecycle").GetString().ShouldBe("Acceptance");

            // bobcat#881: the agent session a run_started carries narrows the run lists over HTTP.
            var sessionRun = Guid.NewGuid();
            var sessionBatch = JsonSerializer.Serialize(new
            {
                events = new Bobcat.Monitoring.MonitorEvent[]
                {
                    new Bobcat.Monitoring.RunStarted(sessionRun, "Calc", "/repo", "main", "in-process", at.AddSeconds(1), 0,
                        Session: "agent-881")
                }
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            (await http.PostAsync("/api/ingest", new StringContent(sessionBatch, Encoding.UTF8, "application/json")))
                .StatusCode.ShouldBe(HttpStatusCode.Accepted);

            using (var all = JsonDocument.Parse(await http.GetStringAsync("/api/runs")))
            {
                all.RootElement.GetArrayLength().ShouldBe(2);
            }

            using (var bySession = JsonDocument.Parse(await http.GetStringAsync("/api/runs?session=agent-881")))
            {
                var only = bySession.RootElement.EnumerateArray().ShouldHaveSingleItem();
                only.GetProperty("runId").GetGuid().ShouldBe(sessionRun);
                only.GetProperty("session").GetString().ShouldBe("agent-881");
            }

            using (var byTagAndSession = JsonDocument.Parse(await http.GetStringAsync("/api/runs?session=agent-881&tag=none")))
            {
                byTagAndSession.RootElement.GetArrayLength().ShouldBe(0);
            }

            using (var agentRuns = JsonDocument.Parse(await http.GetStringAsync("/api/agent/runs?session=agent-881")))
            {
                agentRuns.RootElement.EnumerateArray().ShouldHaveSingleItem().GetProperty("session").GetString().ShouldBe("agent-881");
            }

            using (var agentAll = JsonDocument.Parse(await http.GetStringAsync("/api/agent/runs")))
            {
                agentAll.RootElement.GetArrayLength().ShouldBe(2);
            }

            // The relay is mapped where the page looks for it.
            var negotiate = await http.PostAsync($"{BobcatUiHost.HubRoute}/negotiate?negotiateVersion=1", null);
            negotiate.StatusCode.ShouldBe(HttpStatusCode.OK);

            // The host's own endpoint, over the console's stores.
            (await http.GetStringAsync("/composing-host/model")).ShouldBe("Wallets");

            // And this is what `bobcat ui` asks before it binds: such a host is a console.
            (await ConsoleProbe.Find(app.Urls.Single())).ShouldNotBeNull();
        }
        finally
        {
            await app.DisposeAsync();
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public async Task a_composing_host_can_resolve_the_stores_it_layers_on()
    {
        var (app, data) = await composed();
        try
        {
            app.Services.GetRequiredService<MonitorRunRegistry>().DataPath.ShouldBe(data);
            app.Services.GetRequiredService<EventModelStore>().ShouldNotBeNull();
            app.Services.GetRequiredService<RunnerRegistry>().ShouldNotBeNull();
            app.Services.GetRequiredService<Builds.BuildStatusRegistry>().ShouldNotBeNull();
            app.Services.GetRequiredService<Repositories.IRepositoryIdentity>().ShouldNotBeNull();
            app.Services.GetRequiredService<SignalRBatchAccumulator>().ShouldNotBeNull();
            app.Services.GetRequiredService<ConsoleActivity>().ShouldNotBeNull();

            // idleShutdown: false, so the console can never stop the host it is a guest in.
            app.Services.GetServices<IHostedService>().ShouldNotContain(x => x is IdleShutdownService);
        }
        finally
        {
            await app.DisposeAsync();
            Directory.Delete(data, recursive: true);
        }
    }

    /// <summary>
    /// bobcat#911: a composing host settles finished runs after 30 seconds unless it says otherwise, as
    /// <c>bobcat ui</c> does; zero or less still never settles.
    /// </summary>
    [Theory]
    [InlineData(null, 30.0)]
    [InlineData("12", 12.0)]
    [InlineData("0", 0.0)]
    [InlineData("-1", -1.0)]
    public void a_composing_host_settles_finished_runs_by_default(string? configured, double seconds)
    {
        Environment.GetEnvironmentVariable(MonitorRunRegistry.SettleSecondsVariable).ShouldBeNull(
            "this test reads the default, which the variable would override");

        var data = Directory.CreateTempSubdirectory("bobcat-ui-settle-default-").FullName;
        try
        {
            var settings = new Dictionary<string, string?> { ["Monitor:DataPath"] = data };
            if (configured != null) settings["Monitor:SettleSeconds"] = configured;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

            var services = new ServiceCollection();
            services.AddBobcatUi(configuration, idleShutdown: false);
            var registry = services.BuildServiceProvider().GetRequiredService<MonitorRunRegistry>();

            registry.SettleAfter.ShouldBe(TimeSpan.FromSeconds(seconds));
            registry.SettlingEnabled.ShouldBe(seconds > 0);
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    /// <summary>
    /// The members a composing host is written against. A signature here that no longer exists is a
    /// break for a host in another repository, which nothing else in this build would notice;
    /// adding to the surface never fails this.
    /// </summary>
    [Fact]
    public void the_composition_surface_another_host_is_written_against_is_still_there()
    {
        string[] expected =
        [
            // Composition
            "Bobcat.Ui.ConsoleComposition: static Wolverine.WolverineOptions IncludeBobcatUi(Wolverine.WolverineOptions)",
            "Bobcat.Ui.ConsoleComposition: static Microsoft.Extensions.DependencyInjection.IServiceCollection AddBobcatUi(Microsoft.Extensions.DependencyInjection.IServiceCollection, Microsoft.Extensions.Configuration.IConfiguration, System.Boolean)",
            "Bobcat.Ui.ConsoleComposition: static Microsoft.Extensions.DependencyInjection.IServiceCollection AddBobcatUi(Microsoft.Extensions.DependencyInjection.IServiceCollection, Microsoft.Extensions.Configuration.IConfiguration, System.Boolean, System.Action<Bobcat.Ui.BobcatUiOptions>)",
            "Bobcat.Ui.ConsoleComposition: static Microsoft.AspNetCore.Builder.WebApplication UseBobcatUiActivity(Microsoft.AspNetCore.Builder.WebApplication)",

            // Who ran a run (bobcat#906): the host names an agent session and links to its page
            "Bobcat.Ui.BobcatUiOptions: Bobcat.Ui.DescribeRunSession DescribeSession { get; }",
            "Bobcat.Ui.RunSessionLink: System.String Label { get; }",
            "Bobcat.Ui.RunSessionLink: System.String Url { get; }",
            "Bobcat.Ui.Hosting.EmbeddedSpa: static Microsoft.AspNetCore.Builder.IApplicationBuilder UseBobcatUiSpa(Microsoft.AspNetCore.Builder.IApplicationBuilder)",
            "Bobcat.Ui.BobcatUiHost: static Microsoft.AspNetCore.Builder.WebApplicationBuilder Configure(Microsoft.AspNetCore.Builder.WebApplicationBuilder, System.Boolean)",
            "Bobcat.Ui.BobcatUiHost: static Microsoft.AspNetCore.Builder.WebApplication Map(Microsoft.AspNetCore.Builder.WebApplication)",
            "Bobcat.Ui.BobcatUiHost: const System.Int32 DefaultPort",
            "Bobcat.Ui.BobcatUiHost: const System.String HubRoute",
            "Bobcat.Ui.Hosting.ConsoleProbe: static System.Threading.Tasks.Task<Bobcat.Ui.Hosting.ListeningConsole> Find(System.String, System.Threading.CancellationToken)",

            // The runs
            "Bobcat.Ui.Runs.MonitorRunRegistry: System.String DataPath { get; }",
            "Bobcat.Ui.Runs.MonitorRunRegistry: System.Void Record(System.Collections.Generic.IReadOnlyList<Bobcat.Ui.Contracts.MonitorEvent>)",
            "Bobcat.Ui.Runs.MonitorRunRegistry: System.Collections.Generic.IReadOnlyList<Bobcat.Ui.Runs.RunProjection> All()",
            "Bobcat.Ui.Runs.MonitorRunRegistry: Bobcat.Ui.Runs.RunProjection Find(System.Guid)",
            "Bobcat.Ui.Runs.MonitorRunRegistry: System.Byte[] ReadArchive(System.Guid)",

            // The Event Model and its source halves
            "Bobcat.Ui.EventModel.EventModelStore: const System.String DefaultSource",
            "Bobcat.Ui.EventModel.EventModelStore: System.String Name { get; }",
            "Bobcat.Ui.EventModel.EventModelStore: System.String Read()",
            "Bobcat.Ui.EventModel.EventModelStore: System.String Read(System.String)",
            "Bobcat.Ui.EventModel.EventModelStore: System.Collections.Generic.IReadOnlyList<Bobcat.Ui.EventModel.EventModelSummary> Models()",
            "Bobcat.Ui.EventModel.EventModelStore: System.String TryStore(System.String, System.String, Bobcat.Ui.EventModel.EventModelPushOrigin)",
            "Bobcat.Ui.EventModel.EventModelStore: System.Boolean Remove(System.String, System.String)",
            "Bobcat.Ui.EventModel.EventModelSummary: System.Int32 Slices { get; }",
            "Bobcat.Ui.EventModel.EventModelSourceSummary: System.Int32 Slices { get; }",

            // The run projection's facts a host reads (bobcat#878)
            "Bobcat.Ui.Runs.RunProjection: System.Nullable<System.Int32> AcceptanceFailing { get; }",
            "Bobcat.Ui.Runs.RunProjection: System.Nullable<System.Int32> DroppedEvents { get; }",
            "Bobcat.Ui.Runs.ScenarioProjection: System.String ParentSpecId { get; }",
            "Bobcat.Ui.Runs.ScenarioProjection: System.String Lifecycle { get; }",

            // Settled runs (bobcat#886, #911): the outcomes on every run, the detail read, and the live-only scenarios
            "Bobcat.Ui.Runs.RunProjection: Bobcat.Ui.Runs.RunOutcomes Outcomes { get; }",
            "Bobcat.Ui.Runs.RunProjection: System.Boolean HasDetail { get; }",
            "Bobcat.Ui.Runs.RunProjection: System.Int32 ScenarioCount { get; }",
            "Bobcat.Ui.Runs.RunProjection: System.Collections.Generic.IReadOnlyCollection<Bobcat.Ui.Runs.ScenarioProjection> ResidentScenarios { get; }",
            "Bobcat.Ui.Runs.MonitorRunRegistry: System.Threading.Tasks.Task<Bobcat.Ui.Runs.RunDetailRead<T>> ReadDetailAsync(System.Guid, System.Func<Bobcat.Ui.Runs.RunProjection, T>, System.Threading.CancellationToken)",
            "Bobcat.Ui.Runs.MonitorRunRegistry: const System.String SettleSecondsVariable",
            "Bobcat.Ui.Runs.RunDetailRead`1: Bobcat.Ui.Runs.RunDetailState State { get; }",
            "Bobcat.Ui.Runs.RunDetailRead`1: T Value { get; }",
            "Bobcat.Ui.Runs.RunDetailRead`1: System.String Problem { get; }",
            "Bobcat.Ui.Runs.RunOutcomes: Bobcat.Ui.Runs.RunCounts Counts { get; }",
            "Bobcat.Ui.Runs.RunOutcomes: System.Collections.Generic.IReadOnlyList<Bobcat.Ui.Runs.ScenarioOutcome> Specifications { get; }",
            "Bobcat.Ui.Runs.RunOutcomes: System.Collections.Generic.IReadOnlyList<Bobcat.Ui.Runs.ScenarioFailure> Failures { get; }",
            "Bobcat.Ui.Runs.RunOutcomes: System.Collections.Generic.IReadOnlyList<Bobcat.Ui.Runs.RetriedScenario> Retried { get; }",
            "Bobcat.Ui.Agent.AgentQueries: static System.Threading.Tasks.Task<System.String> RunStatus(Bobcat.Ui.Runs.MonitorRunRegistry, System.String, System.Threading.CancellationToken)",
            "Bobcat.Ui.Agent.AgentQueries: static System.Threading.Tasks.Task<System.String> FailingTests(Bobcat.Ui.Runs.MonitorRunRegistry, System.String, System.Threading.CancellationToken)",
            "Bobcat.Ui.Agent.AgentQueries: static System.Threading.Tasks.Task<System.String> FailingSpec(Bobcat.Ui.Runs.MonitorRunRegistry, Bobcat.Ui.EventModel.EventModelStore, System.String, System.String, System.Threading.CancellationToken)",
            "Bobcat.Ui.Agent.AgentQueries: static System.Threading.Tasks.Task<System.String> ExportRun(Bobcat.Ui.Runs.MonitorRunRegistry, System.String, System.String, System.Threading.CancellationToken)",

            // The agent session a run was started by (bobcat#389, #881), and the run lists it narrows
            "Bobcat.Ui.Runs.RunProjection: System.String Session { get; }",
            "Bobcat.Ui.Runs.RunProjection: System.String Tag { get; }",
            "Bobcat.Ui.RunEndpoints: static Bobcat.Ui.RunSummary[] All(Bobcat.Ui.Runs.MonitorRunRegistry, System.String)",
            "Bobcat.Ui.RunEndpoints: static Bobcat.Ui.RunSummary[] All(Bobcat.Ui.Runs.MonitorRunRegistry, System.String, System.String)",
            "Bobcat.Ui.Agent.AgentQueries: static System.String ListRuns(Bobcat.Ui.Runs.MonitorRunRegistry)",
            "Bobcat.Ui.Agent.AgentQueries: static System.String ListRuns(Bobcat.Ui.Runs.MonitorRunRegistry, System.String)",

            // The live relay and the idle signal
            "Bobcat.Ui.SignalRBatchAccumulator: System.Void Enqueue(System.Collections.Generic.IEnumerable<Bobcat.Ui.Contracts.MonitorEvent>)",
            "Bobcat.Ui.SignalRBatchAccumulator: System.Void Notify(Wolverine.WebSocketMessage)",
            "Bobcat.Ui.Hosting.ConsoleActivity: System.Void Touch()",
            "Bobcat.Ui.Repositories.IRepositoryIdentity: System.String SlugFor(System.String)"
        ];

        var actual = typeof(ConsoleComposition).Assembly.GetExportedTypes().SelectMany(signaturesOf).ToHashSet();

        expected.Where(signature => !actual.Contains(signature)).ShouldBeEmpty(
            "these are what a host composing the Bobcat.Ui package calls; changing one breaks that host");
    }

    private static IEnumerable<string> signaturesOf(Type type)
    {
        const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var method in type.GetMethods(declared).Where(m => !m.IsSpecialName))
        {
            var parameters = string.Join(", ", method.GetParameters().Select(p => nameOf(p.ParameterType)));
            yield return $"{type.FullName}: {(method.IsStatic ? "static " : "")}{nameOf(method.ReturnType)} {method.Name}({parameters})";
        }

        foreach (var property in type.GetProperties(declared))
        {
            yield return $"{type.FullName}: {nameOf(property.PropertyType)} {property.Name} {{ get; }}";
        }

        foreach (var field in type.GetFields(declared).Where(f => f.IsLiteral))
        {
            yield return $"{type.FullName}: const {nameOf(field.FieldType)} {field.Name}";
        }
    }

    private static string nameOf(Type type)
    {
        if (type.IsArray) return nameOf(type.GetElementType()!) + "[]";
        if (!type.IsGenericType) return type.FullName ?? type.Name;

        var arguments = string.Join(", ", type.GetGenericArguments().Select(nameOf));
        var definition = type.GetGenericTypeDefinition().FullName!;
        return $"{definition[..definition.IndexOf('`')]}<{arguments}>";
    }
}

/// <summary>What a composing host layers above the console: an endpoint of its own over the console's stores.</summary>
public static class ComposingHostEndpoint
{
    [WolverineGet("/composing-host/model")]
    public static string Model(EventModelStore store) => store.Name ?? "";
}
