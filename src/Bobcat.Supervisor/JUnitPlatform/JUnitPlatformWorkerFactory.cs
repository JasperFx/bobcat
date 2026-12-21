namespace Bobcat.Supervisor;

/// <summary>
/// Launches <see cref="JUnitPlatformWorkerClient"/>s: one worker JVM per call, on a
/// <see cref="JvmTestSuite"/>'s test runtime classpath (bobcat#982). The JVM counterpart of
/// <see cref="MtpWorkerFactory"/>, with the same environment layering, so a lane's database reaches a
/// JVM worker exactly as it reaches a .NET one.
/// </summary>
/// <example>
/// <code>
/// var suite = JvmTestSuite.Gradle("../marten-jvm", ":core");
/// await suite.RunBuild(Console.WriteLine);
///
/// var supervisor = new Supervisor(new JUnitPlatformWorkerFactory(suite)
/// {
///     EnvironmentFor = worker => new Dictionary&lt;string, string&gt;
///     {
///         ["MARTEN_TESTING_DATABASE"] = lanes.ConnectionStringFor(worker.Lane)
///     }
/// })
/// {
///     MaxParallelWorkers = 2,
///     RetryBudget = new RetryBudget { MaxAttemptsPerTest = 3 }
/// };
/// </code>
/// </example>
public sealed class JUnitPlatformWorkerFactory : IWorkerFactory
{
    /// <summary>The environment variable naming a worker jar to use in place of the one Bobcat carries.</summary>
    public const string WorkerJarVariable = "BOBCAT_JUNIT_WORKER_JAR";

    internal const string WorkerJarResource = "bobcat-junit-worker.jar";

    private readonly IReadOnlyDictionary<string, string>? _environment;

    public JUnitPlatformWorkerFactory(JvmTestSuite suite, IReadOnlyDictionary<string, string>? environment = null)
    {
        Suite = suite;
        _environment = environment;
    }

    /// <summary>The suite every worker runs.</summary>
    public JvmTestSuite Suite { get; }

    /// <summary>
    /// The worker program. Null uses <c>BOBCAT_JUNIT_WORKER_JAR</c> when set, else the jar this
    /// assembly carries, built from <c>jvm/worker</c> in the Bobcat repository. The NuGet package always
    /// carries it; a Bobcat built where no JDK answered does not, and launching then fails naming what
    /// is missing (<see cref="ResolveWorkerJar"/>).
    /// </summary>
    public string? WorkerJar { get; init; }

    /// <summary>Environment for one worker, layered over the shared environment. See <see cref="MtpWorkerFactory.EnvironmentFor"/>.</summary>
    public Func<WorkerLaunchContext, IReadOnlyDictionary<string, string>>? EnvironmentFor { get; init; }

    /// <summary>Connection strings per worker, as <c>ConnectionStrings__{name}</c>. See <see cref="MtpWorkerFactory.ConnectionStrings"/>.</summary>
    public WorkerConnectionStrings? ConnectionStrings { get; init; }

    /// <summary>Invoked with a live worker immediately before it is forcibly killed. See <see cref="MtpWorkerFactory.OnBeforeKill"/>.</summary>
    public Func<WorkerKillContext, Task>? OnBeforeKill { get; init; }

    /// <summary>How long <see cref="OnBeforeKill"/> may run before the kill proceeds anyway.</summary>
    public TimeSpan BeforeKillTimeout { get; init; } = MtpWorkerClient.DefaultBeforeKillTimeout;

    public string Description => Suite.Name;

    /// <summary>
    /// A JUnit test's partition is its OUTERMOST class: a <c>@Nested</c> class shares its enclosing
    /// class's instance and fixtures, so it must run in the same JVM, and a spec class whose tests
    /// an engine registers dynamically is one partition however it is named.
    /// </summary>
    public Func<WorkerTest, string>? PartitionKey => OutermostClass;

    /// <summary>See <see cref="PartitionKey"/>.</summary>
    public static string OutermostClass(WorkerTest test)
    {
        if (test.TestClass is { Length: > 0 } type)
        {
            var nested = type.IndexOf('$');
            return nested > 0 ? type[..nested] : type;
        }

        return WorkPlan.ClassOf(test);
    }

    public async Task<IWorkerClient> Launch(WorkerLaunchContext context, CancellationToken ct = default)
        => await JUnitPlatformWorkerClient.Launch(
            Suite, ResolveWorkerJar(), WorkerEnvironment.Layer(context, _environment, ConnectionStrings, EnvironmentFor),
            ct, context, OnBeforeKill, BeforeKillTimeout);

    /// <summary>The worker jar this factory launches; see <see cref="WorkerJar"/>.</summary>
    public string ResolveWorkerJar()
    {
        var jar = WorkerJar
                  ?? (Environment.GetEnvironmentVariable(WorkerJarVariable) is { Length: > 0 } fromEnvironment ? fromEnvironment : null)
                  ?? JvmTestSuite.Extract(WorkerJarResource, WorkerJarResource);

        if (jar is null)
        {
            throw new InvalidOperationException(
                "This Bobcat.Supervisor does not carry the JUnit Platform worker (bobcat-junit-worker.jar): it was " +
                "built where no JDK answered, so jvm/worker was skipped. Use the NuGet package, which always carries " +
                $"it; or build Bobcat with JDK 17+ on the path (`./build.sh`); or point {WorkerJarVariable} or " +
                $"{nameof(WorkerJar)} at a bobcat-junit-worker.jar.");
        }

        if (!File.Exists(jar)) throw new FileNotFoundException($"The JUnit Platform worker jar {jar} does not exist.", jar);
        return Path.GetFullPath(jar);
    }
}
