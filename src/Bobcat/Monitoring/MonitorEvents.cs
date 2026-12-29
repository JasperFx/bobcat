using System.Text.Json.Serialization;

namespace Bobcat.Monitoring;

/// <summary>
/// Client-side mirrors of the Bobcat.Console ingestion contracts
/// (src/Bobcat.Console/Contracts/MonitorEvents.cs). The wire shape — snake_case type
/// discriminator plus camelCase fields — is the contract, deliberately not a shared assembly:
/// Bobcat must stay free of the monitor's Wolverine stack, and the monitor must never be a
/// dependency of the thing it watches. A round-trip test in Bobcat.Console.Tests keeps the two
/// sides honest.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RunStarted), "run_started")]
[JsonDerivedType(typeof(RunHeartbeat), "run_heartbeat")]
[JsonDerivedType(typeof(RunFinished), "run_finished")]
[JsonDerivedType(typeof(ScenarioStarted), "scenario_started")]
[JsonDerivedType(typeof(ScenarioFinished), "scenario_finished")]
[JsonDerivedType(typeof(RetryScheduled), "retry_scheduled")]
[JsonDerivedType(typeof(StepStarted), "step_started")]
[JsonDerivedType(typeof(StepFinished), "step_finished")]
[JsonDerivedType(typeof(StepProgress), "step_progress")]
[JsonDerivedType(typeof(LaneStarted), "lane_started")]
[JsonDerivedType(typeof(LaneFinished), "lane_finished")]
[JsonDerivedType(typeof(ResourceRecycled), "resource_recycled")]
[JsonDerivedType(typeof(WorkerFaulted), "worker_faulted")]
[JsonDerivedType(typeof(WorkerStarted), "worker_started")]
[JsonDerivedType(typeof(TestStalled), "test_stalled")]
[JsonDerivedType(typeof(TestStarted), "test_started")]
[JsonDerivedType(typeof(TestFinished), "test_finished")]
[JsonDerivedType(typeof(RunProgress), "run_progress")]
[JsonDerivedType(typeof(TrackHealed), "track_healed")]
public abstract record MonitorEvent(Guid RunId);

public record RunStarted(
    Guid RunId,
    string Suite,
    string Repository,
    string? Branch,
    string Mode,
    DateTimeOffset StartedAt,
    int? TotalScenarios,
    // An opaque correlation tag from BOBCAT_RUN_TAG, passed through verbatim and never
    // interpreted here — an external tool (a ticket id, a coordination plan node) uses it to
    // find this run among the rest. Optional and additive: old publishers simply omit it.
    string? Tag = null,
    // The agent session that launched this run, from CLAUDE_CODE_SESSION_ID (issue #389). Opaque
    // exactly like Tag: stored and echoed, never interpreted. It exists because the alternatives
    // for joining a run to an agent are both weak — a plan node tag only covers runs something
    // tagged, and matching a working tree is ambiguous precisely when two agents share a checkout,
    // which is the case worth seeing. Null when the run was not launched from a session.
    string? Session = null,
    // The monitor command that asked for this run, from BOBCAT_RUN_COMMAND (issue #392) — the
    // resident runner's command id. Opaque like Tag and Session: stored, echoed, never
    // interpreted, and it exists so a viewer can follow its own button press to the run it
    // produced. Independent of Tag rather than a reuse of it: the tag says what work a run speaks
    // for, the command says which request produced it, and a commanded run routinely has both.
    // Null when no command asked, which is every run started any other way.
    string? Command = null) : MonitorEvent(RunId);

public record RunHeartbeat(Guid RunId, DateTimeOffset At) : MonitorEvent(RunId);

