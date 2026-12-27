using Bobcat.Monitoring;

namespace Bobcat.Supervisor;

/// <summary>
/// What a repository's local commit-and-push gate runs (bobcat#729, design of record
/// <c>design/local-push-gates.md</c>): its test projects, the resource <see cref="Tracks"/> each
/// holds while it runs, and one CPU <see cref="WorkerBudget"/> across all of them. <see cref="Run"/>
/// builds once, preflights every track, then runs one <see cref="Supervisor"/> per
/// <see cref="GateUnit"/> — a (project, framework) pair — most work first, never two on one track,
/// never more workers than the budget.
/// </summary>
/// <remarks>
/// <para>
/// Written in C#, beside the targets that already configure each project, because the per-project
/// facts a gate needs — workers, lane isolation (<see cref="MtpWorkerFactory.ConnectionStrings"/>,
/// <see cref="MtpWorkerFactory.EnvironmentFor"/>), the retry policy — are delegates and provider
/// factories that neither MSBuild items nor traits can carry. A project keeps its own
/// <see cref="Supervisor"/> configuration through <see cref="GateProject.Supervise"/>; the gate
/// does not invent a second way to configure one, and adds no retry a project's own policy would
/// not make.
/// </para>
/// <para>
/// A scheduler above supervisors, not one supervisor over many hosts: partitioning, ledger
/// matching, stall handling and <see cref="RunReport"/> are all per host and right as they are.
/// </para>
/// </remarks>
public sealed class GateDeclaration
{
    private readonly List<GateProject> _projects = [];

    /// <summary>
    /// The resources units hold while they run. A unit runs only while it holds every track it
    /// names; tracks are exclusive (capacity 1) and run concurrently with each other.
    /// </summary>
    public List<Track> Tracks { get; } = [];

    /// <summary>
    /// Worker processes running at once, across every unit. Defaults to half the machine's
    /// cores, floor 1 — the clamp each repository's build already applied per supervisor, now one
    /// budget so four suites at "2 workers each" cannot put eight hosts on four cores. A unit that
    /// asks for more than the budget is clamped to it, never held back forever.
    /// </summary>
    public int WorkerBudget { get; set; } = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>Which target frameworks each project runs on. Newest only by default.</summary>
    public FrameworkSelection Frameworks { get; set; } = FrameworkSelection.Newest;

    /// <summary>The build configuration the test hosts are found under. <c>Debug</c> by default.</summary>
    public string Configuration { get; set; } = "Debug";

    /// <summary>
    /// What the default build step builds: a solution path, or null to build each declared
    /// project. A solution is built once with no <c>-f</c>, so each project in it builds its own
    /// target frameworks (bobcat#774); without one, each unit's project is built for that unit's
    /// framework. Every host then runs as built.
    /// </summary>
    public string? Solution { get; set; }

    /// <summary>
    /// The caller's promise that every host is already built for every framework the gate will
    /// run, so no build step runs. A missing host is then reported before anything launches.
    /// </summary>
    public bool SkipBuild { get; set; }

    /// <summary>
    /// A build step of the caller's own, in place of the default <c>dotnet build</c> — a Nuke
    /// target's <c>DotNetBuild</c>, say. Called once with the frameworks the gate will run; throw
    /// to fail the gate. Ignored when <see cref="SkipBuild"/> is set. The escape hatch when the
    /// default build is wrong for a repository: it builds the solution once without <c>-f</c>, so a
    /// solution that cannot build every project's frameworks in one go needs this.
    /// </summary>
    public Func<GateBuild, CancellationToken, Task>? Build { get; set; }

    /// <summary>
    /// What every unit's <see cref="Supervisor.RunTag"/> starts with: the unit publishes as
    /// <c>{RunTagPrefix}/{project}.{framework}</c> (bobcat#768). Defaults to the process's own
    /// <c>BOBCAT_RUN_TAG</c>, which is how a coordination plan's node becomes one run per unit
    /// under it; null when neither is set, and the units then publish untagged.
    /// </summary>
    public string? RunTagPrefix { get; set; } = Environment.GetEnvironmentVariable(MonitorRunInfo.RunTagVariable) is { Length: > 0 } tag
        ? tag
        : null;

    /// <summary>
    /// Publish every unit's run to the monitor targets <c>BOBCAT_MONITOR_URL</c> names. On by
    /// default — a gate is a real entry point, not a unit test — and each unit is its own run
    /// card, under its own tag. A probe that nobody answers costs one refused connection per unit.
    /// </summary>
    public bool PublishToMonitor { get; set; } = true;

