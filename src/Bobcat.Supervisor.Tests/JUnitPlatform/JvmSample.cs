using System.Diagnostics;

namespace Bobcat.Supervisor.Tests.JUnitPlatform;

/// <summary>
/// The JVM half of these tests (bobcat#982): the worker jar and <c>jvm/sample-suite</c>, built once
/// per test process with the repository's own Gradle wrapper and Bobcat's init script, exactly the
/// way a gate builds a consumer's suite.
/// </summary>
internal static class JvmSample
{
    private static readonly SemaphoreSlim buildLock = new(1, 1);
    private static Exception? _buildFailure;
    private static bool _built;

    public static string RepositoryRoot { get; } = locateRoot();

    public static string JvmDirectory => Path.Combine(RepositoryRoot, "jvm");

    public static string WorkerJar => Path.Combine(JvmDirectory, "worker", "build", "libs", "bobcat-junit-worker.jar");

    /// <summary>The sample suite as a gate would declare it.</summary>
    public static JvmTestSuite Suite(string? name = null) => JvmTestSuite.Gradle(JvmDirectory, ":sample-suite", name: name);

    public static string Uid(string @class, string method, string kind = "method")
        => $"[engine:junit-jupiter]/[class:bobcat.sample.{@class}]/[{kind}:{method}]";

    /// <summary>The worker jar and the sample's classpath, built if this process has not built them yet.</summary>
    public static async Task<JvmTestSuite> Built()
    {
        await buildLock.WaitAsync();
        try
        {
            if (_buildFailure is not null) throw new InvalidOperationException("The JVM sample did not build.", _buildFailure);
            if (!_built)
            {
                var gradlew = Path.Combine(JvmDirectory, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew");
                var command = new JvmBuildCommand(gradlew,
                    ["-q", "-I", JvmTestSuite.InitScriptPath(), ":worker:jar", ":sample-suite:" + JvmTestSuite.ClasspathTask],
                    JvmDirectory);

                try
                {
                    await command.Run(_ => { }, javaHome: null, CancellationToken.None);
                }
                catch (Exception e)
                {
                    _buildFailure = e;
                    throw;
                }

                _built = true;
            }
        }
        finally
        {
            buildLock.Release();
        }

        return Suite();
    }

    public static JUnitPlatformWorkerFactory Factory(JvmTestSuite suite, IReadOnlyDictionary<string, string>? environment = null)
        => new(suite, environment) { WorkerJar = WorkerJar };

    /// <summary>A directory of the test's own, for fixtures that write what they saw.</summary>
    public static string ScratchDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "bobcat-jvm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>True when a JDK answers <c>java -version</c>.</summary>
    public static bool JavaAvailable { get; } = probeJava();

    private static bool probeJava()
    {
        try
        {
            var info = new ProcessStartInfo(new JvmTestSuite("probe", "probe").JavaExecutable(), "-version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            using var process = Process.Start(info)!;
            process.WaitForExit(30_000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string locateRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !(Directory.Exists(Path.Combine(directory.FullName, "jvm")) &&
                                         Directory.Exists(Path.Combine(directory.FullName, "src"))))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not locate the repository root.");
    }
}

/// <summary>
/// A fact that needs a JDK. The JVM part of Bobcat is optional, so without one it is skipped, saying so,
/// unless <c>BOBCAT_REQUIRE_JVM=1</c>: the leg that builds the worker sets it, and there a missing JDK
/// is a failure, never a pass (the <c>[PostgresFact]</c> rule).
/// </summary>
public sealed class JvmFactAttribute : FactAttribute
{
    public const string RequireVariable = "BOBCAT_REQUIRE_JVM";

    public JvmFactAttribute()
    {
        if (!JvmSample.JavaAvailable && Environment.GetEnvironmentVariable(RequireVariable) != "1")
        {
            Skip = "No JDK answers `java -version` (set JAVA_HOME), so the JUnit Platform worker tests are skipped " +
                   "(bobcat#982); BOBCAT_REQUIRE_JVM=1 makes that a failure";
        }
    }
}
