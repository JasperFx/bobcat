using System;
using System.Diagnostics;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tooling;

// The JUnit Platform worker (bobcat#982): a Kotlin program under jvm/, built with the repository's own
// Gradle wrapper and embedded in Bobcat.Supervisor, which launches it for a JVM suite.
//
// The JVM part is OPTIONAL. A .NET-only machine or CI leg builds and tests Bobcat without a JDK: this
// target then says it skipped the worker, Bobcat.Supervisor is built without it, the JVM tests skip
// saying why, and a gate or run that asks for a JVM unit fails naming the missing jar. A leg that must
// build the worker sets BOBCAT_REQUIRE_JVM=1 (tests.yml and publish.yml do), and then a missing JDK
// fails the build instead of skipping. Pack always requires the jar.
partial class Build
{
    /// <summary>Set to 1 where the worker must be built and its tests must run, never skipped.</summary>
    const string RequireJvmVariable = "BOBCAT_REQUIRE_JVM";

    AbsolutePath JvmDirectory => RootDirectory / "jvm";

    AbsolutePath JvmWorkerJar => JvmDirectory / "worker" / "build" / "libs" / "bobcat-junit-worker.jar";

    static bool JvmRequired => Environment.GetEnvironmentVariable(RequireJvmVariable) == "1";

    Target JvmWorker => _ => _
        .Executes(() =>
        {
            if (!JdkAnswers())
            {
                Assert.True(!JvmRequired,
                    $"{RequireJvmVariable}=1, but no JDK answers `java -version` (set JAVA_HOME): the JUnit Platform worker cannot be built");

                Serilog.Log.Warning(
                    "No JDK answers `java -version`, so the JUnit Platform worker (jvm/) is not built: Bobcat.Supervisor " +
                    "will not carry it, its tests skip, and a JVM gate unit fails naming the missing jar. Install JDK 17+ " +
                    "(or set JAVA_HOME) to build it; {Variable}=1 makes this an error", RequireJvmVariable);
                return;
            }

            var gradlew = JvmDirectory / (OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew");
            // No daemon on a build server: nothing reuses it, and it would outlive the job's build step.
            var arguments = "-q :worker:jar" + (IsServerBuild ? " --no-daemon" : "");

            ProcessTasks.StartProcess(gradlew, arguments, JvmDirectory).AssertZeroExitCode();
            Assert.FileExists(JvmWorkerJar, "the JUnit Platform worker jar was not built");
        });

    static bool JdkAnswers()
    {
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        var java = OperatingSystem.IsWindows() ? "java.exe" : "java";
        var executable = string.IsNullOrWhiteSpace(home) ? java : System.IO.Path.Combine(home, "bin", java);

        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable, "-version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            if (process is null) return false;
            process.WaitForExit(30_000);
            return process.HasExited && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