public record RunFinished(
    Guid RunId,
    int ExitCode,
    int Passed,
    int Failed,
    int PassedOnRetry,
    int Indeterminate,
    DateTimeOffset FinishedAt,
    // Acceptance specs that failed outside strict mode (bobcat#545): counted in neither Passed nor
    // Failed, and never the reason for a non-zero ExitCode. Null from an older publisher or a
    // publisher that does not know (the supervisor sees a skip). Optional and additive.
    int? AcceptanceFailing = null,
    // Tests the framework skipped (bobcat#655), counted in neither Passed nor Failed. Null from an
    // older publisher, and from the in-process bracket, which never sees a skipped test open a
    // scenario. Optional and additive.
    int? Skipped = null,
    // Events the publisher dropped under backpressure on the way to THIS console (bobcat#767),
    // stamped per target by MonitorPublisher.PostTerminal — so a reader knows its per-test fold
    // may be short while these counts are the complete ones. Null from an older publisher and
    // when nothing was dropped. Optional and additive.
    int? DroppedEvents = null) : MonitorEvent(RunId);

public record ScenarioStarted(
    Guid RunId,
    string Uid,
    string Feature,
    string Scenario,
    int Attempt,
    DateTimeOffset At,
    // How many steps this attempt will run — known up front because the plan is built before
    // the scenario is announced. Null from a publisher that predates it. Optional and additive.
    int? TotalSteps = null,
    // What the scenario SAYS it does, in order, before a line of it has run (issue #304): a
    // marker-comment test's narrative, which is known at compile time and reaches the viewer
    // here rather than as steps, because publishing it as StepStarted would be claiming it ran.
    // Null from a publisher that predates it, and from a scenario that declares nothing.
    IReadOnlyList<DeclaredStepInfo>? DeclaredSteps = null,
    // Every step the scenario is GOING to take, in source order — what a preview shows, and what
    // lets a watcher render the steps an aborted scenario never reached instead of them simply
    // vanishing. Known before the run because it is a compile-time fact (Bobcat.PlannedSteps).
    // Null from a publisher that predates it, and from a scenario with no plan behind it.
    IReadOnlyList<PlannedStepInfo>? PlannedSteps = null,
    // The method's spec identity when this scenario is one row of a data-driven specification
    // (bobcat#569): Uid is then the row's own identity, "{Feature}/{Scenario} (amount: 100)" or
    // "... [label]", and this is the "{Feature}/{Scenario}" the Event Model knows. A consumer folds
    // rows under it without parsing Uid. Null for a scenario that is not a row, and from an older
    // publisher. Optional and additive.
    string? ParentSpecId = null) : MonitorEvent(RunId);

/// <summary>
/// One step a scenario plans to take, on the wire.
/// </summary>
/// <param name="Keyword">Given / When / Then, or empty for a step that spells no keyword.</param>
/// <param name="Template">
/// The step text with its placeholders UNRESOLVED. At plan time no argument has been evaluated, and
/// filling them in would describe a run that has not happened.
/// </param>
/// <param name="Grammar">The step method this call binds to, as <c>Type.Method</c>.</param>
/// <param name="DeclaredStepNumber">
/// 1-based index into <see cref="ScenarioStarted.DeclaredSteps"/> of the marker comment this step
/// sits under, or null.
/// </param>
/// <param name="Line">
/// 1-based source line of the call site (bobcat#810), so a viewer can put the plan and the marker
/// comments in the order the test wrote them, as the console does. Null from an older publisher.
/// </param>
public record PlannedStepInfo(string Keyword, string Template, string Grammar, int? DeclaredStepNumber = null, int? Line = null);

/// <summary>
/// One step a scenario declared — a marker comment, on the wire (issue #304).
/// </summary>
/// <remarks>
/// Deliberately carries no status, duration or id. A declared step is a claim about the test's
/// narrative, not a report of anything that happened; what ran attaches to it through
/// <see cref="StepStarted.DeclaredStepNumber"/>.
/// </remarks>
/// <param name="Line">
/// 1-based source line of the comment (bobcat#810): where it sits among the planned steps, which a
/// helper called before the first comment needs to be shown before it. Null from an older publisher.
/// </param>
public record DeclaredStepInfo(string Keyword, string Text, int? Line = null);

