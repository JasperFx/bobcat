using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Shouldly;

namespace Bobcat.Console.Tests;

/// <summary>
/// bobcat#871: the address <c>bobcat ui</c> binds has one owner at a time. When a console already
/// listens there (another <c>bobcat ui</c>, or a host composing Bobcat.Ui, which serves every route
/// <c>bobcat ui</c> does), a second <c>bobcat ui</c> has nothing to do: it says so in one line and
/// exits 0, the way <c>run --failed</c> does when nothing failed. Anything else on the port is still
/// a refusal, exit 1. Neither is a stack trace.
/// </summary>
/// <remarks>
/// The real tool, as a process, against listeners on throwaway loopback ports. Nothing here binds
/// 5525, and the tool is never started without <c>--port</c>.
/// </remarks>
public class UiStandsAsideTests
{
    [Fact]
    public async Task a_console_already_on_the_port_makes_bobcat_ui_stand_aside()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var console = builder.Build();
        // What every console answers a publisher's probe with, and all the tool asks of one.
        console.MapGet("/api/ping", () => Results.Json(new { tool = "bobcat", version = "9.9.9" }));
        await console.StartAsync();
        var port = new Uri(console.Urls.Single()).Port;

        var result = await Tool.Run("ui", "--no-browser", "--port", port.ToString());

        result.ExitCode.ShouldBe(0, result.Output + result.Error);
        result.Error.ShouldBeEmpty();

        var lines = Tool.Lines(result.Output);
        lines.Length.ShouldBe(1, result.Output);
        lines[0].ShouldStartWith($"A console is already listening on http://localhost:{port} (bobcat 9.9.9), so this one is standing aside");
        lines[0].ShouldContain("critterstack, which serves every `bobcat ui` route");
        lines[0].ShouldContain("--port <port>");
        lines[0].ShouldContain("BOBCAT_MONITOR_URL");
        lines[0].ShouldNotContain("   at ");
    }

    [Fact]
    public async Task something_else_on_the_port_is_still_a_refusal()
    {
        // Holds the port and hangs up on whoever connects: not a console.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var stopped = new CancellationTokenSource();
        var hangingUp = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync(stopped.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var result = await Tool.Run("ui", "--no-browser", "--port", port.ToString());

            result.ExitCode.ShouldBe(1, result.Output + result.Error);
            result.Output.ShouldNotContain("standing aside");

            var lines = Tool.Lines(result.Error);
            lines.Length.ShouldBe(1, result.Error);
            lines[0].ShouldStartWith($"Could not listen on http://localhost:{port}: ");
            lines[0].ShouldContain("it is not a Bobcat console");
            lines[0].ShouldContain("--port");
            lines[0].ShouldNotContain("   at ");
        }
        finally
        {
            await stopped.CancelAsync();
            await hangingUp;
            listener.Stop();
        }
    }
}
