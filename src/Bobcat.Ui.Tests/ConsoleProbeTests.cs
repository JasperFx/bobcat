using System.Net;
using System.Net.Sockets;
using Bobcat.Ui.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#871: before <c>bobcat ui</c> binds its address it asks whether a console already listens
/// there, so it can stand aside instead of failing on the bind. A console is whatever answers
/// <c>GET /api/ping</c> the way every Bobcat publisher expects; anything else on the port is not
/// one, and the bind is left to fail and say so.
/// </summary>
/// <remarks>Every listener here is on a throwaway loopback port. Nothing touches 5525.</remarks>
public class ConsoleProbeTests
{
    private static async Task<WebApplication> listening(Action<WebApplication> map)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var app = builder.Build();
        map(app);
        await app.StartAsync();
        return app;
    }

    // What `bobcat ui --port N` asks about: the name, not the address the listener happens to hold.
    private static string urlOf(WebApplication app) => $"http://localhost:{new Uri(app.Urls.Single()).Port}";

    private static int freePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task nothing_listening_is_no_console()
    {
        (await ConsoleProbe.Find($"http://localhost:{freePort()}")).ShouldBeNull();
    }

    [Fact]
    public async Task a_listener_that_answers_the_publishers_ping_is_a_console()
    {
        await using var app = await listening(x => x.MapGet("/api/ping", () => new PingResponse("bobcat", "1.2.3")));
        var url = urlOf(app);

        var console = await ConsoleProbe.Find(url);

        console.ShouldBe(new ListeningConsole(url, "bobcat", "1.2.3"));
    }

    [Fact]
    public async Task a_ping_that_names_no_version_is_still_a_console()
    {
        await using var app = await listening(x => x.MapGet("/api/ping", () => Results.Json(new { tool = "critterstack" })));

        var console = await ConsoleProbe.Find(urlOf(app));

        console.ShouldNotBeNull();
        console.Tool.ShouldBe("critterstack");
        console.Version.ShouldBe("");
    }

    [Fact]
    public async Task a_web_server_with_no_ping_is_not_a_console()
    {
        await using var app = await listening(x => x.MapGet("/", () => "some other application"));

        (await ConsoleProbe.Find(urlOf(app))).ShouldBeNull();
    }

    [Theory]
    [InlineData("pong", "text/plain")]
    [InlineData("[\"bobcat\"]", "application/json")]
    [InlineData("{\"status\":\"up\"}", "application/json")]
    [InlineData("{\"tool\":7}", "application/json")]
    public async Task a_ping_that_does_not_name_a_tool_is_not_a_console(string body, string contentType)
    {
        await using var app = await listening(x => x.MapGet("/api/ping", () => Results.Content(body, contentType)));

        (await ConsoleProbe.Find(urlOf(app))).ShouldBeNull();
    }

    [Fact]
    public async Task a_listener_that_does_not_speak_http_is_not_a_console()
    {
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
            (await ConsoleProbe.Find($"http://localhost:{port}")).ShouldBeNull();
        }
        finally
        {
            await stopped.CancelAsync();
            await hangingUp;
            listener.Stop();
        }
    }

    [Fact]
    public async Task an_address_that_is_not_a_url_is_no_console()
    {
        (await ConsoleProbe.Find("not a url")).ShouldBeNull();
    }
}