public record ScenarioFinished(
    Guid RunId,
    // The spec identity {Feature}/{Scenario} — the same string SpecNodeMapping.Uid produces and
    // the retry budget keys on, and the Identity a design-time SpecificationDescriptor carries
    // (issue #106) — so run evidence joins the Event Model without a mapping table.
    string Uid,
    string Outcome,
    int Attempts,
    long DurationMs,
    string? ErrorMessage,
    // CLR types the scenario observably touched — commands dispatched, events appended or
    // emitted, aggregates arranged, messages sent, read models loaded — in first-touch order,
    // deduplicated (issue #107). Observed, never asserted; null from an older publisher or a
    // scenario that recorded nothing. Optional and additive.
    IReadOnlyList<TouchedType>? TouchedTypes = null,
    // When the scenario finished — the stamp a consumer uses to age this evidence. Null from an
    // older publisher. Optional and additive.
    DateTimeOffset? At = null,
    // The scenario's reports (issue #408) — accounts of the whole scenario as cell grids, not any
    // one step's claim. Already filtered by visibility, so a passing scenario carries none unless
    // the run asked for verbose. Null from an older publisher or a scenario that reported nothing.
    // Optional and additive.
    IReadOnlyList<ScenarioReportInfo>? Reports = null,
    // What the scenario's steps cost, top-level steps summed (issue #466), next to DurationMs,
    // which is the whole bracket. The difference is time no step owns. Always sent now;
    // null from an older publisher (including the removed Gherkin runner), which means "not
    // measured", never zero. Optional and additive.
    long? StepsMs = null,
    // The method's spec identity when this scenario is one row of a data-driven specification
    // (bobcat#569) — see ScenarioStarted.ParentSpecId. Null for a scenario that is not a row, and
    // from an older publisher. Optional and additive.
    string? ParentSpecId = null,
    // What SpecLog.Write recorded (bobcat#547), one entry per step that logged (StepId) and one
    // with a null StepId for lines written between steps. Here rather than on StepFinished because
    // logs are latched like reports — written for a failed scenario, or a verbose run — and the
    // verdict is only known at the close. Null when nothing is visible. Optional and additive.
    IReadOnlyList<StepLogInfo>? Logs = null,
    // Failure evidence (issue #571): a reference to each attachment the scenario kept — latched like
    // Reports, so a passing scenario carries none unless the run was verbose. Never the bytes. Null
    // from an older publisher or a scenario that attached nothing. Optional and additive.
    IReadOnlyList<ScenarioAttachmentInfo>? Attachments = null,
    // Attachments past the per-scenario cap, counted rather than kept ("…and N more"). Null when
    // none were dropped. Optional and additive.
    int? SuppressedAttachments = null,
    // The specification's lifecycle (bobcat#545): "Acceptance", or null for the default, Regression.
    // A failing Acceptance spec arrives with Outcome "AcceptanceFailing" (never "Failed") outside
    // strict mode -- recorded in full, not failing the build; a passing one ("CleanPass" with this
    // set) is ready to promote to Regression. Null from an older publisher. Optional and additive.
    string? Lifecycle = null,
    // The seed each AnyHistory rule that broke failed on (bobcat#1036), so a viewer can show it beside
    // the failure and say how to replay it. Null when no rule broke, and from an older publisher.
    // Optional and additive.
    IReadOnlyList<HistorySeedInfo>? HistorySeeds = null) : MonitorEvent(RunId);

/// <summary>An <c>AnyHistory</c> rule that broke, and the seed whose history broke it (bobcat#1036).</summary>
public record HistorySeedInfo(string Rule, int Seed);

/// <summary>
/// The log lines one step wrote through <c>SpecLog.Write</c> (bobcat#547), or the scenario's own
/// lines when <see cref="StepId"/> is null. <see cref="Suppressed"/> counts the lines past the
/// per-step cap that were not kept, so a consumer says "…and N more" rather than truncating
/// silently.
/// </summary>
public record StepLogInfo(string? StepId, IReadOnlyList<string> Lines, int Suppressed);

