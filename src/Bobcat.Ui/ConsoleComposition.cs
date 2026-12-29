using Microsoft.Extensions.DependencyInjection.Extensions;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Hosting;
using Bobcat.Ui.Runners;
using Bobcat.Ui.Runs;
using Wolverine;
using Wolverine.SignalR;

namespace Bobcat.Ui;

/// <summary>
/// Everything the run console needs registered, in one place, and the three calls a host makes to
/// compose it: <see cref="IncludeBobcatUi"/> inside its own <c>UseWolverine</c>,
/// <see cref="AddBobcatUi"/> on its services, and <see cref="UseBobcatUiActivity"/> first in its
/// pipeline.
/// </summary>
/// <remarks>
/// <para>
/// Two hosts compose it. <see cref="BobcatUiHost"/> is the standalone one, <c>bobcat ui</c>, where
/// this assembly is the whole application. The other is a host with endpoints and handlers of its
/// own that serves the console beside them (bobcat#871); it does not call
/// <see cref="BobcatUiHost.Configure"/>, because <c>UseWolverine</c> is called once per host and
/// that one is the composing host's:
/// </para>
/// <code>
/// builder.Host.UseWolverine(opts =>
/// {
///     opts.IncludeBobcatUi();          // the console's endpoints and handlers, and its SignalR relay
/// });
/// builder.Services.AddWolverineHttp();
/// builder.Services.AddBobcatUi(builder.Configuration, idleShutdown: false);
///
/// var app = builder.Build();
/// app.UseBobcatUiActivity();
/// app.UseBobcatUiSpa();                // only if the host serves Bobcat's own page
/// app.MapWolverineEndpoints(opts => opts.RejectUnparseableQueryValues = true);
/// app.MapWolverineSignalRHub(BobcatUiHost.HubRoute);
/// </code>
/// <para>
/// ⚠️ <see cref="IdleShutdownService"/> is registered only when asked for. See <see cref="AddBobcatUi"/>.
/// </para>
/// </remarks>
public static class ConsoleComposition
{
    /// <summary>
    /// The Wolverine half of the console, for a host that calls <c>UseWolverine</c> itself: this
    /// assembly's HTTP endpoints and runner-wire handlers join discovery, SignalR is turned on, and
    /// everything implementing <see cref="WebSocketMessage"/> is published to it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without it the host starts cleanly and every console route answers 404: Wolverine scans the
    /// application assembly, which is the composing host's, and nothing was looking at this one.
    /// </para>
    /// <para>
    /// Call it once, and do not repeat its publish rule: a host with web socket messages of its
    /// own implements <see cref="WebSocketMessage"/> on them and they ride the same rule. On
    /// <c>TypeLoadMode.Dynamic</c> the console's endpoints and handlers are compiled at run time
    /// (the package brings WolverineFx.RuntimeCompilation for that); a host on
    /// <c>TypeLoadMode.Static</c> has to pre-generate them along with its own.
    /// </para>
    /// </remarks>
    public static WolverineOptions IncludeBobcatUi(this WolverineOptions options)
    {
        options.Discovery.IncludeAssembly(typeof(ConsoleComposition).Assembly);
        return options.RelayBobcatUiToSignalR();
    }

    // What IncludeBobcatUi and the standalone host share. Apart from the discovery line because
    // there this assembly is the application assembly, which Wolverine scans already.
    internal static WolverineOptions RelayBobcatUiToSignalR(this WolverineOptions options)
    {
        options.UseSignalR();

        // Everything a publisher POSTs to /api/ingest is queued into the SignalRBatchAccumulator,
        // whose 100ms flush publishes a single BatchedWebSocketPayload; this rule relays it, and
        // the Event Model change notice, to the browser.
        options.Publish(x =>
        {
            x.MessagesImplementing<WebSocketMessage>();
            x.ToSignalR();
        });

        return options;
    }

    /// <summary>
    /// Registers the run registry, the Event Model store, the SignalR batch accumulator and the
    /// activity counter. Idempotent registration is NOT attempted — call it once.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">Read for the <c>Monitor:*</c> keys.</param>
    /// <param name="idleShutdown">
    /// Whether to arm the idle ceiling. The ceiling exists because a detached console was found
    /// alive 20h52m after its session ended, wedged on a port the next repository's gate wanted
    /// (issue #200). <c>bobcat ui</c> leaves it off — a person started it and stops it — and the
    /// console <c>watch-event-model</c> starts in the background turns it on. A host that does
    /// other work passes false: the ceiling stops the whole application, not the console in it.
    /// </param>
    /// <remarks>
    /// What a composing host can then resolve and layer on: <see cref="MonitorRunRegistry"/> (the
    /// runs, live and archived), <see cref="EventModelStore"/> (the Event Model, one document per
    /// source), <see cref="RunnerRegistry"/>, <see cref="Builds.BuildStatusRegistry"/>,
    /// <see cref="Repositories.IRepositoryIdentity"/>, <see cref="SignalRBatchAccumulator"/> and
    /// <see cref="ConsoleActivity"/>, each a singleton.
    /// </remarks>
    public static IServiceCollection AddBobcatUi(
        this IServiceCollection services, IConfiguration configuration, bool idleShutdown)
        => services.AddBobcatUi(configuration, idleShutdown, _ => { });

