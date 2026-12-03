using System.Net.Http.Json;
using Bobcat.Ui.Hosting;
using JasperFx.CodeGeneration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Wolverine;
using Wolverine.Http;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#906: the board says who ran a run. A run carries its agent session's id, which means
/// nothing to a reader; a composing host (critterstack) knows the session's title and where its own
/// page for it is, and supplies both through <see cref="BobcatUiOptions.DescribeSession"/>. Bobcat
/// knows neither, so with no hook the page shows the id.
/// </summary>
public class SessionLinkTests
{
    private static readonly IServiceProvider noServices = new ServiceCollection().BuildServiceProvider();

    private static Task<SessionLinkAnswer> describe(string session, DescribeRunSession? hook)
        => SessionLinkEndpoints.Describe(session, new BobcatUiOptions { DescribeSession = hook }, noServices, null, CancellationToken.None);

    [Fact]
    public async Task with_no_hook_the_answer_is_the_id_alone()
    {
        (await describe("abc-123", null)).ShouldBe(new SessionLinkAnswer("abc-123", null, null));
    }

    [Fact]
    public async Task a_hook_names_the_session_and_links_to_the_hosts_page()
    {
        var answer = await describe("abc-123", (session, _, _) => ValueTask.FromResult<RunSessionLink?>(
            new RunSessionLink($"Fix the gate ({session})", $"/agents/{session}")));

        answer.ShouldBe(new SessionLinkAnswer("abc-123", "Fix the gate (abc-123)", "/agents/abc-123"));
    }

    [Fact]
    public async Task a_hook_that_throws_or_has_nothing_to_say_reads_as_no_hook()
    {
        (await describe("abc-123", (_, _, _) => throw new InvalidOperationException("store is down")))
            .ShouldBe(new SessionLinkAnswer("abc-123", null, null));

        (await describe("abc-123", (_, _, _) => ValueTask.FromResult<RunSessionLink?>(null)))
            .ShouldBe(new SessionLinkAnswer("abc-123", null, null));

        (await describe("abc-123", (_, _, _) => ValueTask.FromResult<RunSessionLink?>(new RunSessionLink("  "))))
            .ShouldBe(new SessionLinkAnswer("abc-123", null, null));
    }

    [Theory]
    [InlineData("/agents/abc", "/agents/abc")]
    [InlineData("https://example.test/agents/abc", "https://example.test/agents/abc")]
    [InlineData("http://localhost:5525/agents/abc", "http://localhost:5525/agents/abc")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("//elsewhere.test/agents", null)]
    [InlineData("agents/abc", null)]
    [InlineData("", null)]
    public void only_a_link_the_page_can_follow_safely_is_kept(string url, string? kept)
    {
        SessionLinkEndpoints.SafeUrl(url).ShouldBe(kept);
    }

    [Fact]
    public async Task a_composing_host_supplies_the_hook_on_AddBobcatUi_and_the_page_reads_it_over_http()
    {
        var data = Directory.CreateTempSubdirectory("bobcat-ui-session-links-").FullName;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Configuration["Monitor:DataPath"] = data;
        builder.Host.UseWolverine(opts =>
        {
            opts.ApplicationAssembly = typeof(SessionLinkTests).Assembly;
            opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Dynamic;
            opts.IncludeBobcatUi();
        });
        builder.Services.AddWolverineHttp();
        builder.Services.AddSingleton(new SessionTitles { ["abc-123"] = "Fix the gate" });

        // #region describe-session
        builder.Services.AddBobcatUi(builder.Configuration, idleShutdown: false, options =>
        {
            // The host's own store says what the session is called and where its page is.
            options.DescribeSession = (session, services, _) =>
            {
                var titles = services.GetRequiredService<SessionTitles>();
                return ValueTask.FromResult<RunSessionLink?>(
                    titles.TryGetValue(session, out var title) ? new RunSessionLink(title, $"/agents/{session}") : null);
            };
        });
        // #endregion

        var app = builder.Build();
        app.MapWolverineEndpoints();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

            (await http.GetFromJsonAsync<SessionLinkAnswer>("/api/session-links/abc-123"))
                .ShouldBe(new SessionLinkAnswer("abc-123", "Fix the gate", "/agents/abc-123"));
            (await http.GetFromJsonAsync<SessionLinkAnswer>("/api/session-links/unknown"))
                .ShouldBe(new SessionLinkAnswer("unknown", null, null));
        }
        finally
        {
            await app.DisposeAsync();
            Directory.Delete(data, recursive: true);
        }
    }

    public sealed class SessionTitles : Dictionary<string, string>;
}