/// <summary>
/// A reference to one attachment on the wire (issue #571) — never its bytes.
/// </summary>
/// <param name="Size">Bytes.</param>
/// <param name="Path">
/// The absolute path of the file beside the results file, or null when the run wrote no results
/// file (the attachment went to the test platform instead) or the bytes were omitted.
/// </param>
/// <param name="StepId">The step it hangs on — <c>StepStarted.StepId</c> — or null for the scenario.</param>
/// <param name="Omitted">Why the bytes were not kept (over the size cap), or null.</param>
public record ScenarioAttachmentInfo(
    string Name,
    string MediaType,
    long Size,
    string? Path = null,
    string? StepId = null,
    string? Omitted = null);

/// <summary>
/// One scenario report on the wire (issue #408): a titled grid of cells describing what the
/// scenario's system actually did, as opposed to whether it matched.
/// </summary>
/// <remarks>
/// <para>
/// <b>It carries <see cref="StepCell"/>, not a sibling cell record.</b> There is one cell shape on
/// this wire and a consumer already knows how to read it — including the rule that a cell says
/// exactly one thing, so a report's ordinary informational cell arrives with
/// <see cref="StepCell.Value"/> set and its pair null (issue #396), which is also how a reader
/// tells it from a cell that was judged.
/// </para>
/// <para>
/// <b><see cref="Columns"/> for the same reason a step's grid needs it:</b> column order is the one
/// thing cells cannot carry themselves, so a reader reassembles the grid from
/// <see cref="StepCell.RowIndex"/> against this.
/// </para>
/// <para>
/// <b><see cref="SuppressedRows"/> is on the wire rather than folded into the title</b> because a
/// truncation a consumer cannot see is a report that misleads. Zero means nothing was dropped.
/// </para>
/// </remarks>
public record ScenarioReportInfo(
    string Title,
    IReadOnlyList<string> Columns,
    IReadOnlyList<StepCell> Cells,
    string? ShortTitle = null,
    int SuppressedRows = 0);

/// <summary>
/// A CLR type a scenario touched, on the wire (issue #107). Deliberately the same three fields
/// as JasperFx's <c>TypeDescriptor</c> — <c>FullName</c> is the join key against the resolved
/// types a design-time <c>SpecificationDescriptor</c> carries — but mirrored here rather than
/// referenced, because this file is a dependency-free copy of the wire contract.
/// </summary>
public record TouchedType(string Name, string FullName, string AssemblyName);

public record RetryScheduled(
    Guid RunId,
    string Uid,
    int NextAttempt,
    string Disposition,
    string Reason) : MonitorEvent(RunId);

public record StepStarted(
    Guid RunId,
    string Uid,
    string StepId,
    string Kind,
    string Text,
    // 1-based position of this step within the attempt, and the attempt's step count, so a
    // watcher renders "step 3 of 9" without counting events it may have missed. Null from an
    // older publisher. Optional and additive.
    int? StepNumber = null,
    int? TotalSteps = null,
    // Milliseconds into the scenario's wall clock when this step started.
    long? ScenarioElapsedMs = null,
    // 1-based index into ScenarioStarted.DeclaredSteps of the marker comment this step ran
    // inside (issue #304), decided by the generator from the call site's line — never inferred
    // at runtime. Null when the call sits outside every declared region, which includes every
    // test that declares nothing at all.
    int? DeclaredStepNumber = null,
    // 1-based index into ScenarioStarted.PlannedSteps of the call site this step came from, so a
    // watcher can tell which planned steps were reached. Null for a step with no plan behind it.
    int? PlannedStepNumber = null,
    // Which runs of Text came from the step's INPUT values, so a viewer can set them apart the way
    // Storyteller italicised a sentence's input cells. Cannot be recomputed from the text — a value
    // that also occurs in the prose would mark the wrong characters — so it travels. Null when the
    // step has no substituted values.
    IReadOnlyList<StepValueSpan>? Values = null,
    // The step this one ran inside (bobcat#810): a [Given] helper that calls other steps is their
    // parent, and the console nests them under it. Null for a step called straight from the test
    // body, and from an older publisher.
    string? ParentStepId = null) : MonitorEvent(RunId);

/// <summary>Where one substituted input value sits in a step's rendered sentence.</summary>
public record StepValueSpan(int Start, int Length);