    /// <summary>
    /// <see cref="AddBobcatUi(IServiceCollection, IConfiguration, bool)"/>, with the settings a
    /// composing host supplies — today <see cref="BobcatUiOptions.DescribeSession"/>, which names the
    /// agent session that ran a run and links to the host's page for it (bobcat#906).
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">Read for the <c>Monitor:*</c> keys.</param>
    /// <param name="idleShutdown">See the overload without options.</param>
    /// <param name="configure">Sets the host's options.</param>
    public static IServiceCollection AddBobcatUi(
        this IServiceCollection services, IConfiguration configuration, bool idleShutdown, Action<BobcatUiOptions> configure)
    {
        var options = new BobcatUiOptions();
        configure(options);
        services.AddSingleton(options);

        // The console's memory + on-disk NDJSON archive. Singleton so ingestion, exports, and the
        // UI's run list all see one registry; disposal closes the archive writers.
        // Two retention knobs, deliberately separate: RetentionDays bounds the ARCHIVE by age (and
        // is the only setting that ever deletes anything), RetentionRuns bounds the BOARD by count
        // and only ever ejects. See MonitorRunRegistry for why the count is per suite.
        var retentionDays = configuration.GetValue<double?>("Monitor:RetentionDays");

        // The one place a local path becomes a canonical owner/name (stoat#64) — shared by the run
        // registry and the session source, so a run and an agent in the same checkout agree.
        var identity = new Repositories.GitRepositoryIdentity();
        services.AddSingleton<Repositories.IRepositoryIdentity>(identity);

        // Monitor:OrphanSeconds (bobcat#784) is how long a live run may go silent before the board
        // calls it orphaned; zero turns live detection off, as it is in the end-to-end specs.
        var orphanSeconds = configuration.GetValue<double?>("Monitor:OrphanSeconds");

        // Monitor:SettleSeconds (bobcat#886) is how long a finished run stays quiet before only its summary is kept in
        // memory, then BOBCAT_MONITOR_SETTLE_SECONDS, then 30 seconds (bobcat#911, 1.3); zero or less never settles.
        var settleSeconds = configuration.GetValue<double?>("Monitor:SettleSeconds");
        var settleAfter = settleSeconds is { } settle
            ? TimeSpan.FromSeconds(settle)
            : Environment.GetEnvironmentVariable(MonitorRunRegistry.SettleSecondsVariable) is null
                ? MonitorRunRegistry.DefaultSettleAfter
                : (TimeSpan?)null; // the registry reads the variable itself

        services.AddSingleton(new MonitorRunRegistry(
            configuration["Monitor:DataPath"],
            retentionDays is { } days ? TimeSpan.FromDays(days) : null,
            configuration.GetValue<int?>("Monitor:RetentionRuns"),
            identity,
            orphanSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
            settleAfter: settleAfter));

        // The current Event Model descriptor (issue #108) — one document per source beside the run
        // archives, pushed over PUT /api/event-model/{source}, merged on GET.
        services.AddSingleton(sp =>
            new EventModelStore(sp.GetRequiredService<MonitorRunRegistry>().DataPath));
        // Halves test suites pushed from scratch folders under the temp folder are forgotten (bobcat#907).
        services.AddHostedService<TransientEventModelSweep>();

        // One instance wears both hats: the ingestion endpoint's queue and the hosted 100ms flush.
        services.AddSingleton<SignalRBatchAccumulator>();
        services.AddHostedService(sp => sp.GetRequiredService<SignalRBatchAccumulator>());
        services.AddHostedService<ArchiveRetentionService>();
        // Orphans a run whose publisher died while the console was up, and pushes it (bobcat#784).
        services.AddHostedService<OrphanSweepService>();

        // The resident runners and their command queues (stoat#77, back from Stoat with the board):
        // in memory, because a runner re-registers on every start.
        services.AddSingleton(_ => new RunnerRegistry());
        // Pushes the runner list to the browser on every change (bobcat#784): the endpoints read it
        // to publish on a commanded run's start, and as a hosted service it follows the registry.
        services.AddSingleton<RunnerNotices>();
        services.AddHostedService(sp => sp.GetRequiredService<RunnerNotices>());
        services.AddSingleton<Builds.BuildStatusRegistry>();
        // bobcat#1029: what soaks found, beside each test's retry history and never among its runs
        services.AddSingleton<Soaks.SoakRegistry>();

        // bobcat#967: the Specifications tab reads what a host supplies; none, and the tab says so
        services.TryAddSingleton<Specifications.ISpecificationSource, Specifications.NoSpecificationSource>();

        services.AddSingleton<ConsoleActivity>();
        if (idleShutdown) services.AddHostedService<IdleShutdownService>();

        return services;
    }

    /// <summary>
    /// Counts every in-flight request for the activity signal. First in the pipeline, so the SPA,
    /// <c>/api/ingest</c>, the SignalR hub and the MCP surface all count. A WebSocket is one
    /// request that never completes, which is how an open dashboard keeps the ceiling from
    /// starting. With the ceiling disarmed nothing reads the counter, and the middleware is two
    /// interlocked increments per request — kept rather than made conditional so the standalone
    /// tool and the folded host run the identical pipeline.
    /// </summary>
    public static WebApplication UseBobcatUiActivity(this WebApplication app)
    {
        var activity = app.Services.GetRequiredService<ConsoleActivity>();
        app.Use(async (context, next) =>
        {
            activity.Began();
            try
            {
                await next(context);
            }
            finally
            {
                activity.Ended();
            }
        });

        return app;
    }
}
