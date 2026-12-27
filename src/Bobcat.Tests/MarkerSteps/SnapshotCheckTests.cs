using Bobcat.Engine;
using Bobcat.Runtime;
using Shouldly;

namespace Bobcat.Tests.MarkerSteps;

/// <summary>
/// bobcat#580. The messages are the ones Verify writes (its VerifyExceptionMessageBuilder); this
/// repository doesn't reference Verify, whose packages refuse to build without a declaration.
/// </summary>
public sealed class SnapshotCheckTests : IDisposable
{
    // Verify's own is internal, so its name is all Bobcat ever has
    private sealed class VerifyException(string message) : Exception(message);

    private readonly string _directory = Directory.CreateTempSubdirectory("bobcat-snapshot").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private void write(string file, string text) => File.WriteAllText(Path.Combine(_directory, file), text);

    private string message(string sections, string contents = "") => $"Directory: {_directory}\n{sections}\n\nFileContent:\n\n{contents}\n";

    private const string NotEqual = "NotEqual:\n  - Received: I.received.txt\n    Verified: I.verified.txt";

    private async Task<(ScenarioRecorder.Recording Recording, bool Matched)> check(Func<Task> verify)
    {
        using var recording = ScenarioRecorder.Begin("Snapshots", "check", null, Guid.NewGuid());
        bool matched;
        using (ScenarioRecorder.Step("Then", "the invoice reads as approved")) matched = await SpecAssert.VerifiedAsync(verify);
        return (recording, matched);
    }

    private Task<(ScenarioRecorder.Recording Recording, bool Matched)> failing(string text) => check(() => throw new VerifyException(text));

    [Fact]
    public async Task a_match_is_one_passing_cell()
    {
        var (recording, matched) = await check(() => Task.CompletedTask);

        matched.ShouldBeTrue();
        recording.GatheredFailures().ShouldBeNull();
        recording.Steps[0].Cells.ShouldHaveSingleItem().DisplayText.ShouldBe("matches what was approved");
    }

    [Fact]
    public async Task a_mismatch_is_a_wrong_with_only_the_lines_that_differ_and_both_files()
    {
        write("I.verified.txt", "{\n  Number: A-1,\n  Total: 25,\n  Lines: 2\n}");
        write("I.received.txt", "{\r\n  Number: A-1,\r\n  Total: 30,\r\n  Lines: 2\r\n}");

        var (recording, matched) = await failing(message(NotEqual, "NotEqual:\n\nReceived: I.received.txt\n{..."));

        matched.ShouldBeFalse();
        var step = recording.Steps[0];
        var cell = step.Cells.ShouldHaveSingleItem();
        cell.Status.ShouldBe(ResultStatus.failed);
        cell.Name.ShouldBe("snapshot");
        cell.Note.ShouldBe("1 line differs from I.verified.txt");
        step.Log.Lines.ShouldBe(["3 -   Total: 25,", "3 +   Total: 30,"]);
        step.Attachments.Select(x => x.Name).ShouldBe(["I.received.txt", "I.verified.txt"]);
        recording.GatheredFailures()!.ShouldContain("1 line differs from I.verified.txt");
    }

    [Fact]
    public async Task a_snapshot_nobody_approved_is_a_wrong()
    {
        write("I.received.txt", "{}");
        var (recording, matched) = await failing(message("New:\n  - Received: I.received.txt\n    Verified: I.verified.txt"));

        matched.ShouldBeFalse();
        recording.Steps[0].Cells[0].Note.ShouldBe("nothing is approved yet: if I.received.txt is right, rename it to I.verified.txt");
        recording.Steps[0].Attachments.ShouldHaveSingleItem().Name.ShouldBe("I.received.txt");
    }

    [Fact]
    public async Task several_files_are_all_named()
    {
        write("I.verified.txt", "a");
        write("I.received.txt", "b");
        write("old.verified.txt", "c");

        var (recording, _) = await failing(message(NotEqual + "\nDelete:\n  - old.verified.txt\nEqual:\n  - Received: same.received.txt\n    Verified: same.verified.txt"));

        recording.Steps[0].Cells[0].Note.ShouldBe(
            "1 line differs from I.verified.txt; old.verified.txt is approved, but nothing produces it any more");
        recording.Steps[0].Log.Lines.ShouldBe(["I.verified.txt:", "1 - a", "1 + b"]);
    }