/// <summary>
/// A step's own report, at the end of it — everything Storyteller put on a specification line.
/// </summary>
/// <remarks>
/// <para>
/// <b><see cref="Cells"/> is the field this record existed without for too long.</b> Before it, a
/// failed comparison reached a viewer as one flattened <see cref="ErrorMessage"/> string, so the
/// single most valuable thing in a specification report — <i>expected 6, got 8</i>, per named cell,
/// with the right cells green beside the wrong one — could not be rendered at all, in either
/// authoring lane. A red row with no detail is not a report.
/// </para>
/// <para>
/// <b><see cref="Columns"/> turns cells back into a table.</b> A set-verification or decision-table
/// step reports one cell per (row, column); the column order is the only thing cells cannot carry
/// themselves, so it rides alongside and a viewer reassembles the grid from
/// <see cref="StepCell.RowIndex"/>.
/// </para>
/// </remarks>
public record StepFinished(
    Guid RunId,
    string Uid,
    string StepId,
    string Status,
    long DurationMs,
    string? ErrorMessage,
    // Milliseconds into the scenario's wall clock when this step finished. Optional and additive.
    long? ScenarioElapsedMs = null,
    // The step's value comparisons, each judged on its own. Null when the step made none.
    IReadOnlyList<StepCell>? Cells = null,
    // Column order for a step whose cells form a table (set verification, decision table).
    IReadOnlyList<string>? Columns = null,
    // What the step logged, in order — Storyteller's Context.Reporting.Log.
    IReadOnlyList<string>? Logs = null,
    // Named diagnostics the step attached.
    IReadOnlyDictionary<string, string>? Diagnostics = null,
    // The exception's type name and stack, when the step ended in one. Separate from ErrorMessage
    // so a viewer can render an exception as an exception — a foldable block, a yellow panel — and
    // NOT show a stack for an assertion that merely disagreed, which has none.
    string? ExceptionType = null,
    string? StackTrace = null,
    // The same stack with the frames nobody wants taken out — Bobcat's own plumbing, the test
    // runner's, and the reflection and async machinery between them — plus how many were removed.
    //
    // Carried rather than left for the viewer to work out, because the rule is Bobcat's knowledge:
    // which frames are its own interceptors and step brackets is not something a console can be
    // expected to know, and two copies of that list would drift the moment either side moved a type.
    // The raw StackTrace stays, so a viewer can always offer "show every frame".
    IReadOnlyList<string>? StackFrames = null,
    int HiddenStackFrames = 0) : MonitorEvent(RunId);