    /// <summary>
    /// Where the gate reports its procedure (bobcat#905): when set, the gate adds its build and every
    /// unit as steps of this progress — under <see cref="ProgressParent"/> when given — each unit carrying
    /// its run tag so the console follows the unit's run live, and marks each running, done, failed or
    /// skipped as the gate goes. The script owns the reporter: it starts it, declares its own steps around
    /// the gate's, and finishes it. Null, the default, reports nothing.
    /// </summary>
    /// <remarks>
    /// A unit's step follows its run only when the run is tagged, so with no <see cref="RunTagPrefix"/>
    /// the gate tags its units under the progress id instead.
    /// </remarks>
    public Progress.ProgressReporter? Progress { get; set; }

    /// <summary>The step the gate's own steps go under, a step the script declared; the top level when null.</summary>
    public string? ProgressParent { get; set; }

    /// <summary>Where every unit's bracket goes instead of the real monitor. Tests substitute a sink.</summary>
    public IMonitorEventSink? MonitorSink { get; set; }

    /// <summary>Where the plan, progress and the report are written. The console by default.</summary>
    public Action<string> Log { get; set; } = Console.WriteLine;

    /// <summary>
    /// The gate's own record of how long each unit took, which is what orders the next run.
    /// Relative to the working directory; null keeps no record, and every run is then ordered as
    /// a first run. Written after every run, read before it; never committed by the gate.
    /// </summary>
    public string? DurationsPath { get; set; } = Path.Combine(".bobcat", "gate-durations.json");

    /// <summary>
    /// How a unit's worker factory is built when its project does not say
    /// (<see cref="GateProject.WorkerFactory"/>). Default: an <see cref="MtpWorkerFactory"/> over
    /// the built host.
    /// </summary>
    public Func<GateUnit, IWorkerFactory>? WorkerFactory { get; set; }

    /// <summary>
    /// Configuration applied to every unit's supervisor before its project's own
    /// (<see cref="GateProject.Supervise"/>) — stall thresholds, heartbeat, observers, a
    /// repository-wide retry policy. The project's hook runs after and wins.
    /// </summary>
    public Action<GateUnit, Supervisor>? Configure { get; set; }

    // ------------------------------------------------------------------ bobcat#989

