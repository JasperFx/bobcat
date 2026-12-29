using System.Text.Json;
using Bobcat.Ledger;
using Bobcat.Resilience;
using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>
/// bobcat#936: a supervised run keeps the first frames of a failure's stack, and of each inner
/// exception's, beside its message in the JSON run report and the ledger — so a flaky failure can be
/// located from Bobcat's own output rather than from whatever else happened to print the trace.
/// </summary>
public class FailureStackTests
{
    private static string frames(int count, string prefix)
        => string.Join("\n", Enumerable.Range(1, count).Select(i => $"   at {prefix}.Frame{i}() in {prefix}.cs:line {i}"));

    // The shape xUnit v3 reports on the MTP wire: the outer trace, then each inner exception's after
    // its own header line.
    private static readonly string xunitTrace =
        frames(30, "Outer") + "\n----- Inner Stack Trace -----\n" + frames(30, "Inner");

    [Fact]
    public void nothing_to_keep_is_null()
    {
        FailureStack.Excerpt(null).ShouldBeNull();
        FailureStack.Excerpt(" \n ").ShouldBeNull();
    }

    [Fact]
    public void a_short_trace_is_kept_whole()
    {
        var trace = frames(5, "Outer");
        FailureStack.Excerpt(trace).ShouldBe(trace);
    }

    [Fact]
    public void the_first_frames_of_the_trace_and_of_each_inner_exception_are_kept()
    {
        var lines = FailureStack.Excerpt(xunitTrace).ShouldNotBeNull().Split('\n');

        lines.Take(FailureStack.FramesPerException).ShouldAllBe(l => l.Contains("Outer."));
        lines[FailureStack.FramesPerException].ShouldBe("… (10 more lines)");
        lines[FailureStack.FramesPerException + 1].ShouldBe("----- Inner Stack Trace -----");

        // The inner exception is usually where the cause is, so its throw site survives the outer cut.
        lines[FailureStack.FramesPerException + 2].ShouldContain("Inner.Frame1()");
        lines.Count(l => l.Contains("Inner.")).ShouldBe(FailureStack.FramesPerException);
        lines[^1].ShouldBe("… (10 more lines)");
    }

    [Fact]
    public void numbered_xunit_sections_and_dotnet_inner_traces_start_a_section_too()
    {
        var numbered = frames(25, "Outer") + "\n----- Inner Stack Trace #1 (System.IO.IOException) -----\n" + frames(3, "Inner");
        FailureStack.Excerpt(numbered).ShouldNotBeNull().ShouldContain("Inner.Frame1()");

        var dotnet = frames(25, "Inner") + "\n   --- End of inner exception stack trace ---\n" + frames(3, "Outer");
        FailureStack.Excerpt(dotnet).ShouldNotBeNull().ShouldContain("Outer.Frame1()");
    }

    [Fact]
    public void a_huge_trace_is_bounded_and_says_so()
    {
        var wide = string.Join("\n----- Inner Stack Trace -----\n",
            Enumerable.Range(0, 20).Select(i => frames(20, $"Section{i}.WithAVeryLongNamespaceThatTakesUpRoom")));

        var excerpt = FailureStack.Excerpt(wide).ShouldNotBeNull();
        excerpt.Length.ShouldBeLessThanOrEqualTo(FailureStack.MaxChars + WireStackTrace.TruncationMarker.Length + 1);
        excerpt.ShouldEndWith("\n" + WireStackTrace.TruncationMarker);
    }