/// <summary>
/// One value comparison a step reported — Storyteller's expected/actual cell.
/// </summary>
/// <param name="Status">
/// The framework's own word: <c>success</c>, <c>failed</c>, <c>error</c>, <c>ok</c>. Verbatim, never
/// re-labelled by the publisher — two enums meaning the same thing is how a vocabulary drifts.
/// </param>
/// <param name="RowIndex">
/// 0-based row for a cell that belongs to a table, or -1 for a cell in an ordinary sentence.
/// </param>
/// <param name="Expected">What the specification said, for a cell that was judged.</param>
/// <param name="Actual">What the system produced, for a cell that was judged.</param>
/// <param name="Note">Supplementary text — a tolerance, or why a row is missing or extra.</param>
/// <param name="Value">
/// The plain text of a cell that was <b>not judged</b> — an input column of a decision table, an
/// echoed value (issue #396). Null whenever <paramref name="Expected"/>, <paramref name="Actual"/>
/// or <paramref name="Note"/> says something, so a reader never has to choose between two fields
/// that mean the same thing.
/// </param>
/// <param name="Comparison">
/// What the cell actually compared, as one word from Bobcat's closed set —
/// <c>equals</c>, <c>notEquals</c>, <c>greaterThan</c>, <c>greaterThanOrEqual</c>,
/// <c>lessThan</c>, <c>lessThanOrEqual</c>, <c>contains</c>, <c>startsWith</c>, <c>endsWith</c>,
/// <c>approximately</c>, <c>isNull</c>, <c>isNotNull</c>, <c>isEmpty</c>, <c>isNotEmpty</c>
/// (issue #384). <b>Null means equality</b>, which is what every table, set and property cell
/// makes and what every publisher said before this field existed.
/// </param>
/// <remarks>
/// <para>
/// <b>The comparison is not a fifth content field</b>, and the distinction matters for a reader
/// folding these. <see cref="Expected"/>/<see cref="Actual"/>, <see cref="Note"/> and
/// <see cref="Value"/> are four ways of saying what is IN the cell, and a cell fills exactly one.
/// This says how the first pair RELATES, so it travels beside whichever one was filled rather
/// than competing with it.
/// </para>
/// <para>
/// <b>Why a consumer wants it.</b> <c>expected '10', got '3'</c> is a claim about equality. A
/// grid that renders an expected/actual pair under those headings states that claim on the cell's
/// behalf — and for <c>ShouldBeGreaterThan(10)</c> it is false, because 10 is the bound. A
/// consumer that reads this field can say what was checked; one that ignores it is exactly as
/// correct as it was before, since the old behaviour was equality and so is the null.
/// </para>
/// </remarks>
/// <remarks>
/// <para>
/// <b><c>Value</c> is a fourth field and not a reuse of <c>Actual</c>, and the difference is
/// load-bearing.</b> "Nothing was judged here" is a fact the report already depends on: a cell with
/// neither an expected nor an actual is how <c>JsonRenderer</c> decides an input column earns no
/// Status column at all (issue #384). Writing an input value into <c>Actual</c> would make every
/// input cell look judged — it broke that very test when tried — so the wire gains the field the
/// report has had all along rather than the two of them disagreeing about what <c>Actual</c> means.
/// </para>
/// <para>
/// Before this, such a cell reached a consumer as
/// <c>{"name":"x","status":"ok","expected":null,"actual":null}</c> and a grid rendered the column
/// empty, because the text lived only in <c>CellResult.DisplayText</c> and nothing on the wire
/// carried it. A table literal's input cells are built exactly that way.
/// </para>
/// </remarks>
public record StepCell(
    string Name,
    string Status,
    string? Expected = null,
    string? Actual = null,
    string? Note = null,
    int RowIndex = -1,
    string? Value = null,
    string? Comparison = null);

/// <summary>
/// Interim progress from a step still running — the wire form of
/// <c>IExecutionObserver.StepProgress</c>. Two shapes share it: a <c>[TableGrammar]</c> ticking
/// through its rows (<see cref="Row"/>/<see cref="TotalRows"/>, no message), and a
/// <c>[WaitFor]</c> poll loop reporting what it last saw (<see cref="Message"/>, no rows).
/// <see cref="ElapsedMs"/> is time since the step started. Coalesced by the publisher, so a
/// 200-row grammar does not cost 200 HTTP payloads; the last row always posts.
/// </summary>
/// <param name="Cells">
/// The cells the step has produced <b>so far</b> — the whole set, not a delta — or <c>null</c> when
/// this update says nothing about cells (issue #387).
/// </param>
/// <remarks>
/// <para>
/// <b>Why the whole set and not a delta.</b> A consumer upserts per step, latest wins, so a dropped
/// or coalesced update costs nothing: the next one restates everything. A delta would make the
/// coalescing that protects the channel into a correctness problem.
/// </para>
/// <para>
/// <b><c>null</c> means "nothing to say about cells", never "there are none".</b> A receiver keeps
/// the last set it had. That is what lets a <c>[TableGrammar]</c> row tick — which carries rows and
/// no cells — interleave with cell-bearing updates without blanking them.
/// </para>
/// <para>
/// <b><see cref="StepFinished.Cells"/> stays the authority.</b> Interim cells are replaced by the
/// final set when the step finishes, so an interim update the coalescer throws away can never leave
/// a wrong final picture.
/// </para>
/// </remarks>
public record StepProgress(
    Guid RunId,
    string Uid,
    string StepId,
    string? Message,
    int? Row,
    int? TotalRows,
    long ElapsedMs,
    IReadOnlyList<StepCell>? Cells = null) : MonitorEvent(RunId);

