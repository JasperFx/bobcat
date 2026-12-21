using System;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tooling;

// The JUnit Platform worker (bobcat#982): a Kotlin program under jvm/, built with the repository's own
// Gradle wrapper and embedded in Bobcat.Supervisor, which launches it for a JVM suite. Compile depends
// on it so the assembly that is tested is the one that is packed, jar and all; the machine needs a JDK
// (17 or later), which the workflows set up.
partial class Build
{
    AbsolutePath JvmDirectory => RootDirectory / "jvm";

    AbsolutePath JvmWorkerJar => JvmDirectory / "worker" / "build" / "libs" / "bobcat-junit-worker.jar";

    Target JvmWorker => _ => _
        .Executes(() =>
        {
            var gradlew = JvmDirectory / (OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew");
            // No daemon on a build server: nothing reuses it, and it would outlive the job's build step.
            var arguments = "-q :worker:jar" + (IsServerBuild ? " --no-daemon" : "");

            ProcessTasks.StartProcess(gradlew, arguments, JvmDirectory).AssertZeroExitCode();
            Assert.FileExists(JvmWorkerJar, "the JUnit Platform worker jar was not built");
        });
}