    [Fact]
    public async Task a_picture_is_not_compared_as_lines()
    {
        write("I.verified.txt", "\0PNG");
        write("I.received.txt", "\0PNG2");

        var (recording, _) = await failing(message(NotEqual));
        recording.Steps[0].Cells[0].Note.ShouldBe("differs from I.verified.txt");
        recording.Steps[0].Log.Lines.ShouldBeEmpty();
        recording.Steps[0].Attachments.Count.ShouldBe(2);
    }

    [Fact]
    public async Task files_that_are_gone_leave_the_librarys_own_account()
    {
        var (recording, _) = await failing(message(NotEqual, "Received: I.received.txt\nTotal: 30\nVerified: I.verified.txt\nTotal: 25"));
        recording.Steps[0].Cells[0].Note.ShouldBe("differs from I.verified.txt");
        recording.Steps[0].Log.Lines.ShouldContain("Total: 30");
    }

    [Fact]
    public async Task the_fail_fast_message_is_read_too()
    {
        write("I.verified.txt", "a");
        write("I.received.txt", "b");
        var at = Path.Combine(_directory, "I.");
        var (recording, _) = await failing($"Verify failed (NotEqual): {at}verified.txt\nReceived: {at}received.txt");
        recording.Steps[0].Cells[0].Note.ShouldBe("1 line differs from I.verified.txt");
    }

    [Fact]
    public async Task a_message_it_cannot_read_is_passed_on()
    {
        var (recording, matched) = await failing("Something new:\n  entirely");
        matched.ShouldBeFalse();
        recording.Steps[0].Cells[0].Note.ShouldBe("Something new:");
        recording.Steps[0].Log.Lines.ShouldBe(["  entirely"]);

        (recording, _) = await failing("");
        recording.Steps[0].Cells[0].Note.ShouldBe("the snapshot does not match");
    }

    [Fact]
    public async Task a_broken_test_is_not_a_snapshot_that_differs()
    {
        using var recording = ScenarioRecorder.Begin("Snapshots", "check", null, Guid.NewGuid());
        using (ScenarioRecorder.Step("Then", "it breaks"))
            await Should.ThrowAsync<InvalidOperationException>(() => SpecAssert.VerifiedAsync(() => throw new InvalidOperationException("broken")));
    }

    [Fact]
    public async Task outside_a_scenario_the_librarys_exception_fails_the_test()
        => await Should.ThrowAsync<VerifyException>(() => SpecAssert.VerifiedAsync(() => throw new VerifyException("Directory: /x")));

    [Fact]
    public void verify_called_without_the_helper_is_a_wrong_and_not_an_error()
        => ProjectedFailure.StatusOf(new VerifyException("x")).ShouldBe(ResultStatus.failed);

    [Theory]
    [InlineData("a b c", "a c", 1, "2 - b")]
    [InlineData("a c", "a b c", 1, "2 + b")]
    [InlineData("a b c d", "a x c y", 2, "2 - b|2 + x|4 - d|4 + y")]
    [InlineData("a b", "b a", 2, "1 - a|2 + a")]
    [InlineData("a", "a", 0, "")]
    public void the_difference_is_the_lines_not_shared(string approved, string received, int count, string lines)
    {
        var differences = LineDifferences.Between(approved.Split(' '), received.Split(' '));
        differences.Count.ShouldBe(count);
        string.Join("|", differences.Lines).ShouldBe(lines);
    }

    [Fact]
    public void a_long_stretch_is_shown_whole_rather_than_aligned()
    {
        var approved = Enumerable.Range(0, 5000).Select(x => "a" + x).ToArray();
        var received = Enumerable.Range(0, 5000).Select(x => "b" + x).ToArray();
        LineDifferences.Between(approved, received).Count.ShouldBe(5000);
    }
}
