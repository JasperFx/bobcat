using Bobcat.Ledger;
using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>
/// bobcat#1029: evidence captured between a soaked test's failed attempt and its next one. A capture is
/// a guest: it must never change what the soak measured, fail it, or fill a disk.
/// </summary>
public class SoakCaptureTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"bobcat-captures-{Guid.NewGuid():N}");

    private static readonly WorkerTest one = FakeWorkerFactory.InClass("Ns.Alpha", "one");
    private static readonly WorkerTest two = FakeWorkerFactory.InClass("Ns.Beta", "two");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static FakeWorkerFactory suite(Func<string, int, FakeWorker, WorkerTestState?> outcome, params WorkerTest[] tests)
        => new() { Tests = tests, Outcome = outcome, ErrorMessageFor = (uid, attempt) => $"{uid} broke on attempt {attempt}" };

    [Fact]
    public async Task a_capture_runs_after_each_failed_attempt_and_before_the_next()
    {
        var happened = new List<string>();
        var factory = suite((uid, attempt, _) =>
        {
            lock (happened) happened.Add($"run {attempt}");
            return attempt == 2 ? WorkerTestState.Passed : WorkerTestState.Failed;
        }, one);

        var results = await new Soak(factory)
        {
            Times = 3,
            CaptureDirectory = _directory,
            Capture = SoakCaptures.Of((context, _) =>
            {
                lock (happened) happened.Add($"capture {context.Repetition}");
                context.AddText("state.txt", $"after: {context.Failure}");
                return Task.CompletedTask;
            })
        }.Run();

        happened.ShouldBe(["run 1", "capture 1", "run 2", "run 3", "capture 3"]);

        var test = results.Tests.ShouldHaveSingleItem();
        test.Failed.ShouldBe(2);
        test.Captures.Select(c => c.Repetition).ShouldBe([1, 3]);
        test.Captures.ShouldAllBe(c => c.Source == "host" && c.Error == null);

        var first = test.Captures[0];
        File.ReadAllText(Path.Combine(first.Directory, "state.txt")).ShouldBe($"after: {one.Uid} broke on attempt 1");
        first.Files.ShouldHaveSingleItem().Name.ShouldBe("state.txt");

        var record = SoakCaptures.Read(first.Directory).ShouldNotBeNull();
        record.Repetition.ShouldBe(1);
        record.Test.ShouldBe(one.DisplayName);
    }

    [Fact]
    public async Task no_capture_writes_nothing_and_changes_nothing()
    {
        var factory = suite((_, _, _) => WorkerTestState.Failed, one);

        var results = await new Soak(factory) { Times = 3, CaptureDirectory = _directory }.Run();

        results.Tests.ShouldHaveSingleItem().Captures.ShouldBeEmpty();
        Directory.Exists(_directory).ShouldBeFalse();
    }

    [Fact]
    public async Task a_capture_that_throws_is_recorded_and_the_soak_goes_on()
    {
        var factory = suite((_, _, _) => WorkerTestState.Failed, one);

        var results = await new Soak(factory)
        {
            Times = 3,
            CaptureDirectory = _directory,
            Capture = SoakCaptures.Of((_, _) => throw new InvalidOperationException("the store is gone"))
        }.Run();

        var test = results.Tests.ShouldHaveSingleItem();
        test.Runs.ShouldBe(3);
        results.ExitCode.ShouldBe(1);
        test.Captures.Count.ShouldBe(3);
        test.Captures[0].Error.ShouldBe("the capture threw InvalidOperationException: the store is gone");
        SoakReport.ToText(results).ShouldContain("the store is gone");
    }

    [Fact]
    public async Task a_capture_that_overruns_is_abandoned_and_says_so()
    {
        var factory = suite((_, _, _) => WorkerTestState.Failed, one);

        var results = await new Soak(factory)
        {
            Times = 1,
            CaptureDirectory = _directory,
            CaptureTimeout = TimeSpan.FromMilliseconds(100),
            Capture = SoakCaptures.Of(async (context, _) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
                context.AddText("late.txt", "too late");
            })
        }.Run();

        var capture = results.Tests.ShouldHaveSingleItem().Captures.ShouldHaveSingleItem();
        capture.Error.ShouldBe("the capture ran past its 0.1s timeout");
        capture.Files.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_capture_is_capped_and_says_what_it_left_out()
    {
        var factory = suite((_, _, _) => WorkerTestState.Failed, one);

        var results = await new Soak(factory)
        {
            Times = 1,
            CaptureDirectory = _directory,
            CaptureLimits = new SoakCaptureLimits { MaxFiles = 2, MaxBytesPerFile = 10 },
            Capture = SoakCaptures.Of((context, _) =>
            {
                context.AddText("a.txt", "short");
                context.AddText("big.txt", "far longer than ten bytes");
                context.AddText("b.txt", "short");
                context.AddText("c.txt", "short");
                return Task.CompletedTask;
            })
        }.Run();

        var files = results.Tests.ShouldHaveSingleItem().Captures.ShouldHaveSingleItem().Files;
        files.Select(f => (f.Name, f.Omitted is null)).ShouldBe([("a.txt", true), ("big.txt", false), ("b.txt", true), ("c.txt", false)]);
        files.Single(f => f.Name == "big.txt").Omitted.ShouldBe("omitted: 25 B is over the 10 B cap for a file");
        files.Single(f => f.Name == "c.txt").Omitted.ShouldBe("omitted: over the 2-file cap");

        var directory = results.Tests[0].Captures[0].Directory;
        Directory.GetFiles(directory).Select(Path.GetFileName).Order().ShouldBe(["a.txt", "b.txt", "capture.json"]);
    }

    [Fact]
    public async Task a_test_failing_every_time_is_captured_only_so_often()
    {
        var factory = suite((_, _, _) => WorkerTestState.Failed, one);

        var results = await new Soak(factory)
        {
            Times = 5,
            CaptureDirectory = _directory,
            MaxCapturesPerTest = 2,
            Capture = SoakCaptures.Of((context, _) =>
            {
                context.AddText("x.txt", "x");
                return Task.CompletedTask;
            })
        }.Run();

        var test = results.Tests.ShouldHaveSingleItem();
        test.Captures.Select(c => c.Repetition).ShouldBe([1, 2]);
        test.CapturesSkipped.ShouldBe(3);
    }

    [Fact]
    public async Task a_capture_without_a_directory_is_refused_before_anything_runs()
    {
        var factory = suite((_, _, _) => WorkerTestState.Failed, one);

        await Should.ThrowAsync<InvalidOperationException>(() => new Soak(factory)
        {
            Capture = SoakCaptures.Of((_, _) => Task.CompletedTask)
        }.Run());

        factory.Launched.ShouldBeEmpty();
    }

    /// <summary>
    /// The suite's own capture runs in the worker, which is told where to write by
    /// <see cref="SoakCaptures.DirectoryVariable"/>; the soak moves it under the test it followed.
    /// </summary>
    [Fact]
    public async Task the_suites_capture_is_kept_under_the_test_and_repetition_it_followed()
    {
        var factory = suite((uid, attempt, worker) =>
        {
            if (uid != one.Uid || attempt != 2) return WorkerTestState.Passed;

            // What SoakCaptures does in a real suite as the failed scenario closes
            var incoming = worker.Launch.Environment.ShouldNotBeNull()[SoakCaptures.DirectoryVariable];
            var context = new SoakCaptureContext(Path.Combine(incoming, "1-0001"), "Alpha/one", "Alpha/one", null, null, "broke");
            SoakCaptures.Run([SoakCaptures.Of((c, _) =>
            {
                c.AddText("rows.txt", "three rows");
                return Task.CompletedTask;
            })], context, "suite", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

            return WorkerTestState.Failed;
        }, one, two);

        var results = await new Soak(factory) { Times = 3, CaptureDirectory = _directory }.Run();

        var capture = results.Tests.Single(t => t.Uid == one.Uid).Captures.ShouldHaveSingleItem();
        capture.Repetition.ShouldBe(2);
        capture.Source.ShouldBe("suite");
        Path.GetFileName(capture.Directory).ShouldBe("0002-suite");
        File.ReadAllText(Path.Combine(capture.Directory, "rows.txt")).ShouldBe("three rows");

        results.Tests.Single(t => t.Uid == two.Uid).Captures.ShouldBeEmpty();
        Directory.Exists(Path.Combine(_directory, "incoming")).ShouldBeFalse();
    }

    [Fact]
    public async Task the_ledger_links_each_capture_relative_to_itself()
    {
        var factory = suite((_, attempt, _) => attempt == 1 ? WorkerTestState.Failed : WorkerTestState.Passed, one);
        var ledgerDirectory = _directory;
        var captures = Path.Combine(ledgerDirectory, "ledger.captures", "soak-1");

        var results = await new Soak(factory)
        {
            Times = 2,
            CaptureDirectory = captures,
            Capture = SoakCaptures.Of((context, _) =>
            {
                context.AddText("x.txt", "x");
                return Task.CompletedTask;
            })
        }.Run();

        var record = SoakLedger.From(results, "soak-1", ledgerDirectory).ShouldHaveSingleItem();
        var link = record.Captures.ShouldHaveSingleItem();
        link.Repetition.ShouldBe(1);
        link.Source.ShouldBe("host");
        link.Path.ShouldStartWith("ledger.captures/soak-1/");
        Directory.Exists(Path.Combine(ledgerDirectory, link.Path)).ShouldBeTrue();

        var json = TestLedger.Empty().RecordSoaks([record]).ToJson();
        json.ShouldContain("\"captures\"");
        TestLedger.FromJson(json).LatestSoak(record.Key).ShouldNotBeNull().Captures.ShouldBe(record.Captures);
    }

    [Fact]
    public async Task a_soak_with_no_captures_writes_the_same_ledger_as_before()
    {
        var factory = suite((_, _, _) => WorkerTestState.Failed, one);
        var results = await new Soak(factory) { Times = 2 }.Run();

        TestLedger.Empty().RecordSoaks(SoakLedger.From(results, "s")).ToJson().ShouldNotContain("captures");
    }
}
