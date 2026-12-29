using System.Net;
using System.Text.Json;
using Bobcat.Ledger;
using Bobcat.Monitoring;
using Shouldly;

namespace Bobcat.Tests.Monitoring;

/// <summary>
/// bobcat#1029: a soak's records go to every console as their own resource, on the publisher's terms: an
/// absent console costs nothing and <c>BOBCAT_MONITOR=0</c> sends nothing.
/// </summary>
[Collection("monitor-kill-switch")]
public class SoakPublisherTests : IDisposable
{
    private readonly string? _killSwitch = Environment.GetEnvironmentVariable(MonitorPublisher.KillSwitchVariable);

    public SoakPublisherTests() => Environment.SetEnvironmentVariable(MonitorPublisher.KillSwitchVariable, null);

    public void Dispose() => Environment.SetEnvironmentVariable(MonitorPublisher.KillSwitchVariable, _killSwitch);

    private sealed class Recording(HttpStatusCode status = HttpStatusCode.Accepted, bool fail = false) : HttpMessageHandler
    {
        public List<(string Url, JsonElement Body)> Posts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (fail) throw new HttpRequestException("connection refused");
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
            lock (Posts) Posts.Add((request.RequestUri!.ToString(), body));
            return new HttpResponseMessage(status);
        }
    }

    private static SoakPublication soak(bool captured = true)
    {
        var record = new LedgerSoak("s1", DateTimeOffset.UnixEpoch, "uid-1", "Ns.Alpha.one", "parallel", 40, 2)
        {
            Workers = 4,
            RangeLow = 0.01,
            RangeHigh = 0.16,
            Causes = [new LedgerSoakCause("System.TimeoutException", "timed out", 2)],
            Captures = captured ? [new LedgerSoakCapture(7, "host", "ledger.captures/s1/one/0007-host", "the capture threw")] : []
        };

        return SoakPublisher.From("s1", record.At, "Bank.Tests", null, "abc", [record], new Dictionary<string, string> { ["uid-1"] = "Alpha/one" });
    }

    [Fact]
    public async Task a_soak_goes_to_every_console_as_camel_case_json()
    {
        var handler = new Recording();

        (await SoakPublisher.PublishAsync(soak(), ["http://one:5525", "http://two:6000/"], handler)).ShouldBe(2);

        handler.Posts.Select(x => x.Url).OrderBy(x => x).ShouldBe(["http://one:5525/api/soaks", "http://two:6000/api/soaks"]);
        var test = handler.Posts[0].Body.GetProperty("tests")[0];
        test.GetProperty("identity").GetString().ShouldBe("Alpha/one");
        test.GetProperty("workers").GetInt32().ShouldBe(4);
        test.GetProperty("captures")[0].GetProperty("error").GetString().ShouldBe("the capture threw");
    }

    [Fact]
    public async Task a_soak_with_no_captures_sends_none()
    {
        var handler = new Recording();
        await SoakPublisher.PublishAsync(soak(captured: false), ["http://one:5525"], handler);

        handler.Posts.ShouldHaveSingleItem().Body.GetProperty("tests")[0].TryGetProperty("captures", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task an_absent_console_or_one_without_the_endpoint_costs_nothing()
    {
        (await SoakPublisher.PublishAsync(soak(), ["http://nowhere:1"], new Recording(fail: true))).ShouldBe(0);
        (await SoakPublisher.PublishAsync(soak(), ["http://stoat:5600"], new Recording(HttpStatusCode.NotFound))).ShouldBe(0);
    }

    [Fact]
    public async Task the_kill_switch_or_an_empty_soak_sends_nothing()
    {
        var handler = new Recording();
        (await SoakPublisher.PublishAsync(soak() with { Tests = [] }, ["http://one:5525"], handler)).ShouldBe(0);

        Environment.SetEnvironmentVariable(MonitorPublisher.KillSwitchVariable, "0");
        (await SoakPublisher.PublishAsync(soak(), ["http://one:5525"], handler)).ShouldBe(0);
        handler.Posts.ShouldBeEmpty();
    }
}
