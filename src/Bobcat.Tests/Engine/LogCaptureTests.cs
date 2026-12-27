using System.Diagnostics;
using System.Threading.Channels;
using Alba;
using Bobcat.Engine;
using Bobcat.Rendering;
using Bobcat.Runtime;
using Bobcat.Tests.Reporting;
using JasperFx.CodeGeneration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Wolverine;

namespace Bobcat.Tests.Engine;

/// <summary>
/// bobcat#551: the application's own logs on the specification that caused them, and never on another.
/// In the serial collection, because which specifications are open is the thing under test.
/// </summary>
[Collection(ReportVisibilityCollection.Name)]
public class LogCaptureTests : IClassFixture<LogCaptureHost>, IDisposable
{
    private readonly LogCaptureHost _app;
    private readonly List<ScenarioRecorder.Recording> _opened = [];

    public LogCaptureTests(LogCaptureHost app)
    {
        _app = app;

        // Tests elsewhere begin a scenario and never close it. One still open would be "several", and whether
        // any ran first depends on the order. Nothing runs beside this collection, so none is in use.
        foreach (var abandoned in SpecTrace.Open) SpecTrace.Closed(abandoned);
    }

    // The Dispose of a class is not on the test's flow, so nothing here can clear a test's own context
    public void Dispose()
    {
        foreach (var recording in _opened) recording.Dispose();
    }

    private ScenarioRecorder.Recording begin(string scenario = "a spec")
    {
        var recording = ScenarioRecorder.Begin("Log capture", scenario, null, Guid.NewGuid());
        _opened.Add(recording);
        return recording;
    }

    /// <summary>Another specification open at the same time, on a flow of its own as a parallel test is.</summary>
    private ScenarioRecorder.Recording beginAlongside(string scenario)
    {
        ScenarioRecorder.Recording? recording = null;
        using (ExecutionContext.SuppressFlow())
        {
            var thread = new Thread(() => recording = begin(scenario));
            thread.Start();
            thread.Join();
        }

        return recording!;
    }

    private static SpecRender failed(ScenarioRecorder.Recording recording)
    {
        recording.Failure = new Exception("the spec failed");
        recording.Dispose();
        return SpecRender.FromRecording(recording);
    }

    private static string everything(SpecRender spec)
        => string.Join("\n", spec.Steps.SelectMany(x => x.Logs).Concat(spec.Reports.SelectMany(TextGrid.Render)));

    [Fact]
    public async Task an_endpoint_under_alba_logs_onto_the_step_that_called_it()
    {
        var recording = begin();
        var other = beginAlongside("another spec");

        using (ScenarioRecorder.Step("When", "the order is placed"))
            await _app.Alba.Scenario(x => x.Get.Url("/order/one"));

        var spec = failed(recording);

        spec.Steps[0].Logs.ShouldContain("info Shop.Orders: placed one");
        everything(failed(other)).ShouldNotContain("placed one");
    }

    [Fact]
    public async Task a_plain_test_server_client_is_traced_too()
    {
        // What WebApplicationFactory hands out. Alba sends the trace along itself; this client sends nothing,
        // so it is TestServer's own setting that carries the specification into the request
        var recording = begin();
        var other = beginAlongside("another spec");

        using (ScenarioRecorder.Step("When", "the order is placed"))
        using (var client = _app.Alba.Server.CreateClient())
            await client.GetAsync("/order/two", TestContext.Current.CancellationToken);

        failed(recording).Steps[0].Logs.ShouldContain("info Shop.Orders: placed two");
        everything(failed(other)).ShouldNotContain("placed two");
    }

    [Fact]
    public async Task a_wolverine_handler_on_a_local_queue_is_traced()
    {
        var recording = begin();
        var other = beginAlongside("another spec");

        using (ScenarioRecorder.Step("When", "the message is published"))
        {
            var id = Guid.NewGuid();
            await _app.Alba.MessageBus().PublishAsync(new LogIt(id));
            await _app.Handled(id);
        }

        failed(recording).Steps[0].Logs.ShouldContain(x => x.StartsWith("warn Shop.Handler: handled"));
        everything(failed(other)).ShouldNotContain("Shop.Handler");
    }

