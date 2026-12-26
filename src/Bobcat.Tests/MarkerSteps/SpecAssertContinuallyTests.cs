using Bobcat;
using Bobcat.Engine;
using Bobcat.Engine.Verification;
using Shouldly;

namespace Bobcat.Tests.MarkerSteps;

/// <summary><see cref="SpecAssert"/>'s "stays true for a while" checks (bobcat#986).</summary>
public class SpecAssertContinuallyTests
{
    private static readonly TimeSpan window = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan every = TimeSpan.FromMilliseconds(5);

    // Longer than any test may take: a check that waited it out instead of stopping would hang visibly
    private static readonly TimeSpan forever = TimeSpan.FromMinutes(5);

    private static async Task<(bool Held, CellResult Cell)> recorded(Func<Task<bool>> check)
    {
        using var recording = ScenarioRecorder.Begin("Feature", "Scenario", null, Guid.NewGuid());
        bool held;
        using (ScenarioRecorder.Step("Then", "it stays that way")) held = await check();

        return (held, recording.Steps.Single().Cells.ShouldHaveSingleItem());
    }

    [Fact]
    public async Task a_value_that_holds_is_checked_throughout_and_records_one_cell()
    {
        var calls = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (held, cell) = await recorded(() => SpecAssert.ContinuallyAsync("count", () =>
        {
            calls++;
            return 1;
        }, 1, window, every));

        held.ShouldBeTrue();
        clock.Elapsed.ShouldBeGreaterThanOrEqualTo(window);
        calls.ShouldBeGreaterThan(1);
        cell.Status.ShouldBe(ResultStatus.success);
        cell.Actual.ShouldBe("1");
        cell.Note.ShouldBe($"held for 60ms ({calls} checks)");
    }

    [Fact]
    public async Task the_first_violation_stops_the_watch_and_shows_the_value_seen()
    {
        var calls = 0;
        var (held, cell) = await recorded(() =>
            SpecAssert.ContinuallyAsync("count", () => ++calls == 3 ? 2 : 1, 1, forever, every));

        held.ShouldBeFalse();
        calls.ShouldBe(3);
        cell.Status.ShouldBe(ResultStatus.failed);
        cell.Expected.ShouldBe("1");
        cell.Actual.ShouldBe("2");
        cell.Note.ShouldNotBeNull().ShouldMatch(@"^violated after \d+ms of 300000ms \(check 3\)$");
    }

    [Fact]
    public async Task the_end_of_the_window_is_checked_even_when_the_interval_is_longer()
    {
        var calls = 0;
        var (held, _) = await recorded(() =>
            SpecAssert.ContinuallyAsync("count", () => ++calls == 1 ? 1 : 2, 1, window, forever));

        held.ShouldBeFalse();
        calls.ShouldBe(2);
    }

    [Fact]
    public async Task a_throwing_read_is_a_violation()
    {
        var (held, cell) = await recorded(() => SpecAssert.ContinuallyAsync("count",
            new Func<int>(() => throw new InvalidOperationException("no document")), 1, forever, every));

        held.ShouldBeFalse();
        cell.Status.ShouldBe(ResultStatus.failed);
        cell.Expected.ShouldBe("1");
        cell.Note.ShouldNotBeNull().ShouldEndWith("threw InvalidOperationException: no document");
    }

    [Fact]
    public async Task a_condition_carries_its_reason_only_when_it_is_violated()
    {
        var (held, cell) = await recorded(() => SpecAssert.ContinuallyAsync(() => false, forever, every, "nothing ships early"));
        held.ShouldBeFalse();
        cell.Name.ShouldBe(SpecAssert.ContinuallyCell);
        cell.Note.ShouldNotBeNull().ShouldStartWith("nothing ships early; violated after ");

        (held, cell) = await recorded(() => SpecAssert.ContinuallyAsync(() => true, window, every, "nothing ships early"));
        held.ShouldBeTrue();
        cell.Note.ShouldNotBeNull().ShouldStartWith("held for 60ms");
    }

    [Fact]
    public async Task an_action_holds_until_it_throws()
    {
        var calls = 0;
        var (held, cell) = await recorded(() => SpecAssert.ContinuallyAsync(() =>
        {
            if (++calls == 2) throw new InvalidOperationException("shipped twice");
        }, forever, every));

        held.ShouldBeFalse();
        cell.Note.ShouldNotBeNull().ShouldContain("(check 2); threw InvalidOperationException: shipped twice");

        (await recorded(() => SpecAssert.ContinuallyAsync(() => { }, window, every))).Held.ShouldBeTrue();
    }

    [Fact]
    public async Task a_tolerance_applies_to_every_check()
    {
        var (held, cell) = await recorded(() => SpecAssert.ContinuallyAsync("average", () => 2.46, 2.5, window, every,
            new CheckOptions { Tolerance = 0.1 }));

        held.ShouldBeTrue();
        cell.Note.ShouldNotBeNull().ShouldContain("±0.1");
    }

    [Fact]
    public async Task what_means_stop_is_never_recorded_as_a_violation()
    {
        await Should.ThrowAsync<SpecCriticalException>(() =>
            SpecAssert.ContinuallyAsync(new Func<bool>(() => throw new SpecCriticalException("stop")), forever, every));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Should.ThrowAsync<OperationCanceledException>(() =>
            SpecAssert.ContinuallyAsync(() => true, forever, every, cancellation: cancellation.Token));
    }

    [Fact]
    public async Task a_window_or_interval_of_no_length_is_refused()
    {
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => SpecAssert.ContinuallyAsync(() => true, TimeSpan.Zero));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => SpecAssert.ContinuallyAsync(() => true, window, TimeSpan.Zero));
    }
}