    private readonly Dictionary<string, string> _notGated = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _countReasons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the gate checks that every test project in <see cref="TestProjectsIn"/> (else
    /// <see cref="Solution"/>) is declared or left out with a reason through <see cref="NotGated"/>
    /// (bobcat#989). <see cref="GateCheck.Off"/> by default, because a gate that runs a slice of the
    /// repository — one suite by name, the suites a change reaches — declares only that slice and
    /// would report every other project. Under <see cref="GateCheck.Fail"/> a finding aborts the
    /// gate before the build, exit code 2.
    /// </summary>
    public GateCheck UngatedProjects { get; set; } = GateCheck.Off;

    /// <summary>
    /// The solution (<c>.sln</c> or <c>.slnx</c>) or directory whose test projects
    /// <see cref="UngatedProjects"/> sets against the declaration. Null, the default, reads
    /// <see cref="Solution"/>; with neither, the check cannot run and says so.
    /// </summary>
    public string? TestProjectsIn { get; set; }

    /// <summary>
    /// Which project files are test projects, for <see cref="UngatedProjects"/>. Defaults to
    /// <see cref="GateCoverage.LooksLikeTestProject"/>, which reads the project file alone; replace
    /// it when test projects take their framework from a props file the project file does not name.
    /// </summary>
    public Func<string, bool> IsTestProject { get; set; } = GateCoverage.LooksLikeTestProject;

    /// <summary>The test projects left out of the gate on purpose, by name, with the reason each was given.</summary>
    public IReadOnlyDictionary<string, string> NotGatedProjects => _notGated;

    /// <summary>
    /// Leave a test project out of the gate on purpose (bobcat#989): <paramref name="project"/> is
    /// its name (the project file's name without the extension) and <paramref name="reason"/> is
    /// what the report shows for it — the workflow it runs in instead, or why it runs nowhere.
    /// </summary>
    public GateDeclaration NotGated(string project, string reason)
    {
        if (string.IsNullOrWhiteSpace(project)) throw new ArgumentException("Name the project.", nameof(project));
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException($"Say why {project} is left out of the gate: the report shows the reason.", nameof(reason));
        if (_projects.Any(p => p.Name.Equals(project, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Project '{project}' is declared, so it cannot also be left out of the gate.", nameof(project));

        _notGated[project.Trim()] = reason.Trim();
        return this;
    }

    /// <summary>
    /// Whether the gate compares each unit's test counts with its last recorded run (bobcat#989):
    /// a unit whose discovered count fell by more than <see cref="DiscoveredDropTolerance"/>, whose
    /// skipped count rose by more than <see cref="SkippedRiseTolerance"/>, or that ran no test at
    /// all is reported unless <see cref="ExplainCountChange"/> gave a reason.
    /// <see cref="GateCheck.Warn"/> by default, which reports and leaves the exit code alone;
    /// <see cref="GateCheck.Fail"/> makes an unexplained change fail the gate (exit code at least 1).
    /// </summary>
    public GateCheck CountChanges { get; set; } = GateCheck.Warn;

    /// <summary>
    /// The gate's record of each unit's last counts, relative to the working directory; null keeps
    /// no record, and only a unit that runs nothing is then reported. Written after every run.
    /// Under <see cref="GateCheck.Fail"/> a unit with an unexplained change keeps its old record, so
    /// running the gate again does not turn it green.
    /// </summary>
    public string? CountsPath { get; set; } = Path.Combine(".bobcat", "gate-counts.json");

    /// <summary>How many fewer tests a unit may discover than last time before it is reported. Zero by default.</summary>
    public int DiscoveredDropTolerance { get; set; }

    /// <summary>How many more tests a unit may skip than last time before it is reported. Zero by default.</summary>
    public int SkippedRiseTolerance { get; set; }

    /// <summary>The reasons given for count changes, by project or unit name.</summary>
    public IReadOnlyDictionary<string, string> CountChangeReasons => _countReasons;

    /// <summary>
    /// Say why a unit's counts move in this run (bobcat#989): <paramref name="projectOrUnit"/> is a
    /// project name (every framework) or a unit name (<c>{project}.{framework}</c>), and
    /// <paramref name="reason"/> is what the report shows beside the change. The change is then
    /// explained: it never fails the gate, and the record moves to the new counts. A reason for a
    /// unit whose counts did not move is reported as unused, so it can be removed.
    /// </summary>
    public GateDeclaration ExplainCountChange(string projectOrUnit, string reason)
    {
        if (string.IsNullOrWhiteSpace(projectOrUnit)) throw new ArgumentException("Name the project or unit.", nameof(projectOrUnit));
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Give the reason the report shows.", nameof(reason));

        _countReasons[projectOrUnit.Trim()] = reason.Trim();
        return this;
    }

    /// <summary>The reason given for <paramref name="unit"/>'s counts moving: its own, else its project's.</summary>
    internal string? CountReasonFor(GateUnit unit)
        => _countReasons.TryGetValue(unit.Name, out var own) ? own
            : _countReasons.TryGetValue(unit.Project.Name, out var project) ? project
            : null;

    /// <summary>The declared projects, in declaration order.</summary>
    public IReadOnlyList<GateProject> Projects => _projects;

    /// <summary>
    /// Declare a test project. <paramref name="path"/> is its <c>.csproj</c>, or the directory
    /// holding one; <paramref name="workers"/> is the lanes its supervisor runs, the same number
    /// the repository's CI target gives it.
    /// </summary>
    public GateProject Project(string path, int workers = 1)
    {
        var project = new GateProject(path, workers);

        if (_projects.Any(p => p.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Project '{project.Name}' is declared twice.", nameof(path));
        if (_notGated.ContainsKey(project.Name))
            throw new ArgumentException($"Project '{project.Name}' is left out of the gate with NotGated, so it cannot also be declared.", nameof(path));

        _projects.Add(project);
        return project;
    }

    /// <summary>
    /// Declare a JVM test suite (bobcat#982): its units run under a <see cref="JUnitPlatformWorkerFactory"/>
    /// unless the project says otherwise with <see cref="GateProject.LaunchingWith"/>. Its framework is
    /// <c>jvm</c> unless <see cref="GateProject.Targeting"/> names another (<c>jvm25</c>), and the
    /// gate's build runs <see cref="JvmTestSuite.Build"/> after the .NET build.
    /// </summary>
    public GateProject Jvm(JvmTestSuite suite, int workers = 1)
    {
        var project = new GateProject(suite, workers);

        if (_projects.Any(p => p.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Project '{project.Name}' is declared twice.", nameof(suite));

        _projects.Add(project);
        return project;
    }

    /// <summary>
    /// Declare a project of a Gradle build as a JVM suite: <see cref="JvmTestSuite.Gradle"/>, which
    /// writes the test classpath through Bobcat's init script with no change to the build.
    /// </summary>
    /// <param name="rootDirectory">The directory holding <c>gradlew</c>.</param>
    /// <param name="project">The project's Gradle path: <c>:</c> for the root project, <c>:core</c> for a subproject.</param>
    /// <param name="workers">The lanes its supervisor runs.</param>
    /// <param name="configure">Shapes the suite before it is declared: JVM arguments, system properties, the JDK.</param>
    public GateProject Gradle(string rootDirectory, string project = ":", int workers = 1, Action<JvmTestSuite>? configure = null)
    {
        var suite = JvmTestSuite.Gradle(rootDirectory, project);
        configure?.Invoke(suite);
        return Jvm(suite, workers);
    }

    /// <summary>
    /// The units this declaration runs, in declaration order — one per selected framework per
    /// project. Resolving them reads each project file for its frameworks and binds track names,
    /// so a track nobody declared is an error here rather than a unit that waits forever.
    /// </summary>
    public IReadOnlyList<GateUnit> Units()
    {
        var tracks = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in Tracks)
        {
            if (!tracks.TryAdd(track.Name, track))
                throw new InvalidOperationException($"Track '{track.Name}' is declared twice.");
        }

        var units = new List<GateUnit>();
        foreach (var project in _projects)
        {
            var held = project.Tracks.Select(name => tracks.TryGetValue(name, out var track)
                ? track
                : throw new InvalidOperationException(
                    $"Project '{project.Name}' names track '{name}', which the gate does not declare. " +
                    $"Declared: {(tracks.Count == 0 ? "(none)" : string.Join(", ", tracks.Keys))}.")).ToArray();

            var declared = project.DeclaredFrameworks;
            if (declared.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Project '{project.Name}' declares no target framework the gate can read from {project.Path}. " +
                    "Name them with .Targeting(...).");
            }

            foreach (var framework in Frameworks.Select(declared))
            {
                units.Add(new GateUnit(project, framework, held, project.Workers,
                    project.JvmSuite?.ClasspathFile ?? GateUnit.ExecutableFor(project, Configuration, framework)));
            }
        }

        return units;
    }

    /// <summary>Run the gate. See <see cref="Gate.Run"/>.</summary>
    public Task<GateResults> Run(CancellationToken ct = default) => new Gate(this).Run(ct);
}

/// <summary>
/// One declared test project and what its supervisor needs. Built by
/// <see cref="GateDeclaration.Project"/>; the fluent members return the project so a declaration
/// reads as one line per project.
/// </summary>
public sealed class GateProject
{
    private readonly List<string> _tracks = [];
    private IReadOnlyList<string>? _frameworks;

    internal GateProject(JvmTestSuite suite, int workers)
    {
        if (workers < 1) throw new ArgumentOutOfRangeException(nameof(workers), "A project runs on at least one worker.");

        JvmSuite = suite;
        Directory = suite.WorkingDirectory ?? System.IO.Path.GetDirectoryName(suite.ClasspathFile)!;
        Path = Directory;
        Name = suite.Name;
        Workers = workers;
        _frameworks = [JvmFramework];
    }

    /// <summary>The framework a JVM suite's units run on unless <see cref="Targeting"/> names another.</summary>
    public const string JvmFramework = "jvm";

    internal GateProject(string path, int workers)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A project needs a path.", nameof(path));
        if (workers < 1) throw new ArgumentOutOfRangeException(nameof(workers), "A project runs on at least one worker.");

        var full = System.IO.Path.GetFullPath(path);
        if (System.IO.Directory.Exists(full))
        {
            var candidates = System.IO.Directory.GetFiles(full, "*.csproj");
            full = candidates.Length == 1
                ? candidates[0]
                : System.IO.Path.Combine(full, System.IO.Path.GetFileName(full.TrimEnd(System.IO.Path.DirectorySeparatorChar)) + ".csproj");
        }

        Path = full;
        Name = System.IO.Path.GetFileNameWithoutExtension(full);
        Directory = System.IO.Path.GetDirectoryName(full)!;
        Workers = workers;
    }

    /// <summary>The project file, as a full path; a JVM suite's directory.</summary>
    public string Path { get; }

    /// <summary>The JVM suite this project is, or null for a .NET test project (bobcat#982).</summary>
    public JvmTestSuite? JvmSuite { get; }

    /// <summary>True for a JVM suite, whose units run under a <see cref="JUnitPlatformWorkerFactory"/>.</summary>
    public bool IsJvm => JvmSuite is not null;

    /// <summary>The project's name: its file name without the extension, which is also the host's.</summary>
    public string Name { get; }

    /// <summary>The directory the host is built under.</summary>
    public string Directory { get; }

    /// <summary>Lanes its supervisor runs, before the gate's budget clamps it.</summary>
    public int Workers { get; set; }

    /// <summary>The tracks this project holds while it runs, by name.</summary>
    public IReadOnlyList<string> Tracks => _tracks;

    /// <summary>
    /// The frameworks the project targets: what <see cref="Targeting"/> declared, else what its
    /// project file says.
    /// </summary>
    public IReadOnlyList<string> DeclaredFrameworks => _frameworks ??= TargetFrameworks.Declared(Path);

    /// <summary>
    /// This project's worker factory, when the default will not do: an <see cref="MtpWorkerFactory"/>
    /// over the host, or a <see cref="JUnitPlatformWorkerFactory"/> over a JVM suite.
    /// </summary>
    public Func<GateUnit, IWorkerFactory>? WorkerFactory { get; set; }

    /// <summary>This project's supervisor configuration. See <see cref="Supervise"/>.</summary>
    public Action<GateUnit, Supervisor>? Configure { get; set; }

    /// <summary>Hold these tracks while running. A project with none is limited only by the budget.</summary>
    public GateProject On(params string[] tracks)
    {
        foreach (var track in tracks)
        {
            if (string.IsNullOrWhiteSpace(track)) throw new ArgumentException("A track name is empty.", nameof(tracks));
            if (!_tracks.Contains(track, StringComparer.OrdinalIgnoreCase)) _tracks.Add(track);
        }

        return this;
    }

    /// <summary>Declare the frameworks instead of reading them from the project file.</summary>
    public GateProject Targeting(params string[] frameworks)
    {
        if (frameworks.Length == 0) throw new ArgumentException("Name at least one framework.", nameof(frameworks));
        _frameworks = frameworks.Select(f => f.Trim()).ToArray();
        return this;
    }

    /// <summary>
    /// Configure this project's supervisor the way its CI target does — the retry budget and
    /// policy, <see cref="Supervisor.TestFilter"/>, stall and heartbeat settings, known test
    /// durations. Runs after the gate's own defaults and after <see cref="GateDeclaration.Configure"/>,
    /// so it wins; only <see cref="Supervisor.MaxParallelWorkers"/> is the gate's, re-applied
    /// afterwards from the budget.
    /// </summary>
    public GateProject Supervise(Action<GateUnit, Supervisor> configure)
    {
        Configure = configure;
        return this;
    }

    /// <summary>Launch this project's workers through <paramref name="factory"/> — lane connection strings, a kill hook.</summary>
    public GateProject LaunchingWith(Func<GateUnit, IWorkerFactory> factory)
    {
        WorkerFactory = factory;
        return this;
    }

    public override string ToString() => Name;
}

/// <summary>
/// What the gate schedules: one project on one framework, holding its tracks, running on its
/// workers (as declared — the gate clamps to the budget when it starts the unit).
/// </summary>
public sealed record GateUnit(
    GateProject Project,
    string Framework,
    IReadOnlyList<Track> Tracks,
    int Workers,
    string Executable)
{
    /// <summary><c>{project}.{framework}</c> — the unit's name in the plan, the report, and its run tag.</summary>
    public string Name => $"{Project.Name}.{Framework}";

    /// <summary>The run tag this unit publishes under for <paramref name="prefix"/>, or null for none.</summary>
    public string? RunTagUnder(string? prefix) => prefix is null ? null : $"{prefix}/{Name}";

    /// <summary>
    /// What the unit runs: the test host for a .NET project, the test classpath file for a JVM suite
    /// (bobcat#982). The gate checks it exists after the build.
    /// </summary>
    public string Executable { get; init; } = Executable;

    /// <summary>
    /// Where the SDK puts the host: <c>{project dir}/bin/{configuration}/{framework}/{project}</c>,
    /// with <c>.exe</c> on Windows — the same convention every repository's build resolves.
    /// </summary>
    public static string ExecutableFor(GateProject project, string configuration, string framework)
    {
        var host = Path.Combine(project.Directory, "bin", configuration, framework, project.Name);
        return OperatingSystem.IsWindows() ? host + ".exe" : host;
    }

    public override string ToString() => Name;
}

/// <summary>What the default build step, or a caller's <see cref="GateDeclaration.Build"/>, is asked to build.</summary>
/// <param name="Solution">The solution the declaration named, or null to build each project.</param>
/// <param name="Projects">The projects the gate runs, in declaration order.</param>
/// <param name="Frameworks">The frameworks the gate runs, newest first.</param>
/// <param name="Configuration">The build configuration the hosts are found under.</param>
public sealed record GateBuild(
    string? Solution,
    IReadOnlyList<GateProject> Projects,
    IReadOnlyList<string> Frameworks,
    string Configuration);
