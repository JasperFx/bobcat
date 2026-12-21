using System.Diagnostics;
using System.Security.Cryptography;

namespace Bobcat.Supervisor;

/// <summary>
/// A JVM test suite the supervisor can drive through <see cref="JUnitPlatformWorkerFactory"/>
/// (bobcat#982): where its test runtime classpath is written, where its test classes are, the JDK to
/// launch, and the build command that produces both files.
/// </summary>
/// <remarks>
/// <para>
/// The supervisor never runs Gradle's <c>test</c> task. It launches its own worker JVM on the suite's
/// test runtime classpath, so lanes, retries, stalls and the ledger are the supervisor's rather than
/// Gradle's. A JVM suite therefore needs the classpath as a file, and <see cref="Gradle"/> gets it
/// with no change to the suite's build: an init script Bobcat passes with <c>-I</c> adds a
/// <c>bobcatTestClasspath</c> task to every project with a <c>test</c> source set.
/// </para>
/// <para>
/// What Gradle's <c>test</c> task would have configured does not carry over: system properties, JVM
/// arguments and environment set in <c>tasks.test { }</c> belong on <see cref="SystemProperties"/>,
/// <see cref="JvmArguments"/> and the factory's environment. <c>junit-platform.properties</c> on the
/// classpath is read as usual.
/// </para>
/// </remarks>
public sealed class JvmTestSuite
{
    /// <summary>The file name of the init script's classpath output, under <c>build/bobcat</c>.</summary>
    public const string ClasspathFileName = "test-classpath.txt";

    /// <summary>The file name of the init script's test-classes output, under <c>build/bobcat</c>.</summary>
    public const string ScanRootsFileName = "test-roots.txt";

    /// <summary>The task the init script adds to every project with a <c>test</c> source set.</summary>
    public const string ClasspathTask = "bobcatTestClasspath";

    private const string initScriptResource = "bobcat-test-classpath.init.gradle";

    /// <param name="name">The suite's name in reports, run tags and the gate's plan.</param>
    /// <param name="classpathFile">
    /// The test runtime classpath: one entry a line, or one line joined with the platform's path
    /// separator. Read at every launch, so a build that rewrites it is picked up.
    /// </param>
    public JvmTestSuite(string name, string classpathFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(classpathFile);
        Name = name;
        ClasspathFile = Path.GetFullPath(classpathFile);
    }

    /// <summary>The suite's name: what a report, a run tag and a gate's plan call it.</summary>
    public string Name { get; }

    /// <summary>The test runtime classpath file. See the constructor.</summary>
    public string ClasspathFile { get; }

    /// <summary>
    /// The directories discovery scans, one a line: the test classes, not the main classes or the
    /// dependencies. Null scans every directory on the classpath.
    /// </summary>
    public string? ScanRootsFile { get; init; }

    /// <summary>The worker's working directory: the project's directory, as Gradle's test task uses. Null for the classpath file's.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// The JDK to launch: its home, as <c>JAVA_HOME</c> would name it. Null uses <c>JAVA_HOME</c>,
    /// then <c>java</c> on the path.
    /// </summary>
    public string? JavaHome { get; init; }

    /// <summary>JVM options for every worker, such as <c>-Xmx2g</c>, before the main class.</summary>
    public List<string> JvmArguments { get; } = [];

    /// <summary>System properties for every worker: what <c>systemProperty(…)</c> set on Gradle's test task.</summary>
    public Dictionary<string, string> SystemProperties { get; } = new(StringComparer.Ordinal);

    /// <summary>What writes <see cref="ClasspathFile"/>, compiling the tests on the way. Null when the caller builds.</summary>
    public JvmBuildCommand? Build { get; init; }