    [Fact]
    public async Task real_http_is_traced_by_the_header_alone()
    {
        // Kestrel: the request runs on no context of the specification's, only its trace arrives
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Services.CaptureLogs();
        await using var web = builder.Build();
        web.MapGet("/", (ILoggerFactory logs) => logs.CreateLogger("Shop.Kestrel").LogInformation("over the wire"));
        await web.StartAsync(TestContext.Current.CancellationToken);

        var recording = begin();
        var other = beginAlongside("another spec");
        using (ScenarioRecorder.Step("When", "the page is read"))
        using (var http = new HttpClient())
            await http.GetAsync(web.Urls.First(), TestContext.Current.CancellationToken);

        failed(recording).Steps[0].Logs.ShouldContain("info Shop.Kestrel: over the wire");
        everything(failed(other)).ShouldNotContain("over the wire");
    }

    [Fact]
    public async Task an_untraced_line_is_reported_apart_when_one_spec_is_open()
    {
        var recording = begin();
        using (ScenarioRecorder.Step("When", "the worker is asked"))
            await _app.WorkInBackground("sweeping");

        var spec = failed(recording);

        spec.Steps[0].Logs.ShouldBeEmpty();
        var report = spec.Reports.ShouldHaveSingleItem();
        report.Title.ShouldBe("Application log while this specification ran (not traced to it)");
        everything(spec).ShouldContain("Shop.Worker");
        everything(spec).ShouldContain("sweeping");
    }

    [Fact]
    public async Task an_untraced_line_is_only_counted_when_several_specs_are_open()
    {
        var recording = begin();
        var other = beginAlongside("another spec");

        await _app.WorkInBackground("sweeping");
        await _app.WorkInBackground("sweeping");

        foreach (var spec in new[] { failed(recording), failed(other) })
        {
            everything(spec).ShouldNotContain("sweeping");
            everything(spec).ShouldContain("2 more line(s) were logged while other specifications were open too");
            everything(spec).ShouldContain("https://bobcat.jasperfx.net/app-logs#not-placed");
        }
    }

    [Fact]
    public void a_traced_line_outside_any_step_is_a_report()
    {
        var recording = begin();
        _app.Logger("Shop.Orders").LogError(new InvalidOperationException("no stock"), "could not\nplace it");

        var spec = failed(recording);

        spec.Reports.ShouldHaveSingleItem().Title.ShouldBe("Application log, outside any step");
        everything(spec).ShouldContain("could not place it ---> InvalidOperationException: no stock");
    }

    [Fact]
    public void an_exception_brings_its_stack_onto_the_step()
    {
        var recording = begin();
        using (ScenarioRecorder.Step("When", "it breaks"))
        {
            try { throw new InvalidOperationException("no stock"); }
            catch (Exception e) { _app.Logger("Shop.Orders").LogError(e, "could not place it"); }
        }

        var line = failed(recording).Steps[0].Logs.ShouldHaveSingleItem();
        line.ShouldStartWith("fail Shop.Orders: could not place it\nSystem.InvalidOperationException: no stock");
        line.ShouldContain(nameof(an_exception_brings_its_stack_onto_the_step));
    }

    [Fact]
    public void a_passing_spec_shows_nothing()
    {
        ScenarioReportVisibility.Reset();
        var recording = begin();
        _app.Logger("Shop.Orders").LogInformation("outside");
        using (ScenarioRecorder.Step("When", "it works")) _app.Logger("Shop.Orders").LogInformation("inside");
        recording.Dispose();

        everything(SpecRender.FromRecording(recording)).ShouldBeEmpty();
    }

    [Fact]
    public void a_closed_spec_gets_no_more_lines()
    {
        var recording = begin();
        recording.Dispose();

        _app.Logger("Shop.Orders").LogInformation("late");

        recording.Reports.ShouldBeEmpty();
    }

    [Fact]
    public void the_apps_lines_never_push_out_the_specs_own_and_errors_outlast_information()
    {
        var recording = begin();
        using (ScenarioRecorder.Step("When", "the app is chatty"))
        {
            for (var i = 0; i < StepLog.MaxLines * 2; i++) _app.Logger("Shop.Chatty").LogInformation("line {I}", i);
            SpecLog.Write("what the spec says");
            _app.Logger("Shop.Chatty").LogError("the one that matters");
        }

        var step = failed(recording).Steps[0];

        step.Logs.ShouldContain("what the spec says");
        step.Logs.ShouldContain("fail Shop.Chatty: the one that matters");
        step.Logs.Count.ShouldBe(StepLog.MaxLines + 1);
        step.SuppressedLogs.ShouldBe(StepLog.MaxLines + 1);
    }

