using Shouldly;

namespace Bobcat.Tests;

/// <summary>
/// bobcat#1029: a suite's soak capture runs as a failed scenario closes, and only inside a soak.
/// </summary>
[Collection("soak-captures")]
public class SoakCaptureCoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"bobcat-suite-captures-{Guid.NewGuid():N}");
    private readonly string? _variable = Environment.GetEnvironmentVariable(SoakCaptures.DirectoryVariable);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(SoakCaptures.DirectoryVariable, _variable);
        SoakCaptures.Reset();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static void scenario(bool fails)
    {
        using var recording = ScenarioRecorder.Begin("Orders", "an order ships once", null, Guid.NewGuid());
        if (fails) recording.FailureDescription = "shipped twice";
    }

    // Other tests close scenarios in parallel, and the hook is process-wide: only this test's count
    private List<string> captured() => !Directory.Exists(_directory)
        ? []
        : [.. Directory.GetDirectories(_directory).Where(d => SoakCaptures.Read(d)?.Identity == "Orders/an order ships once")];

    private static ISoakCapture writes(string text) => SoakCaptures.Of((context, _) =>
    {
        context.AddText("board.txt", text);
        return Task.CompletedTask;
    });

    [Fact]
    public void a_failed_scenario_in_a_soak_is_captured_before_it_closes()
    {
        Environment.SetEnvironmentVariable(SoakCaptures.DirectoryVariable, _directory);
        SoakCaptures.Register(writes("order-1, order-1"));

        scenario(fails: true);

        var directory = captured().ShouldHaveSingleItem();
        File.ReadAllText(Path.Combine(directory, "board.txt")).ShouldBe("order-1, order-1");
        var record = SoakCaptures.Read(directory).ShouldNotBeNull();
        (record.Source, record.Identity, record.Failure, record.Error).ShouldBe(("suite", "Orders/an order ships once", "shipped twice", null));
    }

    [Fact]
    public void a_passing_scenario_or_one_outside_a_soak_captures_nothing()
    {
        SoakCaptures.Register(writes("x"));

        Environment.SetEnvironmentVariable(SoakCaptures.DirectoryVariable, null);
        scenario(fails: true);

        Environment.SetEnvironmentVariable(SoakCaptures.DirectoryVariable, _directory);
        scenario(fails: false);

        captured().ShouldBeEmpty();
    }

    [Fact]
    public void a_capture_that_throws_never_fails_the_scenario_and_says_why()
    {
        Environment.SetEnvironmentVariable(SoakCaptures.DirectoryVariable, _directory);
        SoakCaptures.Register(SoakCaptures.Of((_, _) => throw new InvalidOperationException("no store")));

        Should.NotThrow(() => scenario(fails: true));

        SoakCaptures.Read(captured().ShouldHaveSingleItem()).ShouldNotBeNull()
            .Error.ShouldBe("the capture threw InvalidOperationException: no store");
    }

    [Fact]
    public void a_file_name_cannot_leave_the_capture_or_replace_its_record()
    {
        var context = new SoakCaptureContext(_directory, "t", null, 1, 0, null);

        context.AddText("../../escape.txt", "x");
        context.AddText(SoakCaptures.RecordFile, "y");

        Directory.GetFiles(_directory).Select(Path.GetFileName).Order().ShouldBe(["_capture.json", "escape.txt"]);
    }
}
