using System.Diagnostics;
using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>
/// A specification whose steps gathered a wrong, on a real TUnit host: the test is reported failed and
/// the run exits non-zero, as on xUnit, NUnit and MSTest. <c>Bobcat.TUnit</c> used to drop the gathered
/// failure that <c>MarkerStepRun.CloseScenario</c> hands back, so TUnit reported the test passed while
/// Bobcat's own report, only in the test's output, said FAILED. The probes are
/// <c>Bobcat.TUnit.Tests/Wrongs</c>.
/// </summary>
public class TUnitGatheredWrongTests
{
    [TUnitHostedFact]
    public async Task a_specification_with_a_wrong_is_reported_failed()
    {
        var (exitCode, output) = await run("WrongArithmetic");

        exitCode.ShouldNotBe(0, output);
        output.ShouldContain("failed: 1");
        output.ShouldContain("succeeded: 0");
        output.ShouldContain("2 plus 2: expected '5', got '4'");
    }

    [TUnitHostedFact]
    public async Task a_specification_with_no_wrong_still_passes()
    {
        var (exitCode, output) = await run("RightArithmetic");

        exitCode.ShouldBe(0, output);
        output.ShouldContain("failed: 0");
        output.ShouldContain("succeeded: 1");
    }

    private static async Task<(int ExitCode, string Output)> run(string probeClass)
    {
        var host = WorkerHosts.Locate("Bobcat.TUnit.Tests");
        File.Exists(host).ShouldBeTrue($"The TUnit host was not built at {host}");

        var info = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        info.ArgumentList.Add("--treenode-filter");
        info.ArgumentList.Add($"/*/Bobcat.TUnit.Tests.Wrongs/{probeClass}/*");
        info.ArgumentList.Add("--no-banner");
        info.ArgumentList.Add("--output");
        info.ArgumentList.Add("Detailed");
        info.Environment["BOBCAT_MONITOR"] = "0";

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        return (process.ExitCode, await output + await error);
    }
}