    /// <summary>
    /// A project of a Gradle build: <paramref name="rootDirectory"/> holds <c>gradlew</c>, and
    /// <paramref name="project"/> is the project's path, <c>:</c> for the root project or
    /// <c>:spring</c> for a subproject. The build is <c>gradlew -q -I &lt;Bobcat's init script&gt;
    /// &lt;project&gt;:bobcatTestClasspath</c>, which compiles the tests and writes the classpath and the
    /// test classes directories under the project's <c>build/bobcat</c>.
    /// </summary>
    /// <remarks>
    /// A subproject is looked for at its conventional directory (<c>:a:b</c> → <c>a/b</c>); a build
    /// whose settings move a project elsewhere passes <paramref name="projectDirectory"/>.
    /// </remarks>
    public static JvmTestSuite Gradle(string rootDirectory, string project = ":", string? projectDirectory = null, string? name = null)
    {
        var root = Path.GetFullPath(rootDirectory);
        if (!project.StartsWith(':')) project = ":" + project;

        var segments = project.Split(':', StringSplitOptions.RemoveEmptyEntries);
        var directory = projectDirectory is null
            ? Path.Combine([root, .. segments])
            : Path.GetFullPath(projectDirectory, root);
        var output = Path.Combine(directory, "build", "bobcat");

        var task = project == ":" ? ":" + ClasspathTask : $"{project}:{ClasspathTask}";
        var gradlew = Path.Combine(root, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew");

        return new JvmTestSuite(name ?? (segments.Length == 0 ? Path.GetFileName(root) : segments[^1]),
            Path.Combine(output, ClasspathFileName))
        {
            ScanRootsFile = Path.Combine(output, ScanRootsFileName),
            WorkingDirectory = directory,
            Build = new JvmBuildCommand(gradlew, ["-q", "-I", InitScriptPath(), task], root)
        };
    }

    /// <summary>The classpath entries, read from <see cref="ClasspathFile"/>.</summary>
    public IReadOnlyList<string> ReadClasspath()
    {
        if (!File.Exists(ClasspathFile))
        {
            throw new FileNotFoundException(
                $"The test classpath file {ClasspathFile} for JVM suite '{Name}' does not exist. " +
                (Build is null
                    ? "Write it before the run, one classpath entry a line."
                    : $"Run its build first: {Build}"),
                ClasspathFile);
        }

        return File.ReadAllLines(ClasspathFile)
            .SelectMany(line => line.Split(Path.PathSeparator))
            .Select(entry => entry.Trim())
            .Where(entry => entry.Length > 0)
            .ToList();
    }

    /// <summary>The <c>java</c> executable: <see cref="JavaHome"/>'s, else <c>JAVA_HOME</c>'s, else the one on the path.</summary>
    public string JavaExecutable()
    {
        var home = JavaHome ?? Environment.GetEnvironmentVariable("JAVA_HOME");
        var exe = OperatingSystem.IsWindows() ? "java.exe" : "java";
        return string.IsNullOrWhiteSpace(home) ? exe : Path.Combine(home, "bin", exe);
    }

    /// <summary>
    /// Runs <see cref="Build"/>, which writes <see cref="ClasspathFile"/>. Throws, with the build's
    /// last lines, when it exits non-zero. Does nothing when there is no build command.
    /// </summary>
    public async Task RunBuild(Action<string>? log = null, CancellationToken ct = default)
    {
        if (Build is not { } build) return;
        await build.Run(log ?? (_ => { }), JavaHome, ct);
    }

    /// <summary>
    /// The init script that adds <c>bobcatTestClasspath</c>, written once per content to a
    /// directory under the temp folder and reused.
    /// </summary>
    public static string InitScriptPath() => Extract(initScriptResource, "bobcat-test-classpath.init.gradle")
        ?? throw new InvalidOperationException("Bobcat.Supervisor is missing its embedded Gradle init script.");

    /// <summary>
    /// Writes an embedded resource to <c>{temp}/bobcat-jvm/{hash}/{fileName}</c> unless it is already
    /// there, and answers the path; null when the assembly does not carry it.
    /// </summary>
    internal static string? Extract(string resource, string fileName)
    {
        using var stream = typeof(JvmTestSuite).Assembly.GetManifestResourceStream(resource);
        if (stream is null) return null;

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();

        var directory = Path.Combine(Path.GetTempPath(), "bobcat-jvm", hash);
        var path = Path.Combine(directory, fileName);
        if (File.Exists(path) && new FileInfo(path).Length == bytes.Length) return path;

        Directory.CreateDirectory(directory);
        // Written beside, then moved: two lanes extracting at once must never see half a file.
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temporary, bytes);
        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException) when (File.Exists(path))
        {
            File.Delete(temporary);
        }

        return path;
    }

    public override string ToString() => Name;
}

/// <summary>A command that builds a JVM suite and writes its classpath file.</summary>
public sealed record JvmBuildCommand(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    private const int tailLines = 30;

    internal async Task Run(Action<string> log, string? javaHome, CancellationToken ct)
    {
        log(ToString());

        var info = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in Arguments) info.ArgumentList.Add(argument);
        if (javaHome is not null) info.Environment["JAVA_HOME"] = javaHome;

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException($"{Executable} could not be started.");

        var tail = new Queue<string>();
        void keep(string? line)
        {
            if (line is null) return;
            log($"  {line}");
            lock (tail)
            {
                tail.Enqueue(line);
                if (tail.Count > tailLines) tail.Dequeue();
            }
        }

        process.OutputDataReceived += (_, e) => keep(e.Data);
        process.ErrorDataReceived += (_, e) => keep(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }

        if (process.ExitCode != 0)
        {
            string[] lines;
            lock (tail) lines = tail.ToArray();
            throw new InvalidOperationException(
                $"{this} exited {process.ExitCode}:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
        }
    }

    public override string ToString()
        => $"{Path.GetFileName(Executable)} {string.Join(' ', Arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))} (in {WorkingDirectory})";
}
