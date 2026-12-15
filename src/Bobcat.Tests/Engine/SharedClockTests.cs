using System.Collections.Concurrent;
using System.Threading.Channels;
using Alba;
using Bobcat.Engine;
using Bobcat.Runtime;
using JasperFx.CodeGeneration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Wolverine;

namespace Bobcat.Tests.Engine;

/// <summary>
/// bobcat#938: a specification's fixed clock is the time a handler reads through <c>ShareClock()</c>,
/// wherever the host runs it — inline on the specification's own flow, in a request Alba's TestServer
/// runs, on a Wolverine local queue, or in a background service. The last three never see the
/// specification's <c>AsyncLocal</c>, so before #938 they read the real time.
/// </summary>
[Collection(SharedClockCollection.Name)]
public class SharedClockTests(SharedClockHost app) : IClassFixture<SharedClockHost>
{
    private static readonly DateTimeOffset fixedNow = new(2031, 4, 5, 6, 7, 8, TimeSpan.Zero);

    // Fix the clock the way GivenTheDateIs does, and reset it on the same flow at the end: a clock set inside an
    // async test method never flows back to the runner, so a Dispose on the class could not withdraw it
    private static IDisposable fix(DateTimeOffset now)
    {
        BobcatClock.Controllable().SetUtcNow(now);
        return new Resetting();
    }

    private sealed class Resetting : IDisposable
    {
        public void Dispose() => BobcatClock.Reset();
    }

    [Fact]
    public async Task a_handler_invoked_inline_reads_the_fixed_clock()
    {
        // Already worked before #938, on the specification's own flow: pinned so the fix keeps it
        using var clock = fix(fixedNow);

        (await app.Stamp((bus, id) => bus.InvokeAsync(new StampInline(id)))).ShouldBe(fixedNow);
    }

    [Fact]
    public async Task a_request_alba_runs_on_its_test_server_reads_the_fixed_clock()
    {
        using var clock = fix(fixedNow);

        var result = await app.Alba.Scenario(x => x.Get.Url("/now"));

        DateTimeOffset.Parse(result.ReadAsText()).ShouldBe(fixedNow);
    }

    [Fact]
    public async Task a_handler_on_a_wolverine_local_queue_reads_the_fixed_clock()
    {
        using var clock = fix(fixedNow);

        (await app.Stamp((bus, id) => bus.PublishAsync(new StampOnQueue(id)).AsTask())).ShouldBe(fixedNow);
    }

    [Fact]
    public async Task a_background_service_reads_the_fixed_clock()
    {
        using var clock = fix(fixedNow);

        (await app.StampInBackground()).ShouldBe(fixedNow);
    }

    [Fact]
    public async Task the_host_follows_the_clock_as_the_specification_moves_it()
    {
        using var reset = fix(fixedNow);
        var clock = BobcatClock.Controllable();
        (await app.Stamp((bus, id) => bus.PublishAsync(new StampOnQueue(id)).AsTask())).ShouldBe(fixedNow);

        clock.Advance(TimeSpan.FromDays(3));
        (await app.Stamp((bus, id) => bus.PublishAsync(new StampOnQueue(id)).AsTask())).ShouldBe(fixedNow.AddDays(3));
        (await app.StampInBackground()).ShouldBe(fixedNow.AddDays(3));
    }

