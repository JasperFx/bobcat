namespace Bobcat.Supervisor.Progress;

/// <summary>
/// One step of a build script's procedure, declared up front or added later (bobcat#905): an id
/// unique within the progress at any depth, what a person reads, and optionally the
/// <c>BOBCAT_RUN_TAG</c> of the Bobcat run that carries out the step, which the console follows live.
/// </summary>
/// <param name="Id">
/// Letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, at most 100 characters. Anything else is
/// replaced with <c>-</c> on the way out (<see cref="ProgressReporter.StepIdFor"/>).
/// </param>
/// <param name="Title">What a person reads; the id when left out.</param>
/// <param name="RunTag">
/// The tag of the run that does this step's work. While the script reports nothing for the step, its
/// state and its "37 of 120" follow that run on the console.
/// </param>
/// <param name="Steps">Child steps. A step with children takes its state from them unless reported itself.</param>
public sealed record ProgressStep(
    string Id,
    string? Title = null,
    string? RunTag = null,
    IReadOnlyList<ProgressStep>? Steps = null);

/// <summary>The state a step is reported in (the contract's lower-case words on the wire).</summary>
public enum ProgressStepState
{
    Queued,
    Running,
    Done,
    Failed,
    Skipped
}

/// <summary>How a whole progress ended. Left out of a finish, the console derives it from the steps.</summary>
public enum ProgressFinish
{
    Done,
    Failed,
    Cancelled
}

/// <summary>Who a progress is, and where it is reported; every member is optional.</summary>
public sealed class ProgressOptions
{
    /// <summary>
    /// The progress id: lower-case letters, digits, <c>.</c>, <c>_</c> and <c>-</c>. Left out, the
    /// reporter mints one from the name, so it can report before any console has answered and a
    /// restart under the same id is safe.
    /// </summary>
    public string? Id { get; set; }

    /// <summary>The agent session it belongs to; <c>CLAUDE_CODE_SESSION_ID</c> by default.</summary>
    public string? Session { get; set; } = Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID") is { Length: > 0 } session
        ? session
        : null;

    /// <summary>The plan, with <see cref="Node"/>: the plan node it is for. Both or neither.</summary>
    public string? Plan { get; set; }

    /// <summary>The plan node, with <see cref="Plan"/>.</summary>
    public string? Node { get; set; }

    /// <summary><c>owner/name</c>; read from the working directory's checkout when left out.</summary>
    public string? Repository { get; set; }

    /// <summary>Who reports: the script's name.</summary>
    public string? By { get; set; }

    /// <summary>The steps, in order, declared with the start.</summary>
    public List<ProgressStep> Steps { get; } = [];

    /// <summary>
    /// Where to report. Left out, the same consoles runs are published to: <c>BOBCAT_MONITOR_URL</c>
    /// (a list), else <c>http://localhost:5525</c>, and none at all under <c>BOBCAT_MONITOR=0</c>.
    /// </summary>
    public IReadOnlyList<string>? Urls { get; set; }

    /// <summary>The ceiling on one request; a console slower than this is treated as absent.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Where the reporter says, once, that a console is not taking reports. Nowhere by default.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>For tests: the handler every request goes through.</summary>
    public HttpMessageHandler? Handler { get; set; }
}