// The supervisor's lane topology, recycles and worker faults (issue #84) — posted by
// SupervisorRunPublisher, which is the only publisher that knows them.

public record LaneStarted(
    Guid RunId,
    int Lane,
    IReadOnlyList<string> Uids,
    DateTimeOffset At) : MonitorEvent(RunId);

public record LaneFinished(
    Guid RunId,
    int Lane,
    int Outcomes,
    bool Crashed,
    DateTimeOffset At) : MonitorEvent(RunId);

public record ResourceRecycled(
    Guid RunId,
    string Resource,
    DateTimeOffset At) : MonitorEvent(RunId);

public record WorkerFaulted(
    Guid RunId,
    int? Lane,
    string Fault,
    int? ExitCode,
    string? StandardError,
    DateTimeOffset At) : MonitorEvent(RunId);

// The supervisor-observability cluster's live surfaces (issues #145/#146/#148/#149) — posted
// by SupervisorRunPublisher from the same observer callbacks a code consumer gets.

public record WorkerStarted(
    Guid RunId,
    // Null for a one-test isolated/recycled process — same rule as WorkerFaulted's lane.
    int? Lane,
    // Mirrors WorkerPurpose: Lane / Isolated / Recycled. Discovery is never announced on the
    // wire — it launches before the run bracket opens, and run_started stays first.
    string Purpose,
    // The worker's OS pid, when the client drives a separate process (issue #146) — what an
    // external diagnostic must be pointed at.
    int? ProcessId,
    DateTimeOffset At) : MonitorEvent(RunId);

public record TestStalled(
    Guid RunId,
    string Uid,
    string DisplayName,
    // How long the test had been in flight when it crossed its threshold. Fired once per
    // attempt (issue #145); the run_progress stream is the continuous view.
    long InFlightMs,
    int? Lane,
    int? ProcessId,
    DateTimeOffset At) : MonitorEvent(RunId);

// A gate track's service was healed after the supervised run degraded (bobcat#824): the run was
// slow against its known durations, or a test stalled, the supervisor paused it, the track's heal
// hook recreated the service and re-ran its preflight, and the run resumed on fresh workers.
// Posted once per track per heal, when the after pace is known (the next DegradationWindow tests
// with a known duration finished) or at the run's end — so one event carries the before and the
// after. Paces are mean milliseconds per test: PaceBeforeMs over the tests that tripped the
// signal, PaceAfterMs over the tests after the heal, KnownPaceMs what those tests are known to
// take. Each is null where nothing measured it — unmeasured is never zero. Additive: a reader
// that predates it drops it at ingest and loses nothing it had.
public record TrackHealed(
    Guid RunId,
    // The track's name, as the gate declared it.
    string Track,
    // Why the run was read as degraded — the sentence the supervisor logged as DEGRADED:.
    string Reason,
    // Which heal of this track this was, counted per gate run; the gate's MaxHeals bounds it.
    int Heal,
    long? PaceBeforeMs,
    long? PaceAfterMs,
    // When the heal completed and the run resumed.
    DateTimeOffset At,
    // Mirrors DegradationCause: SlowTests / Stall. Optional and additive.
    string? Cause = null,
    long? KnownPaceMs = null) : MonitorEvent(RunId);

