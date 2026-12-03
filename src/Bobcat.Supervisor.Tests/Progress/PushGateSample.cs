using Bobcat.Supervisor.Progress;

namespace Bobcat.Supervisor.Tests.Progress;

/// <summary>
/// The docs' sample (docs/local-gates.md, "Reporting the whole procedure"): compiled, never run, so
/// the page cannot drift from the API.
/// </summary>
internal static class PushGateSample
{
    internal static async Task<int> Run(GateDeclaration gate, Func<Task<int>> frontendChecks, Func<Task> dockerReset)
    {
        // #region push-gate-progress
        await using var progress = ProgressReporter.Start("PushGate", new ProgressOptions
        {
            By = "build/push-gate",
            Steps =
            {
                new ProgressStep("frontend", "Frontend checks"),
                new ProgressStep("suites", "Gate suites"),
                new ProgressStep("docker", "Docker reset")
            }
        });

        // The script's own steps: running, then done or failed from the outcome.
        var frontend = await progress.Step("frontend", frontendChecks);

        // The gate adds its build and one step per unit under "suites", each tagged with the unit's
        // run, so the console shows "37 of 120" inside the step from the run itself.
        gate.Progress = progress;
        gate.ProgressParent = "suites";
        var results = await gate.Run();

        await progress.Step("docker", dockerReset);

        // Disposing finishes it too; finishing says how it ended.
        var exitCode = Math.Max(frontend == 0 ? 0 : 1, results.ExitCode);
        await progress.Finish(exitCode == 0 ? ProgressFinish.Done : ProgressFinish.Failed, exitCode: exitCode);
        // #endregion
        return exitCode;
    }
}