    [Fact]
    public void each_spec_has_a_trace_of_its_own_and_puts_back_the_one_before()
    {
        using var session = new Activity("the runner's session").Start();

        var first = begin();
        var firstTrace = Activity.Current!.TraceId;
        // An OpenTelemetry application that follows its parent's decision must go on recording
        Activity.Current.Recorded.ShouldBeTrue();
        first.Dispose();
        Activity.Current.ShouldBe(session);

        var second = begin();
        Activity.Current!.TraceId.ShouldNotBe(firstTrace);
        Activity.Current.TraceId.ShouldNotBe(session.TraceId);
        second.Dispose();
    }

    [Fact]
    public void no_span_is_started_for_work_outside_a_spec()
    {
        using var source = new ActivitySource("Shop");
        source.StartActivity("nothing listens").ShouldBeNull();

        using var recording = begin();
        using var span = source.StartActivity("inside a spec");
        span.ShouldNotBeNull().Recorded.ShouldBeTrue();
    }

    [Fact]
    public void the_test_server_setting_can_be_left_alone()
    {
        _app.Alba.Server.PreserveExecutionContext.ShouldBeTrue();

        using var plain = new HostBuilder()
            .ConfigureWebHost(web => web.UseTestServer().Configure(_ => { }))
            // A second call adds nothing
            .ConfigureServices(services => services.CaptureLogs(preserveTestServerContext: false).CaptureLogs())
            .Start();

        plain.GetTestServer().PreserveExecutionContext.ShouldBeFalse();
        plain.Services.GetServices<ILoggerProvider>().OfType<BobcatLoggerProvider>().Count().ShouldBe(1);
    }
}

public record LogIt(Guid Id);

public class LogItHandler
{
    public static void Handle(LogIt message, ILoggerFactory logs, LogCaptureHost.Signals signals)
    {
        logs.CreateLogger("Shop.Handler").LogWarning("handled {Id}", message.Id);
        signals.Handled(message.Id).TrySetResult();
    }
}

public class LogCaptureHost : IAsyncLifetime
{
    public IAlbaHost Alba { get; private set; } = null!;

    public ILogger Logger(string category) => Alba.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);

    public Task Handled(Guid id) => Alba.Services.GetRequiredService<Signals>().Handled(id).Task.WaitAsync(TimeSpan.FromSeconds(10));

    public async Task WorkInBackground(string text)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Alba.Services.GetRequiredService<Worker>().Work.Writer.WriteAsync((text, done));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async ValueTask InitializeAsync()
    {
        // The application's own bootstrapping, which knows nothing of Bobcat
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.AddFilter((category, _) => category!.StartsWith("Shop."));
        builder.Services.AddSingleton<Signals>();
        builder.Services.AddSingleton<Worker>();
        builder.Services.AddHostedService(s => s.GetRequiredService<Worker>());
        builder.Host.UseWolverine(opts =>
        {
            opts.ApplicationAssembly = typeof(LogCaptureHost).Assembly;
            opts.Discovery.DisableConventionalDiscovery().IncludeType(typeof(LogItHandler));
            opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Dynamic;
        });

        // The harness's half
        builder.Services.CaptureLogs();

        Alba = await AlbaHost.For(builder, web => web.MapGet("/order/{id}", (string id, ILoggerFactory logs) =>
        {
            logs.CreateLogger("Shop.Orders").LogInformation("placed {Id}", id);
            return Results.Ok();
        }));
    }

    public async ValueTask DisposeAsync() => await Alba.DisposeAsync();

    public class Signals
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource> _handled = new();

        public TaskCompletionSource Handled(Guid id)
            => _handled.GetOrAdd(id, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    public class Worker(ILoggerFactory logs) : BackgroundService
    {
        public Channel<(string Text, TaskCompletionSource Done)> Work { get; } = Channel.CreateUnbounded<(string, TaskCompletionSource)>();

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var (text, done) in Work.Reader.ReadAllAsync(stoppingToken))
            {
                logs.CreateLogger("Shop.Worker").LogInformation("{Text}", text);
                done.TrySetResult();
            }
        }
    }
}