// The supervisor's live progress (issue #148, bobcat#767) — distinct from run_heartbeat, which is
// a bare liveness ping. Posted at a bounded cadence while a supervised run is going: at most once
// a second as the counts change, immediately when the failed count changes, and on every opt-in
// HeartbeatInterval beat (the path that also carries peak worker RSS). Latest wins at a reader,
// ordered by ElapsedMs, which is measured from run_started on the supervisor's clock.
public record RunProgress(
    Guid RunId,
    long ElapsedMs,
    // Tests with a verdict and no retry pending — one test is one however many attempts it took,
    // so this never exceeds Total. Skipped and indeterminate tests count here and in neither
    // Passed nor Failed.
    int Completed,
    // Tests planned: the post-filter total run_started announced.
    int Total,
    int InFlight,
    // The longest-running in-flight test — the clause a reader watches: a stuck run shows as
    // this figure climbing. All three null when nothing is in flight.
    string? LongestRunningUid,
    string? LongestRunningDisplayName,
    long? LongestRunningMs,
    // Highest worker RSS seen so far, when memory sampling (issue #149) is on; null otherwise —
    // unmeasured is never zero.
    long? PeakWorkerRssBytes,
    DateTimeOffset At,
    // The verdict split of Completed (bobcat#767), for a bar that colours what it has: tests whose
    // latest verdict passed (on the first attempt or a retry), tests whose latest verdict failed
    // with no retry pending, and tests that have been retried at least once (membership, not
    // attempts — a test retried twice is one). Null from an older publisher. Optional and additive.
    int? Passed = null,
    int? Failed = null,
    int? Retried = null,
    // Workers with a test in flight right now — distinct processes, so a one-test-at-a-time lane
    // counts once however it is named. Null from an older publisher. Optional and additive.
    int? WorkersBusy = null) : MonitorEvent(RunId);

// The supervisor's forwarding of a worker's live per-test stream (issue #195) — the only
// per-test progress a run whose worker is not itself a Bobcat runner ever produces. Uid is
// the WORKER's test id, not the {Feature}/{Scenario} spec identity ScenarioStarted carries;
// for a foreign worker it corresponds to no SpecificationDescriptor, which is why the run
// evidence join stays on the scenario events. Lane is null for a one-test process.
//
// SpecId (issue #515) is that identity carried BESIDE the uid, for the tests the supervisor
// could name from the suite's own spec manifest. Beside rather than instead: Uid keeps its
// documented meaning for every existing consumer, and a run of foreign tests has no identity
// to give. It is what makes the documented fold — a worker's own scenario stream winning over
// its supervisor's forwarding of the same test — an exact match rather than a method-name
// heuristic, which is what Stoat had to do without it.

public record TestStarted(
    Guid RunId,
    string Uid,
    string DisplayName,
    int? Lane,
    DateTimeOffset At,
    // The specification this test is, when the supervisor could name it (issue #515) — the same
    // {Feature}/{Scenario} string scenario_started carries, so the two streams fold together
    // exactly instead of by a method name that is ambiguous across classes and overloads. Null
    // for a test no spec manifest binds (a plain xUnit test, a suite that writes no manifest, or
    // an identity more than one test claims), and trailing-optional so a consumer that predates
    // it reads the event as it always did.
    string? SpecId = null) : MonitorEvent(RunId);

// State is the framework's own word — Passed / Failed / Error / Skipped / Timeout / Cancelled
// — never re-labelled into RunOutcome by the publisher. Indeterminate never travels here:
// silence is not a verdict. DurationMs is null when no in-progress update was seen to measure
// from — unmeasured is never zero.
public record TestFinished(
    Guid RunId,
    string Uid,
    string DisplayName,
    string State,
    long? DurationMs,
    int? Lane,
    DateTimeOffset At,
    // As on TestStarted (issue #515): the spec identity when the supervisor could name it, null
    // otherwise.
    string? SpecId = null,
    // Why the test did not pass (bobcat#825): the worker's own failure message, read off the
    // terminal MTP node (xUnit formats it "Namespace.ExceptionType : message"; TUnit sends the
    // message alone). Null on a passing or skipped verdict, and from a publisher that predates the
    // field — so a consumer that reads nothing here sees the event exactly as it always did.
    // A Bobcat spec's own scenario_finished always carried its message; only this forwarded
    // stream had nowhere to put one, which is how 232 failures reached a board as "Failed" and
    // nothing else.
    string? ErrorMessage = null,
    // The failure's stack trace, capped by the supervisor (Bobcat.Supervisor's WireStackTrace: the
    // FIRST 40 lines or 4 KB, the throw site being at the top of a .NET trace) and ending in a
    // "… (truncated)" line when it was cut — never a silent truncation. Null on a passing or
    // skipped verdict, and for a framework that sends none (TUnit erases it, as it erases the type).
    string? StackTrace = null) : MonitorEvent(RunId);
