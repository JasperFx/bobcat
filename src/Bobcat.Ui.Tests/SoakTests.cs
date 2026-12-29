using System.Text.Json;
using Bobcat.Ledger;
using Bobcat.Monitoring;
using Bobcat.Ui.Runs;
using Bobcat.Ui.Soaks;
using Microsoft.AspNetCore.Http;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#1029: a soak's records reach the console as their own resource and stand beside each test's retry
/// history. The receiver's records are a copy of the publisher's, so the round trip pins them together.
/// </summary>
public class SoakTests
{
    private static readonly JsonSerializerOptions web = new(JsonSerializerDefaults.Web);

    private static SoakPublication publication(string soakId, int second, int failed = 3)
    {
        var record = new LedgerSoak(soakId, DateTimeOffset.UnixEpoch.AddSeconds(second), "uid-1", "Ns.Alpha.one", "serial", 100, failed)
        {
            RangeLow = 0.01,
            RangeHigh = 0.08,
            Causes = failed == 0 ? [] : [new LedgerSoakCause("System.TimeoutException", "timed out after {n}s", failed)],
            Captures = failed == 0 ? [] : [new LedgerSoakCapture(4, "suite", "ledger.captures/s/one/0004-suite")]
        };

        return SoakPublisher.From(soakId, record.At, "Bank.Tests", null, "abc123", [record],
            new Dictionary<string, string> { ["uid-1"] = "Alpha/one" });
    }

    private static SoakPublished received(SoakPublication sent)
        => JsonSerializer.Deserialize<SoakPublished>(JsonSerializer.Serialize(sent, web), web)!;

    [Fact]
    public void the_publishers_soak_reads_as_the_receivers()
    {
        var read = received(publication("s1", 1));

        SoakPublication.Route.ShouldBe("/api/soaks");
        read.SoakId.ShouldBe("s1");
        read.Suite.ShouldBe("Bank.Tests");
        read.Commit.ShouldBe("abc123");

        var test = read.Tests.ShouldHaveSingleItem();
        (test.Key, test.DisplayName, test.Identity, test.Mode, test.Runs, test.Failed).ShouldBe(("Ns.Alpha.one", "Ns.Alpha.one", "Alpha/one", "serial", 100, 3));
        (test.RangeLow, test.RangeHigh).ShouldBe((0.01, 0.08));
        test.Causes.ShouldHaveSingleItem().ShouldBe(new SoakedCause("System.TimeoutException", "timed out after {n}s", 3));
        test.Captures.ShouldNotBeNull().ShouldHaveSingleItem().ShouldBe(new SoakedCapture(4, "suite", "ledger.captures/s/one/0004-suite"));
    }

    /// <summary>Every field the publisher sends has a twin here, as the monitor events' mirror test asks of those.</summary>
    [Theory]
    [InlineData(typeof(SoakPublication), typeof(SoakPublished))]
    [InlineData(typeof(SoakPublicationTest), typeof(SoakedTest))]
    [InlineData(typeof(SoakPublicationCause), typeof(SoakedCause))]
    [InlineData(typeof(SoakPublicationCapture), typeof(SoakedCapture))]
    public void the_receiver_has_every_field_the_publisher_sends(Type sent, Type read)
    {
        var have = read.GetProperties().Select(p => p.Name).ToHashSet();
        sent.GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract" && !have.Contains(n)).ShouldBeEmpty();
    }

    [Fact]
    public void a_soak_without_an_id_is_refused_and_a_second_post_of_one_replaces_it()
    {
        var soaks = new SoakRegistry();

        (SoakEndpoints.Report(received(publication("", 1)), soaks) as IStatusCodeHttpResult)!.StatusCode.ShouldBe(400);
        (SoakEndpoints.Report(received(publication("s1", 1)), soaks) as IStatusCodeHttpResult)!.StatusCode.ShouldBe(202);
        SoakEndpoints.Report(received(publication("s1", 1, failed: 0)), soaks);
        SoakEndpoints.Report(received(publication("s2", 5)), soaks);

        soaks.All().Select(s => s.SoakId).ShouldBe(["s2", "s1"]);
        soaks.All()[1].Tests[0].Failed.ShouldBe(0);
    }

    [Fact]
    public void a_tests_newest_soak_stands_beside_its_retry_history_and_a_soaked_test_never_retried_is_listed_too()
    {
        var run = Guid.NewGuid();
        var retried = new List<(Guid, string, DateTimeOffset?, RetriedScenario)>
        {
            (run, "Bank.Tests", DateTimeOffset.UnixEpoch, new RetriedScenario("Alpha/one", null, "PassOnRetry", 2, ["TimeoutException"])),
            (run, "Bank.Tests", DateTimeOffset.UnixEpoch, new RetriedScenario("Beta/two", null, "Failed", 3, []))
        };

        var older = received(publication("old", 1, failed: 0));
        var newer = received(publication("new", 9));
        var loner = received(publication("lone", 3)) with
        {
            Tests = [received(publication("lone", 3)).Tests[0] with { Identity = "Gamma/three", Key = "three", DisplayName = "three" }]
        };

        var lines = SoakEndpoints.Lines(retried, [older, newer, loner]);

        lines.Select(x => x.Uid).ShouldBe(["Alpha/one", "Gamma/three", "Beta/two"]);

        var alpha = lines[0];
        alpha.RetriedRuns.ShouldBe(1);
        alpha.LastRetryReason.ShouldBe("TimeoutException");
        alpha.LatestSoak.ShouldNotBeNull().SoakId.ShouldBe("new");
        alpha.LatestSoak.Test.Failed.ShouldBe(3);

        lines[1].RetriedRuns.ShouldBe(0);
        lines[1].LatestSoak.ShouldNotBeNull().SoakId.ShouldBe("lone");

        lines[2].FailedAfterRetry.ShouldBe(1);
        lines[2].LatestSoak.ShouldBeNull();
    }

    [Fact]
    public void a_soak_is_never_a_run()
    {
        var data = Path.Combine(Path.GetTempPath(), $"bobcat-soak-ui-{Guid.NewGuid():N}");
        try
        {
            using var registry = new MonitorRunRegistry(data);
            var soaks = new SoakRegistry();

            SoakEndpoints.Report(received(publication("s1", 1)), soaks);

            registry.ReadAll(runs => runs.Count).ShouldBe(0);
            SoakEndpoints.Flakiness(registry, soaks).ShouldHaveSingleItem().LatestSoak.ShouldNotBeNull().Test.Runs.ShouldBe(100);
        }
        finally
        {
            if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
        }
    }
}
