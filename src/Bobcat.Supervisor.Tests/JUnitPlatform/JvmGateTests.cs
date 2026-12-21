using System.Data.Common;
using Bobcat.Monitoring;
using Bobcat.Resilience;
using Shouldly;

namespace Bobcat.Supervisor.Tests.JUnitPlatform;

/// <summary>
/// A JVM suite as a gate unit (bobcat#982): declared from its Gradle build, built by the gate through
/// Bobcat's init script, run under a <see cref="JUnitPlatformWorkerFactory"/> by default, and published
/// under its own run tag like any unit.
/// </summary>
[Collection("supervisor-monitor-env")]
public class JvmGateTests
{
    private sealed class RecordingSink : IMonitorEventSink
    {
        private readonly List<MonitorEvent> _events = [];

        public void Post(MonitorEvent @event)
        {
            lock (_events) _events.Add(@event);
        }

        public IReadOnlyList<MonitorEvent> Events
        {
            get { lock (_events) return _events.ToArray(); }
        }
    }

    [Fact]
    public void a_gradle_project_is_a_unit_on_the_jvm_framework_whose_host_is_its_classpath_file()
    {
        var gate = new GateDeclaration();
        var project = gate.Gradle(JvmSample.JvmDirectory, ":sample-suite", workers: 2);

        project.IsJvm.ShouldBeTrue();
        project.Name.ShouldBe("sample-suite");

        var unit = gate.Units().ShouldHaveSingleItem();
        unit.Framework.ShouldBe(GateProject.JvmFramework);
        unit.Name.ShouldBe("sample-suite.jvm");
        unit.Executable.ShouldBe(Path.Combine(JvmSample.JvmDirectory, "sample-suite", "build", "bobcat", JvmTestSuite.ClasspathFileName));
        unit.RunTagUnder("plan/node").ShouldBe("plan/node/sample-suite.jvm");

        // The .NET build steps leave a JVM unit to its own build.
        Gate.DefaultBuildSteps(null, [unit]).ShouldBeEmpty();

        var build = project.JvmSuite!.Build.ShouldNotBeNull();
        build.Arguments.ShouldContain(":sample-suite:" + JvmTestSuite.ClasspathTask);
        build.Arguments.ShouldContain(JvmTestSuite.InitScriptPath());
    }

    [Fact]
    public void a_jvm_unit_can_name_its_jdk_as_its_framework()
    {
        var gate = new GateDeclaration();
        gate.Gradle(JvmSample.JvmDirectory, ":sample-suite").Targeting("jvm25");

        gate.Units().ShouldHaveSingleItem().Name.ShouldBe("sample-suite.jvm25");
    }

    private sealed class NoProvider : DbProviderFactory;

    /// <summary>The declaration docs/jvm-test-suites.md shows.</summary>
    [Fact]
    public void the_gate_the_docs_show_gives_each_lane_its_own_database()
    {
        var lanes = LaneDatabases.Postgres(new NoProvider(), // NpgsqlFactory.Instance in a real gate
            "Host=localhost;Port=15432;Database=postgres;Username=postgres;Password=postgres", prefix: "marten_w");
        var root = JvmSample.JvmDirectory;                    // the JVM repository, holding gradlew

        // #region jvm-gate
        var gate = new GateDeclaration
        {
            Tracks = { Track.Listening("postgres", "localhost", 15432) }
        };

        gate.Gradle(root, ":sample-suite", workers: 2, suite =>
            {
                // What the build's tasks.test { } set: the supervisor runs its own JVMs, not that task.
                suite.JvmArguments.Add("-Xmx1g");
                suite.SystemProperties["spike.pg"] = "";
            })
            .On("postgres")
            .Supervise((_, supervisor) =>
            {
                supervisor.RetryBudget = new RetryBudget { MaxAttemptsPerTest = 3 };
                supervisor.StallThreshold = TimeSpan.FromMinutes(5);
                supervisor.HeartbeatInterval = TimeSpan.FromSeconds(30);
            })
            .LaunchingWith(unit => new JUnitPlatformWorkerFactory(unit.Project.JvmSuite!)
            {
                // The lane's own database, by environment variable, as a .NET lane gets its own.
                EnvironmentFor = worker => new Dictionary<string, string>
                {
                    ["MARTEN_TESTING_DATABASE"] = lanes.DatabaseFor(worker.Lane)
                }
            });
        // #endregion jvm-gate

        var unit = gate.Units().ShouldHaveSingleItem();
        var factory = unit.Project.WorkerFactory!(unit).ShouldBeOfType<JUnitPlatformWorkerFactory>();
        factory.EnvironmentFor!(new WorkerLaunchContext(1, WorkerPurpose.Lane))["MARTEN_TESTING_DATABASE"].ShouldBe("marten_w1");
        factory.Suite.JvmArguments.ShouldBe(["-Xmx1g"]);
    }