    private static async Task<SupervisorResults> flakyRun()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [FakeWorkerFactory.Test("Suite/flaky", "Retry=2")],
            Outcome = (_, attempt, _) => attempt >= 2 ? WorkerTestState.Passed : WorkerTestState.Error,
            ErrorType = (_, _) => "Microsoft.Data.SqlClient.SqlException",
            ErrorMessageFor = (_, _) => "Microsoft.Data.SqlClient.SqlException : Transaction was deadlocked\n---- System.ComponentModel.Win32Exception : a socket closed",
            StackTraceFor = (_, _) => xunitTrace
        };

        return await new Supervisor(factory) { RetryBudget = new RetryBudget { MaxAttemptsPerTest = 2 } }.Run();
    }

    [Fact]
    public async Task the_json_report_keeps_the_stack_beside_the_message()
    {
        var test = JsonDocument.Parse(RunReport.ToJson(await flakyRun())).RootElement
            .GetProperty("tests").EnumerateArray().Single();

        var attempts = test.GetProperty("attemptDetail").EnumerateArray().ToList();
        attempts[0].GetProperty("stackTrace").GetString().ShouldBe(FailureStack.Excerpt(xunitTrace));

        // A passing attempt has nothing to say.
        attempts[1].TryGetProperty("stackTrace", out var passed).ShouldBeTrue();
        passed.ValueKind.ShouldBe(JsonValueKind.Null);

        test.GetProperty("recoveredFrom").GetProperty("stackTrace").GetString()
            .ShouldBe(FailureStack.Excerpt(xunitTrace));
    }

    [Fact]
    public async Task the_ledger_entry_keeps_the_message_and_the_stack()
    {
        var observed = SupervisorLedger.From(await flakyRun(), "run-1", DateTimeOffset.UnixEpoch).ShouldHaveSingleItem();

        observed.Failure.ShouldBe("Microsoft.Data.SqlClient.SqlException");
        observed.FailureMessage.ShouldNotBeNull().ShouldContain("---- System.ComponentModel.Win32Exception : a socket closed");
        observed.FailureStack.ShouldBe(FailureStack.Excerpt(xunitTrace));

        // And it survives the file every CI run downloads and uploads.
        var read = TestLedger.FromJson(TestLedger.Empty().Record([observed]).ToJson())
            .Tests.Single().Value.Single();
        read.FailureMessage.ShouldBe(observed.FailureMessage);
        read.FailureStack.ShouldBe(observed.FailureStack);
    }

    [Fact]
    public async Task an_any_history_failure_keeps_its_seed_in_the_ledger()
    {
        // bobcat#1036: out of process the message is all there is, and a broken rule names its seed in it
        var factory = new FakeWorkerFactory
        {
            Tests = [FakeWorkerFactory.Test("Carts/at most three")],
            Outcome = (_, _, _) => WorkerTestState.Failed,
            ErrorType = (_, _) => "Bobcat.Engine.SpecAssertionException",
            ErrorMessageFor = (_, _) => "1 specification step failed:\n  Then always a cart holds at most 3 items => histories: broken by 5 events (after 3 that held; replay it with BOBCAT_HISTORY_SEED=4)"
        };

        var observed = SupervisorLedger.From(await new Supervisor(factory).Run(), "run-1", DateTimeOffset.UnixEpoch)
            .ShouldHaveSingleItem();
        observed.HistorySeed.ShouldBe(4);

        var ledger = TestLedger.FromJson(TestLedger.Empty().Record([observed]).ToJson());
        ledger.Tests.Single().Value.Single().HistorySeed.ShouldBe(4);
        ledger.Flakiness().ShouldHaveSingleItem().LastHistorySeed.ShouldBe(4);
    }

    [Fact]
    public async Task a_clean_pass_records_no_failure_text()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [FakeWorkerFactory.Test("Suite/steady")],
            Outcome = (_, _, _) => WorkerTestState.Passed
        };

        var observed = SupervisorLedger.From(await new Supervisor(factory).Run(), "run-1", DateTimeOffset.UnixEpoch)
            .ShouldHaveSingleItem();

        observed.FailureMessage.ShouldBeNull();
        observed.FailureStack.ShouldBeNull();
        observed.HistorySeed.ShouldBeNull();

        // And a ledger with no seed is the bytes it always was
        TestLedger.Empty().Record([observed]).ToJson().ShouldNotContain("historySeed");
    }

    [Fact]
    public async Task a_long_message_is_bounded_in_the_ledger()
    {
        var factory = new FakeWorkerFactory
        {
            Tests = [FakeWorkerFactory.Test("Suite/payload")],
            Outcome = (_, _, _) => WorkerTestState.Failed,
            ErrorMessageFor = (_, _) => new string('x', 10_000)
        };

        var observed = SupervisorLedger.From(await new Supervisor(factory).Run(), "run-1", DateTimeOffset.UnixEpoch)
            .ShouldHaveSingleItem();

        observed.FailureMessage.ShouldNotBeNull().Length.ShouldBe(SupervisorLedger.FailureMessageLimit + 1);
        observed.FailureMessage.ShouldEndWith("…");
    }
}
