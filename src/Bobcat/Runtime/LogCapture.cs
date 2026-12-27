using System.Reflection;
using Bobcat.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bobcat.Runtime;

/// <summary>
/// Opt-in capture of the application's own <see cref="ILogger"/> output into the specification that
/// caused it (bobcat#551), written out when that specification fails.
/// </summary>
/// <remarks>
/// <para>
/// <b>For the test harness, never the application.</b> Like <see cref="ClockSharing.ShareClock"/> it is a
/// call on the services, which is the one thing every way of bootstrapping a host lets a test
/// configure: Alba, <c>WebApplicationFactory</c>, a plain <c>IHostBuilder</c>.
/// </para>
/// <para>
/// <b>A line goes to a specification only on evidence.</b> Specifications run in parallel, and most of an
/// application logs where the scenario's <c>AsyncLocal</c> does not flow, so a line is placed by, in
/// order: the trace it was logged in (each specification runs in a trace of its own, which HTTP
/// and messaging carry), then the scenario's own context. A line with neither is reported apart
/// when only one specification was open, and otherwise only counted. A log on the wrong
/// specification is worse than no log.
/// </para>
/// </remarks>
public static class LogCapture
{
    /// <summary>
    /// Capture this host's logs. Call it on the host's services from the test harness, before the
    /// first specification opens.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="preserveTestServerContext">
    /// Turn on <c>TestServer.PreserveExecutionContext</c> when the host runs on ASP.NET Core's
    /// <c>TestServer</c>, as it does under Alba and <c>WebApplicationFactory</c>. By default
    /// <c>TestServer</c> cuts a request off from the test that made it, so what an endpoint logs for a
    /// plain <c>CreateClient()</c> can't be traced; Alba sends the trace along itself. Pass false if the application must not see the test's own <c>AsyncLocal</c> values.
    /// </param>
    public static IServiceCollection CaptureLogs(this IServiceCollection services, bool preserveTestServerContext = true)
    {
        // Twice would write every line twice
        if (services.Any(x => x.ServiceType == typeof(ILoggerProvider) && x.ImplementationType == typeof(BobcatLoggerProvider)))
            return services;

        SpecTrace.Arm();
        services.AddSingleton<ILoggerProvider, BobcatLoggerProvider>();
        if (preserveTestServerContext) services.AddHostedService<TestServerContext>();
        return services;
    }

    /// <summary>
    /// Sets the flag once the server exists. By reflection, because core references no ASP.NET Core:
    /// a host without a <c>TestServer</c> is left alone.
    /// </summary>
    private sealed class TestServerContext(IServiceProvider services) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                var server = Type.GetType(
                    "Microsoft.AspNetCore.Hosting.Server.IServer, Microsoft.AspNetCore.Hosting.Server.Abstractions");

                if (server is not null && services.GetService(server) is { } instance)
                {
                    instance.GetType()
                        .GetProperty("PreserveExecutionContext", BindingFlags.Public | BindingFlags.Instance)
                        ?.SetValue(instance, true);
                }
            }
            catch
            {
                // Lines from its requests are then counted as untraced; the host still starts.
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>
/// The logger provider <see cref="LogCapture.CaptureLogs"/> registers. Public so a harness can filter it
/// on its own: <c>logging.AddFilter&lt;BobcatLoggerProvider&gt;("Microsoft", LogLevel.Warning)</c>.
/// </summary>
public sealed class BobcatLoggerProvider : ILoggerProvider
{
    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class Logger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && SpecTrace.AnyOpen;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;

            try
            {
                AppLogs.Write(new AppLogLine(DateTimeOffset.UtcNow, logLevel, category, formatter(state, exception), exception));
            }
            catch
            {
                // Never the cause of a red test, nor of a failed request.
            }
        }
    }
}