    /// <summary>The bare supervisor host docs/jvm-test-suites.md shows; compiled, run by the tests above in parts.</summary>
    private static async Task<int> supervisorHost(string root)
    {
        // #region jvm-supervisor-host
        var suite = JvmTestSuite.Gradle(root, ":core");
        await suite.RunBuild(Console.WriteLine);   // gradlew -q -I <Bobcat's init script> :core:bobcatTestClasspath

        var supervisor = new Supervisor(new JUnitPlatformWorkerFactory(suite))
        {
            MaxParallelWorkers = 2,
            RetryBudget = new RetryBudget { MaxAttemptsPerTest = 3 },
            StallThreshold = TimeSpan.FromMinutes(5),
            HeartbeatInterval = TimeSpan.FromSeconds(30)
        };

        var results = await supervisor.Run();
        Console.WriteLine(RunReport.ToText(results));
        return results.ExitCode;
        // #endregion jvm-supervisor-host
    }

    [Fact]
    public async Task a_jvm_unit_with_no_worker_jar_aborts_the_gate_by_name_before_anything_runs()
    {
        // A Bobcat built without a JDK carries no worker; the gate must say so, never run nothing and pass.
        var scratch = JvmSample.ScratchDirectory();
        var classpath = Path.Combine(scratch, JvmTestSuite.ClasspathFileName);
        await File.WriteAllTextAsync(classpath, "");
        var missing = Path.Combine(scratch, "bobcat-junit-worker.jar");
        var log = new List<string>();

        var gate = new GateDeclaration
        {
            SkipBuild = true,
            PublishToMonitor = false,
            DurationsPath = null,
            Log = line => { lock (log) log.Add(line); }
        };
        gate.Jvm(new JvmTestSuite("no-worker", classpath))
            .LaunchingWith(unit => new JUnitPlatformWorkerFactory(unit.Project.JvmSuite!) { WorkerJar = missing });

        var results = await gate.Run();

        results.ExitCode.ShouldBe(2);
        results.AbortReason.ShouldNotBeNull();
        results.AbortReason.ShouldContain("no-worker.jvm");
        results.AbortReason.ShouldContain(missing);
        results.NotRun.ShouldHaveSingleItem();
    }

    [JvmFact]
    public async Task the_gate_builds_and_runs_a_gradle_suite_and_publishes_it_under_its_unit_tag()
    {
        await JvmSample.Built();
        var sink = new RecordingSink();
        var log = new List<string>();

        var gate = new GateDeclaration
        {
            RunTagPrefix = "jvm-phase-1/bobcat-junit-worker",
            MonitorSink = sink,
            DurationsPath = null,
            Log = line => { lock (log) log.Add(line); }
        };

        gate.Gradle(JvmSample.JvmDirectory, ":sample-suite", workers: 2)
            .Supervise((_, supervisor) =>
                supervisor.TestFilter = test => test.TestClass is "bobcat.sample.Passing" or "bobcat.sample.Outer" or "bobcat.sample.Outer$Inner");

        var results = await gate.Run();

        results.ExitCode.ShouldBe(0, string.Join(Environment.NewLine, log));
        var unit = results.Units.ShouldHaveSingleItem();
        unit.Results.ShouldNotBeNull().Tests.Count.ShouldBe(5);
        log.ShouldContain(line => line.Contains(":sample-suite:" + JvmTestSuite.ClasspathTask));

        var started = sink.Events.OfType<RunStarted>().ShouldHaveSingleItem();
        started.Tag.ShouldBe("jvm-phase-1/bobcat-junit-worker/sample-suite.jvm");
    }
}