    [Fact]
    public async Task resetting_the_clock_gives_the_host_back_the_real_time()
    {
        BobcatClock.Controllable().SetUtcNow(fixedNow);
        BobcatClock.Reset();

        var stamped = await app.Stamp((bus, id) => bus.PublishAsync(new StampOnQueue(id)).AsTask());
        (DateTimeOffset.UtcNow - stamped).Duration().ShouldBeLessThan(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task a_scenario_closing_gives_the_host_back_the_real_time()
    {
        using var reset = new Resetting();

        using (ScenarioRecorder.Begin("Shared clock", "fixes the date", null, Guid.NewGuid()))
        {
            BobcatClock.Controllable().SetUtcNow(fixedNow);
            (await app.StampInBackground()).ShouldBe(fixedNow);
        }

        // The flow still holds the clock, but nothing on the host's threads is that scenario's any more
        var stamped = await app.StampInBackground();
        (DateTimeOffset.UtcNow - stamped).Duration().ShouldBeLessThan(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task a_scenario_that_fixed_no_clock_keeps_the_real_time_while_another_has_fixed_one()
    {
        // Another specification, running in parallel on its own flow, fixed the date
        await Task.Run(() => BobcatClock.Controllable().SetUtcNow(fixedNow));

        try
        {
            // This one never touched its clock, so the application it calls inline reads the real time
            using var scenario = ScenarioRecorder.Begin("Shared clock", "fixes nothing", null, Guid.NewGuid());
            var stamped = await app.Stamp((bus, id) => bus.InvokeAsync(new StampInline(id)));
            (DateTimeOffset.UtcNow - stamped).Duration().ShouldBeLessThan(TimeSpan.FromMinutes(1));
        }
        finally
        {
            await Task.Run(() =>
            {
                BobcatClock.Controllable();
                BobcatClock.Reset();
            });
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public class SharedClockCollection
{
    // The clock a specification publishes to the host is process-wide: nothing else may run beside these
    public const string Name = "shared-clock";
}

public record StampInline(Guid Id);

public record StampOnQueue(Guid Id);

/// <summary>Where every handler, endpoint and background service writes the time it read.</summary>
public class Stamps
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<DateTimeOffset>> _stamps = new();

    public Task<DateTimeOffset> For(Guid id) => slot(id).Task;

    public void Record(Guid id, TimeProvider time) => slot(id).TrySetResult(time.GetUtcNow());

    private TaskCompletionSource<DateTimeOffset> slot(Guid id)
        => _stamps.GetOrAdd(id, _ => new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously));
}

public static class StampHandler
{
    public static void Handle(StampInline message, Stamps stamps, TimeProvider time) => stamps.Record(message.Id, time);

    public static void Handle(StampOnQueue message, Stamps stamps, TimeProvider time) => stamps.Record(message.Id, time);
}

/// <summary>A background service started with the host, so it runs on no specification's flow.</summary>
public class StampingService(Stamps stamps, TimeProvider time) : BackgroundService
{
    public Channel<Guid> Requests { get; } = Channel.CreateUnbounded<Guid>();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in Requests.Reader.ReadAllAsync(stoppingToken))
        {
            stamps.Record(id, time);
        }
    }
}

public class SharedClockHost : IAsyncLifetime
{
    public IAlbaHost Alba { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Host.UseWolverine(opts =>
        {
            opts.ApplicationAssembly = typeof(SharedClockHost).Assembly;
            opts.Discovery.DisableConventionalDiscovery().IncludeType(typeof(StampHandler));
            opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Dynamic;

            // The application reads the specification's clock
            opts.Services.ShareClock();
        });

        builder.Services.AddSingleton<Stamps>();
        builder.Services.AddSingleton<StampingService>();
        builder.Services.AddHostedService(s => s.GetRequiredService<StampingService>());

        Alba = await AlbaHost.For(builder, web =>
            web.MapGet("/now", (TimeProvider time) => Results.Text(time.GetUtcNow().ToString("O"))));
    }

    /// <summary>Send a stamping message through <paramref name="send"/> and wait for the time its handler read.</summary>
    public async Task<DateTimeOffset> Stamp(Func<IMessageBus, Guid, Task> send)
    {
        var id = Guid.NewGuid();
        await send(Alba.MessageBus(), id);
        return await Alba.Services.GetRequiredService<Stamps>().For(id).WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>Ask the background service for the time and wait for what it read.</summary>
    public async Task<DateTimeOffset> StampInBackground()
    {
        var id = Guid.NewGuid();
        await Alba.Services.GetRequiredService<StampingService>().Requests.Writer.WriteAsync(id);
        return await Alba.Services.GetRequiredService<Stamps>().For(id).WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async ValueTask DisposeAsync() => await Alba.DisposeAsync();
}
