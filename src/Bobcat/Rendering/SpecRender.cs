using Bobcat.Engine;
using Bobcat.Runtime;

namespace Bobcat.Rendering;

/// <summary>
/// Intermediate rendering model for a single scenario's results.
/// Feeds both Spectre.Console and later HTML rendering.
/// </summary>
public class SpecRender
{
    public string Title { get; init; } = "";
    public string? FeatureTitle { get; init; }

    /// <summary>The Example Mapping rule the specification claims, or null (bobcat#1008).</summary>
    public string? Rule { get; init; }

    /// <summary>The name of the examples table a theory's row came from, or null (bobcat#1010).</summary>
    public string? Examples { get; init; }

    /// <summary>What the specification says about itself, from its doc comment, or null (bobcat#1009).</summary>
    public string? Description { get; init; }

    /// <summary>What its feature says about itself, from the class's doc comment, or null (bobcat#1009).</summary>
    public string? FeatureDescription { get; init; }

    /// <summary>
    /// A feature's specifications as every report lists them: those that claim no rule first, then rule by rule,
    /// and by title within one. The order <c>bobcat preview</c> groups in.
    /// </summary>
    public static IOrderedEnumerable<SpecRender> InOrder(IEnumerable<SpecRender> specs)
        => specs.OrderBy(x => x.Rule ?? "", StringComparer.Ordinal).ThenBy(x => x.Title, StringComparer.Ordinal);

    /// <summary>
    /// The shared base class this specification was written on, by its feature title, when the test class
    /// inherits it (bobcat#988); else null. <see cref="FeatureTitle"/> is still the test class's own.
    /// </summary>
    public string? SharedGroup { get; init; }

    public bool Succeeded { get; init; }

    /// <summary>
    /// The specification's lifecycle (bobcat#545). <see cref="Bobcat.Lifecycle.Regression"/> unless
    /// the spec declared otherwise.
    /// </summary>
    public Lifecycle Lifecycle { get; init; } = Lifecycle.Regression;

    /// <summary>
    /// A failing <see cref="Bobcat.Lifecycle.Acceptance"/> spec outside strict mode: rendered as
    /// <c>acceptance: failing</c>, in full, and not a failure of the run. Decided once, when the
    /// render is built, by the same rule the recording publishes under.
    /// </summary>
    public bool AcceptanceFailing { get; init; }

    /// <summary>A passing <see cref="Bobcat.Lifecycle.Acceptance"/> spec: ready to promote to Regression.</summary>
    public bool ReadyToPromote => Succeeded && Lifecycle == Lifecycle.Acceptance;

    /// <summary>Whether this scenario counts against the run: failed, and not an Acceptance spec outside strict mode.</summary>
    public bool FailsTheRun => !Succeeded && !AcceptanceFailing;

    /// <summary>
    /// The verdict every Bobcat surface shows: <c>passed</c>, <c>failed</c>, <c>acceptance: failing</c>
    /// or <c>acceptance: passing</c> (bobcat#545).
    /// </summary>
    public string Verdict => AcceptanceFailing
        ? SpecLifecycle.FailingVerdict
        : ReadyToPromote
            ? "acceptance: passing"
            : Succeeded ? "passed" : "failed";

    public List<StepRender> Steps { get; init; } = new();
    public Counts Counts { get; init; } = new();

    /// <summary>
    /// What <see cref="SpecLog.Write"/> recorded between steps (bobcat#547). Empty unless the
    /// scenario failed or the run is verbose (<see cref="ScenarioReportVisibility.ShouldWriteLogs"/>).
    /// </summary>
    public List<string> Logs { get; init; } = new();

    /// <summary>Scenario log lines past <see cref="StepLog.MaxLines"/> that were not kept.</summary>
    public int SuppressedLogs { get; init; }

    /// <summary>
    /// The scenario's wall clock across the whole bracket — reset, scope, hooks, steps,
    /// teardown (issue #141). Falls back to the last step's end offset only for results that
    /// carried no wall clock (a bare executor in a test, an older artifact), which
    /// under-reports by exactly the lifecycle time.
    /// </summary>
    public long DurationMs { get; init; }

    /// <summary>
    /// What the steps themselves cost, next to <see cref="DurationMs"/>, which is the whole
    /// bracket (issue #466). The difference is time no step owns. Null when it was not measured,
    /// never zero-filled. Set by <see cref="FromRecording"/>.
    /// </summary>
    public long? StepsMs { get; init; }

    /// <summary>
    /// Why the scenario failed, when no step accounts for it — an assertion library that threw
    /// between steps, an exception before the first one, a runner verdict Bobcat never saw the cause
    /// of.
    /// </summary>
    /// <remarks>
    /// Null whenever the steps already explain the failure, because repeating it there would turn
    /// the one line a reader most needs into boilerplate they learn to skip. It is set precisely for
    /// the case a projected spec hits most often: a test asserting with its own library, where the
    /// narrative is declared and the verdict is an exception.
    /// </remarks>
    public string? ScenarioFailure { get; init; }

    /// <summary>
    /// Expected/actual pairs recovered from <see cref="ScenarioFailure"/> by its renderer — a Shouldly
    /// message read as the cell it already contains.
    /// </summary>
    public List<CellRender> ScenarioFailureCells { get; init; } = new();

    /// <summary>
    /// The scenario's reports — accounts of the whole scenario as cell grids, rather than any one
    /// step's claim (issue #408). Already filtered by
    /// <see cref="ScenarioReportVisibility"/>, so a renderer shows what it is given and takes no
    /// view of its own about whether a passing scenario's report belongs on screen.
    /// </summary>
    public List<ReportRender> Reports { get; init; } = new();

    /// <summary>
    /// Attachments that hang on the scenario rather than a step (issue #571). A step's own are on
    /// <see cref="StepRender.Attachments"/>. Already latched on the verdict.
    /// </summary>
    public List<AttachmentRender> Attachments { get; init; } = new();

    /// <summary>Attachments past the per-scenario cap: rendered as "…and N more", never left silent.</summary>
    public int SuppressedAttachments { get; init; }

    /// <summary>
    /// The seeds the scenario's <see cref="AnyHistory"/> rules broke on (bobcat#1036), so a reader can replay
    /// one and <c>bobcat run --failed</c> can hand it back. Empty when no rule broke.
    /// </summary>
    public List<HistorySeed> HistorySeeds { get; init; } = new();

    /// <summary>
    /// The rendering model, built from a <b>projected</b> test — an ordinary xUnit or TUnit test
    /// whose steps were declared by marker comments and recorded by <c>[BobcatStep]</c> helpers
    /// (issue #110).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Declared is not executed, and the render says which is which.</b> The steps a test
    /// DECLARED in comments are its narrative; the steps it RECORDED are what ran. When both exist
    /// the declared narrative is the backbone and each recorded step renders nested under the
    /// comment it ran inside — the join is <c>DeclaredStepNumber</c>, a compile-time fact, never a
    /// guess from timing. A declared step nothing ran inside is rendered as
    /// <see cref="ResultStatus.ok"/>: it is prose, and claiming it passed would be inventing a
    /// verdict for a sentence.
    /// </para>
    /// </remarks>
    public static SpecRender FromRecording(ScenarioRecorder.Recording recording)
    {
        var declared = recording.Declared;
        var planned = PlannedSteps.For(recording.StepsUid);
        var recorded = recording.Steps;

        var steps = planned.Count > 0 && recorded.Where(x => x.Depth == 0).All(x => x.PlannedStepNumber is not null)
            ? alongThePlan(declared, planned, recorded)
            : withoutAPlan(declared, recorded);

        var counts = recording.Counts;
        var unexplained = unexplainedFailure(recording, steps);

        if (unexplained is not null)
        {
            // Counted, so the figures and the heading agree. A narrated test whose only failure is its
            // own assertion library's used to render `Succeeded with Rights: 0, Wrongs: 0, Errors: 0`
            // under a FAILED heading — truthful about what was RECORDED and useless to read.
            counts = new Counts(counts.Rights, counts.Wrongs, counts.Errors);
            counts.Read(unexplained.Kind == SpecFailureKind.Assertion
                ? ResultStatus.failed
                : ResultStatus.error);
        }

        var succeeded = counts.Succeeded && unexplained is null && recording.FailureDescription is null;

        // Latched like reports (bobcat#547): a passing scenario's logs are noise unless the run
        // asked for everything, and every surface reads this same render model.
        var showLogs = ScenarioReportVisibility.ShouldWriteLogs(scenarioFailed: !succeeded);
        if (!showLogs)
        {
            foreach (var step in steps) step.HideLogs();
        }

        return new SpecRender
        {
            Title = recording.Scenario,
            FeatureTitle = recording.Feature,
            Rule = recording.Rule,
            Examples = recording.Examples,
            Description = DeclaredSteps.DescriptionOf(recording.SpecUid)
                          ?? (recording.InheritedFrom is { } from ? DeclaredSteps.DescriptionOf(from) : null),
            FeatureDescription = DeclaredSteps.FeatureDescriptionOf(recording.Feature),
            SharedGroup = recording.SharedGroup,
            Succeeded = succeeded,
            Lifecycle = recording.Lifecycle,
            AcceptanceFailing = !succeeded && recording.Lifecycle == Lifecycle.Acceptance
                                && !SpecLifecycle.Strict && !recording.CannotBeSkipped,
            Reports = ScenarioReportVisibility
                .Filter(recording.Reports, scenarioFailed: !succeeded)
                .Select(ReportRender.From)
                .ToList(),
            Steps = steps,
            Attachments = recording.Attachments.Where(x => x.StepId is null).Select(AttachmentRender.From).ToList(),
            SuppressedAttachments = recording.SuppressedAttachments,
            HistorySeeds = recording.HistorySeeds.ToList(),
            Counts = counts,
            Logs = showLogs ? recording.Log.Lines.ToList() : [],
            SuppressedLogs = showLogs ? recording.Log.Suppressed : 0,
            ScenarioFailure = unexplained?.Message,
            ScenarioFailureCells = unexplained?.Cells.Select(CellRender.From).ToList() ?? [],
            // The bracket, not the step span (issue #466): a scenario whose cost sat outside its
            // steps used to read as a fast one. The step span is only the fallback for a recording
            // rendered before it closed, which under-reports by exactly the time no step owns.
            DurationMs = recording.WallClockMs
                         ?? (recorded.Count > 0 ? recorded.Max(x => x.EndedAtMs ?? x.StartedAtMs) : 0),
            StepsMs = recording.WallClockMs is null ? null : recording.StepsMs
        };
    }

    /// <summary>
    /// The render when the scenario's plan is known: every step the test was GOING to take, in
    /// source order, with what happened at each one — and the ones it never reached shown as never
    /// reached rather than omitted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Declared comments and planned grammar calls are merged <b>by source line</b>, which is the
    /// one ordering both of them actually carry. Nothing is inferred from execution order: a step
    /// that never ran has no execution order to be inferred from, and that is precisely the step
    /// this method exists to render.
    /// </para>
    /// <para>
    /// A planned step may match more than one recorded step — a helper called inside a loop — and
    /// all of them render, because each one really ran.
    /// </para>
    /// </remarks>
    private static List<StepRender> alongThePlan(
        IReadOnlyList<DeclaredStep> declared,
        IReadOnlyList<PlannedStep> planned,
        IReadOnlyList<ScenarioRecorder.RecordedStep> recorded)
    {
        var steps = new List<StepRender>();

        var byDeclared = recorded
            .Where(x => x.DeclaredStepNumber is not null)
            .GroupBy(x => x.DeclaredStepNumber!.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ScenarioRecorder.RecordedStep>)g.ToList());

        var timeline = declared
            .Select((d, i) => (d.Line, Declared: (DeclaredStep?)d, Index: i, Planned: (PlannedStep?)null))
            .Concat(planned.Select((p, i) =>
                (p.Line, Declared: (DeclaredStep?)null, Index: i, Planned: (PlannedStep?)p)))
            .OrderBy(x => x.Line)
            .ToList();

        foreach (var entry in timeline)
        {
            if (entry.Declared is { } comment)
            {
                var inside = byDeclared.TryGetValue(entry.Index + 1, out var found) ? found : [];
                steps.Add(StepRender.FromDeclaredStep(comment, entry.Index, inside));
                continue;
            }

            var step = entry.Planned!;
            var depth = step.DeclaredStepNumber is null ? 0 : 1;

            var matches = recorded.Where(x => x.PlannedStepNumber == entry.Index + 1).ToList();
            if (matches.Count == 0)
            {
                steps.Add(StepRender.NotReached(step, depth));
                continue;
            }

            foreach (var match in matches)
            {
                // bobcat#552: the helper this call site calls, known only here, where the plan is
                var rendered = StepRender.FromRecordedStep(match, depth);
                rendered.Helper = step.Helper;
                steps.Add(rendered);
                steps.AddRange(descendantsOf(match, depth + 1));
            }
        }

        return steps;
    }

    private static IEnumerable<StepRender> descendantsOf(ScenarioRecorder.RecordedStep step, int depth)
    {
        foreach (var child in step.Children)
        {
            yield return StepRender.FromRecordedStep(child, depth);

            foreach (var grandchild in descendantsOf(child, depth + 1)) yield return grandchild;
        }
    }

    /// <summary>
    /// The scenario's failure when no step accounts for it, read through
    /// <see cref="SpecFailureRenderers"/> — which is what turns a narrated test's Shouldly wall of text
    /// into a named expected/actual cell.
    /// </summary>
    private static SpecFailure? unexplainedFailure(
        ScenarioRecorder.Recording recording, List<StepRender> steps)
    {
        if (steps.Any(x => x.Status is not (ResultStatus.success or ResultStatus.ok))) return null;

        if (recording.Failure is { } exception)
        {
            return SpecFailureRenderers.Render(SpecFailureContext.From(exception));
        }

        if (recording.FailureDescription is not { Length: > 0 } described) return null;

        // The runner hands over a TYPE NAME and a MESSAGE, never the exception — xUnit v3 reports
        // ExceptionTypes and ExceptionMessages on TestContext.TestState. `Describe()` joined them with
        // ": ", so they are split back apart here rather than the registry being given prose.
        var colon = described.IndexOf(": ", StringComparison.Ordinal);
        var typeName = colon > 0 ? described[..colon] : "";
        var message = colon > 0 ? described[(colon + 2)..] : described;

        var simpleName = typeName.Contains('.') ? typeName[(typeName.LastIndexOf('.') + 1)..] : typeName;

        return SpecFailureRenderers.Render(new SpecFailureContext(simpleName, message));
    }

    /// <summary>
    /// The render for a scenario with no plan behind it — a hand-written <c>ScenarioRecorder.Step</c>
    /// call, or a comment-only narration. Recorded order, and no not-reached rows: without a plan
    /// there is nothing that says a step was ever going to be taken.
    /// </summary>
    private static List<StepRender> withoutAPlan(
        IReadOnlyList<DeclaredStep> declared, IReadOnlyList<ScenarioRecorder.RecordedStep> recorded)
    {
        var steps = new List<StepRender>();

        var byDeclared = recorded
            .Where(x => x.DeclaredStepNumber is not null)
            .GroupBy(x => x.DeclaredStepNumber!.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ScenarioRecorder.RecordedStep>)g.ToList());

        var loose = recorded.Where(x => x.DeclaredStepNumber is null && x.Depth == 0).ToList();

        StepKind? block = null;
        for (var i = 0; i < declared.Count; i++)
        {
            var inside = byDeclared.TryGetValue(i + 1, out var found) ? found : [];

            // A comment's And or But continues the block above it (bobcat#967)
            var kind = StepRender.IsContinuation(declared[i].Keyword) && block is not null ? block.Value : StepRender.KindOf(declared[i].Keyword);
            block = kind;
            steps.Add(StepRender.FromDeclaredStep(declared[i], i, inside, kind));

            foreach (var step in inside.Where(x => x.Depth == 0))
            {
                steps.Add(StepRender.FromRecordedStep(step, depth: 1));
                steps.AddRange(descendantsOf(step, 2));
            }
        }

        var baseDepth = declared.Count > 0 ? 1 : 0;
        foreach (var step in loose)
        {
            steps.Add(StepRender.FromRecordedStep(step, baseDepth));
            steps.AddRange(descendantsOf(step, baseDepth + 1));
        }

        return steps;
    }
}

/// <summary>
/// Rendering model for a single step.
/// </summary>
public class StepRender
{
    public string StepId { get; init; } = "";
    public StepKind Kind { get; init; }

    /// <summary>
    /// The step's keyword exactly as the specification wrote it, when that is knowable — including
    /// <c>And</c> and <c>But</c>, which <see cref="StepKind"/> has no member for because they are
    /// not a different kind of step, only a different way of writing one.
    /// </summary>
    /// <remarks>
    /// Null for a step whose keyword was never recorded, and a renderer then falls back to
    /// <see cref="Kind"/>. Carried rather than derived because <c>And</c> is a fact about the
    /// scenario — whether a step is the first of its block or the third — and only the recorder
    /// knew it.
    /// </remarks>
    public string? Keyword { get; init; }

    /// <summary>
    /// Nesting level: 0 for a step in the scenario's own narrative, 1 for a step that ran inside
    /// one. Exists so a projected test's grammar-helper calls can be shown under the marker comment
    /// they ran inside without flattening the two into one indistinguishable list.
    /// </summary>
    public int Depth { get; init; }

    /// <summary>
    /// Whether this step is <b>narrative</b> — a marker comment, whose verdict is only an aggregate
    /// of whatever ran inside it. A narrative step makes no claim of its own, so a renderer must not
    /// attribute a failure to it.
    /// </summary>
    public bool IsNarrative { get; init; }

    /// <summary>
    /// A step the scenario planned and never reached — because something earlier stopped it.
    /// </summary>
    /// <remarks>
    /// Storyteller greyed these out, and the reason is worth restating: the alternative is that they
    /// are simply absent, and a reader cannot tell a specification that asserted four things from
    /// one that meant to assert six and fell over at the third. Only knowable because the plan is a
    /// compile-time fact (<see cref="PlannedSteps"/>).
    /// </remarks>
    public bool NotRun { get; init; }

    /// <summary>
    /// Where this step's INPUT values sit in <see cref="StepText"/>, so a renderer can set them
    /// apart — italics, the way Storyteller rendered a sentence's input cells.
    /// </summary>
    public IReadOnlyList<StepTextSpan> ValueSpans { get; init; } = [];

    /// <summary>
    /// The exception itself, when the step ended in one and the renderer can have it — a console
    /// renderer formats a real exception far better than a message and a type name.
    /// </summary>
    /// <remarks>
    /// Null for a gathered wrong (nothing was thrown, so there is no stack to show) and null
    /// wherever the failure crossed a process boundary, where a name and a message is all there
    /// ever is.
    /// </remarks>
    public Exception? Exception { get; init; }

    public string StepText { get; init; } = "";
    public ResultStatus Status { get; init; }
    public FailureLevel FailureLevel { get; init; }

    /// <summary>
    /// Milliseconds from the scenario's announced start to this step starting (issue #141).
    /// Kept alongside the duration deliberately: durations say what the steps cost, offsets
    /// say what the steps did NOT cost — the gap between one step's end and the next one's
    /// start is time no step owns.
    /// </summary>
    public long StartedAtMs { get; init; }

    public long DurationMs { get; init; }

    /// <summary>
    /// The id of the step helper this step ran (bobcat#552, <see cref="PlannedStep.Helper"/>), or null:
    /// a marker comment, a vocabulary method that writes its own step, a helper another helper called,
    /// or a plan from a generator that does not say.
    /// </summary>
    public string? Helper { get; internal set; }

    public string? ErrorMessage { get; init; }
    public string? ExceptionType { get; init; }
    public SetVerificationRender? SetVerification { get; init; }
    public List<CellRender> Cells { get; init; } = new();

    /// <summary>What this step attached, and what a failure capture returned for it (issue #571).</summary>
    public List<AttachmentRender> Attachments { get; init; } = new();

    public List<string> Logs { get; init; } = new();

    /// <summary>Log lines past <see cref="StepLog.MaxLines"/> that were not kept (bobcat#547).</summary>
    public int SuppressedLogs { get; internal set; }

    internal void HideLogs()
    {
        Logs.Clear();
        SuppressedLogs = 0;
    }

    public Dictionary<string, string> Diagnostics { get; init; } = new();

    /// <summary>Whether the step's own cells already account for its failure.</summary>
    private static bool explainedByCells(ScenarioRecorder.RecordedStep step)
        => step.Cells.Any(x => x.Status is not (ResultStatus.success or ResultStatus.ok));

    /// <summary>One step a projected test actually ran — a <c>[BobcatStep]</c> helper call.</summary>
    public static StepRender FromRecordedStep(ScenarioRecorder.RecordedStep step, int depth = 0)
    {
        var rendered = step.Failure is null
            ? null
            : SpecFailureRenderers.Render(SpecFailureContext.From(step.Failure));

        return new StepRender
        {
            StepId = step.StepId,
            // The block it belongs to, not the word it reads as: a second Given is an And, and still a Given (bobcat#967)
            Kind = KindOf(step.BlockKeyword),
            // Verbatim, empty string included: "" means the step spells no keyword and must get no
            // label, while null means "unknown, fall back to the kind". Collapsing the two printed
            // `Then` over a Storyteller-style sentence that never claimed to be one.
            Keyword = step.Keyword,
            Depth = depth,
            StepText = step.Text,
            Status = step.Status,
            FailureLevel = step.Failure is null || ProjectedFailure.IsAssertion(step.Failure)
                ? FailureLevel.Assertion
                : FailureLevel.Critical,
            StartedAtMs = step.StartedAtMs,
            DurationMs = step.DurationMs is > 0 ? step.DurationMs.Value : 0,
            Logs = step.Log.Lines.ToList(),
            SuppressedLogs = step.Log.Suppressed,

            // A gathered wrong has no exception TYPE worth showing — SpecAssert.Fail's
            // SpecAssertionException was never thrown, and naming it would make a clean failure
            // message look like a crash.
            // Suppressed when a cell already reports the disagreement. The cell says it in one line and
            // in the shape every other comparison in the report uses, and for a projected assertion the
            // library's own message is actively WORSE — intercepting the call moves it away from the
            // source Shouldly reads its subject expression out of.
            ErrorMessage = explainedByCells(step) || rendered?.Message is not { Length: > 0 }
                ? null
                : rendered.Message,
            ExceptionType = rendered?.ShowStackTrace == true ? step.Failure!.GetType().Name : null,
            ValueSpans = step.ValueSpans,

            // Only when the failure's own renderer says a stack is worth showing. A gathered wrong's
            // SpecAssertionException was never thrown, and an assertion library's failure has a message
            // that already says everything — handing either to an exception formatter dresses a clean
            // failure up as a crash.
            Exception = rendered?.ShowStackTrace == true ? step.Failure : null,

            Attachments = step.Attachments.Select(AttachmentRender.From).ToList(),

            // The step's own cells, plus any the failure's renderer recovered from its message.
            Cells = step.Cells.Select(CellRender.From)
                .Concat(rendered?.Cells.Select(CellRender.From) ?? [])
                .ToList(),

            // A table the step was handed renders as a grid — the cells carry a RowIndex and the
            // columns carry the order, so the set-verification fold renders it.
            SetVerification = step.TableColumns.Count == 0
                ? null
                : SetVerificationRender.FromCells(step.TableColumns, step.Cells)
        };
    }

    /// <summary>
    /// One step a projected test <b>declared</b> in a marker comment, carrying the verdict of
    /// whatever ran inside it.
    /// </summary>
    /// <remarks>
    /// The status is an aggregate and nothing else: worst-of the steps inside, and
    /// <see cref="ResultStatus.ok"/> when nothing ran inside at all. A comment is prose — it makes
    /// no claim of its own, so it can neither pass nor fail on its own account, and rendering it
    /// green because the test as a whole passed is how a narrative starts lying.
    /// </remarks>
    public static StepRender FromDeclaredStep(
        DeclaredStep declared, int index, IReadOnlyList<ScenarioRecorder.RecordedStep> inside)
        => FromDeclaredStep(declared, index, inside, KindOf(declared.Keyword));

    /// <summary>The same, with the kind of block the comment belongs to, which an <c>And</c> takes from the comment above it.</summary>
    public static StepRender FromDeclaredStep(
        DeclaredStep declared, int index, IReadOnlyList<ScenarioRecorder.RecordedStep> inside, StepKind kind)
    {
        var status = inside.Count == 0
            ? ResultStatus.ok
            : inside.Select(x => x.Status).Aggregate(ResultStatus.success, worse);

        return new StepRender
        {
            StepId = "d" + (index + 1),
            IsNarrative = true,
            Kind = kind,
            Keyword = declared.Keyword,
            StepText = declared.Text,
            Status = status,
            StartedAtMs = inside.Count > 0 ? inside[0].StartedAtMs : 0,
            DurationMs = inside.Count > 0
                ? Math.Max(0, (inside[^1].EndedAtMs ?? inside[^1].StartedAtMs) - inside[0].StartedAtMs)
                : 0
        };
    }

    /// <summary>A planned step the scenario never reached.</summary>
    public static StepRender NotReached(PlannedStep planned, int depth)
        => new()
        {
            StepId = "p" + planned.Line,
            Kind = KindOf(planned.Keyword),
            Keyword = planned.Keyword,
            Depth = depth,

            // The TEMPLATE, placeholders and all. The arguments were never evaluated, so there are
            // no values to show, and inventing them would describe a run that did not happen.
            StepText = planned.Template,
            Status = ResultStatus.ok,
            NotRun = true
        };

    private static ResultStatus worse(ResultStatus left, ResultStatus right)
        => rank(right) > rank(left) ? right : left;

    private static int rank(ResultStatus status)
        => status switch
        {
            ResultStatus.ok => 0,
            ResultStatus.success => 1,
            ResultStatus.failed => 2,
            _ => 3
        };

    /// <summary>
    /// A Gherkin keyword as the kind of step it is. <c>And</c> and <c>But</c> have no kind of their
    /// own — the recorder already decided they continue the block they sit in — so they map to
    /// <see cref="StepKind.Then"/>'s neighbour only through <see cref="Keyword"/>, and a renderer
    /// should prefer that.
    /// </summary>
    /// <summary>A keyword that continues the block it sits in rather than opening one: <c>And</c>, <c>But</c>.</summary>
    public static bool IsContinuation(string? keyword)
        => string.Equals(keyword, "And", StringComparison.OrdinalIgnoreCase) || string.Equals(keyword, "But", StringComparison.OrdinalIgnoreCase);

    public static StepKind KindOf(string keyword)
        => keyword.ToLowerInvariant() switch
        {
            "given" => StepKind.Given,
            "when" => StepKind.When,
            "then" => StepKind.Then,
            _ => StepKind.Then
        };
}

/// <summary>
/// Rendering model for a cell (non-table result).
/// </summary>
public class CellRender
{
    public string Name { get; init; } = "";
    public ResultStatus Status { get; init; }
    public string DisplayText { get; init; } = "";
    public string? Expected { get; init; }
    public string? Actual { get; init; }
    public string? Note { get; init; }

    /// <summary>
    /// The row this cell belongs to, or -1 for a scalar comparison that belongs to the step itself.
    /// Carried so a renderer can tell a grid's cell from a sentence's without consulting the step.
    /// </summary>
    public int RowIndex { get; init; } = -1;

    /// <summary>
    /// What the cell compared (#384 part B), or null for equality. Carried so a writer of the
    /// results file can say it, and a reader of the file can say it back (bobcat#836).
    /// </summary>
    public Comparison? Comparison { get; init; }

    public static CellRender From(CellResult cell)
        => new()
        {
            Name = cell.Name,
            Status = cell.Status,
            DisplayText = cell.DisplayText,
            Expected = cell.Expected,
            Actual = cell.Actual,
            Note = cell.Note,
            RowIndex = cell.RowIndex,
            Comparison = cell.Comparison
        };
}

/// <summary>
/// Rendering model for one scenario report — a titled grid (issue #408).
/// </summary>
/// <remarks>
/// <b>The grid is a <see cref="SetVerificationRender"/>, and the reuse is deliberate.</b> That type
/// is named for where it was first needed, but what it is is the fold from cells-plus-a-column-order
/// into rows — taken as cells precisely so more than one producer can use it — and
/// <c>CommandLineRenderer.RenderSetVerification</c> is the matching Spectre grid, with
/// <c>ShowsStatusColumn</c> already deciding that an all-unjudged grid earns no Status column
/// (issue #384). A report rendering through its own fold would be a second opinion about how a grid
/// of cells looks. The name is now too narrow for what it does; renaming it is a wide, unrelated
/// diff and belongs in its own change.
/// </remarks>
public class ReportRender
{
    public string Title { get; init; } = "";
    public string? ShortTitle { get; init; }

    /// <summary>Rows past the cap that were not kept. Rendered as a line, never left silent.</summary>
    public int SuppressedRows { get; init; }

    public SetVerificationRender Grid { get; init; } = new();

    public static ReportRender From(IScenarioReport report)
        => new()
        {
            Title = report.Title,
            ShortTitle = report.ShortTitle,
            SuppressedRows = report.SuppressedRows,
            Grid = SetVerificationRender.FromCells(report.Columns, report.Cells)
        };
}

/// <summary>One attachment as every renderer reads it (issue #571).</summary>
public class AttachmentRender
{
    public string Name { get; init; } = "";
    public string MediaType { get; init; } = "";
    public long Size { get; init; }

    /// <summary>Relative to the results directory, <c>/</c>-separated; null when not written there.</summary>
    public string? Path { get; init; }

    /// <summary>The absolute path of the written file, or null.</summary>
    public string? FullPath { get; init; }

    /// <summary>Why the bytes were not kept, or null.</summary>
    public string? Omitted { get; init; }

    public static AttachmentRender From(RecordedAttachment attachment)
        => new()
        {
            Name = attachment.Name,
            MediaType = attachment.MediaType,
            Size = attachment.Size,
            Path = attachment.RelativePath,
            FullPath = attachment.FullPath,
            Omitted = attachment.Omitted
        };

    /// <summary>One line: <c>📎 name (image/png, 12 KB) → path</c>.</summary>
    public override string ToString()
    {
        var where = Omitted ?? FullPath;
        return $"📎 {Name} ({MediaType}, {SpecAttachment.Describe(Size)})" + (where is null ? "" : $" → {where}");
    }
}

/// <summary>
/// Rendering model for set verification table results.
/// </summary>
public class SetVerificationRender
{
    public List<string> Columns { get; init; } = new();
    public List<SetVerificationRowRender> Rows { get; init; } = new();

    /// <summary>
    /// The grid for a set of cells carrying a <c>RowIndex</c>, under the given column order.
    /// </summary>
    /// <remarks>
    /// Only cells that belong to a row are folded: a <c>RowIndex &gt;= 0</c>, or a row marker, which is
    /// a row by definition even from an older producer that set no index. A step that has a table
    /// can also record a step-level cell — an act's own cell, a refusal's status check — whose
    /// default <c>RowIndex</c> of -1 used to become an empty first row that read as a null message
    /// dispatched (bobcat#617). Those cells stay on the step and render as the step's own.
    /// </remarks>
    public static SetVerificationRender FromCells(
        IReadOnlyList<string> columnOrder, IReadOnlyList<CellResult> allCells)
    {
        var columns = columnOrder.ToList();
        var rows = new List<SetVerificationRowRender>();

        foreach (var group in allCells.Where(belongsToARow).GroupBy(c => c.RowIndex).OrderBy(g => g.Key))
        {
            var cells = group.ToList();
            var missingCell = cells.FirstOrDefault(c => c.Name == "missing-row");
            var extraCell = cells.FirstOrDefault(c => c.Name == "extra-row");
            var errorCell = cells.FirstOrDefault(c => c.Name == DecisionTableComparer.RowErrorCell);
            var orderCell = cells.FirstOrDefault(c => c.Name == SetVerificationComparer.OutOfOrderCell);

            if (missingCell != null)
            {
                // The comparer emits the expected values per column beside the marker cell,
                // so the grid can show which row was missing. Older producers emitted only
                // the marker; then the row carries no cells and the renderer says so.
                rows.Add(rowOfAbsent(SetVerificationRowType.Missing, missingCell, cells, columns,
                    c => c.Expected));
            }
            else if (extraCell != null)
            {
                rows.Add(rowOfAbsent(SetVerificationRowType.Extra, extraCell, cells, columns,
                    c => c.Actual));
            }
            else
            {
                // A row that ran, whatever its verdict. A row whose own call threw
                // (`row-error`) or whose position was wrong (`out-of-order`) still has cells
                // worth showing — the values it was given — so it renders like any other row
                // with the marker carrying the reason.
                var marker = errorCell ?? orderCell;
                var row = new SetVerificationRowRender
                {
                    RowType = errorCell != null
                        ? SetVerificationRowType.Errored
                        : orderCell != null
                            ? SetVerificationRowType.OutOfOrder
                            : SetVerificationRowType.Matched,
                    Description = marker?.DisplayText
                };

                foreach (var col in columns)
                {
                    // LAST wins. One cell per column per row is the shape both lanes produce now
                    // that TableRun.Report replaces the projected lane's echoed input cells
                    // (bobcat#471). It stays LAST rather than single so a producer that reports a
                    // column twice still shows its comparison, the thing worth showing, rather
                    // than the text the test wrote two lines above.
                    var cell = cells.LastOrDefault(c => c.Name == col);

                    // A compared column whose row threw produced nothing to compare — the cell is
                    // absent, not empty, and takes the row's own status so it is never read as a pass.
                    row.Cells.Add(new SetVerificationCellRender
                    {
                        Column = col,
                        Status = cell?.Status ?? marker?.Status ?? ResultStatus.ok,
                        DisplayText = cell?.DisplayText ?? "",
                        Expected = cell?.Expected,
                        Actual = cell?.Actual,
                        Note = cell?.Note
                    });
                }
                rows.Add(row);
            }
        }

        return new SetVerificationRender { Columns = columns, Rows = rows };
    }

    /// <summary>
    /// A table as written, before anything has been compared (bobcat#827): one <c>ok</c> cell per
    /// (row, column), so <c>ShowsStatusColumn</c> is false and the grid reads as data rather than as
    /// verdicts. What a preview shows for a step whose table is a constant at the call site — the same
    /// shape <c>ScenarioRecorder.RecordTable</c> gives an arrange table at run time, so the two
    /// render alike.
    /// </summary>
    public static SetVerificationRender FromTable(StepTable table)
    {
        var columns = table.Headers.ToList();
        var rows = table.Rows.Select(row => new SetVerificationRowRender
        {
            RowType = SetVerificationRowType.Matched,
            Cells = columns.Select((column, i) => new SetVerificationCellRender
            {
                Column = column,
                Status = ResultStatus.ok,
                DisplayText = i < row.Count ? row[i] : ""
            }).ToList()
        }).ToList();

        return new SetVerificationRender { Columns = columns, Rows = rows };
    }

    /// <summary>Whether a cell is one of a grid's rows rather than the step's own.</summary>
    internal static bool BelongsToARow(int rowIndex, string name)
        => rowIndex >= 0
           || name is "missing-row" or "extra-row"
               or DecisionTableComparer.RowErrorCell or SetVerificationComparer.OutOfOrderCell;

    private static bool belongsToARow(CellResult cell)
        => BelongsToARow(cell.RowIndex, cell.Name);

    /// <summary>
    /// A row present on only one side: the marker cell carries the human description and the
    /// row's verdict, while the per-column cells beside it carry the values to show in place.
    /// </summary>
    private static SetVerificationRowRender rowOfAbsent(
        SetVerificationRowType rowType,
        CellResult marker,
        List<CellResult> cells,
        List<string> columns,
        Func<CellResult, string?> valueOf)
    {
        var row = new SetVerificationRowRender
        {
            RowType = rowType,
            Description = marker.DisplayText
        };

        // LAST wins, for the reason the matched branch gives. Before TableRun.Report replaced the
        // projected lane's echoed input cells (bobcat#471), each column had the echo first and the
        // comparer's cell second, and taking the first left every absent row a row of blanks.
        var byColumn = columns
            .Select(col => (col, cell: cells.LastOrDefault(c => c.Name == col)))
            .ToList();

        if (byColumn.All(x => x.cell == null)) return row;

        foreach (var (col, cell) in byColumn)
        {
            row.Cells.Add(new SetVerificationCellRender
            {
                Column = col,
                Status = marker.Status,
                DisplayText = (cell == null ? null : valueOf(cell)) ?? "",
                Expected = cell?.Expected,
                Actual = cell?.Actual
            });
        }

        return row;
    }
}

public class SetVerificationRowRender
{
    public SetVerificationRowType RowType { get; init; }
    public List<SetVerificationCellRender> Cells { get; init; } = new();
    public string? Description { get; init; }

    /// <summary>
    /// A row passes when it has no bad cells. Plain input/echo cells (status <c>ok</c>)
    /// from decision tables do not count against the row.
    /// </summary>
    public bool AllCellsOk => RowType is SetVerificationRowType.Matched
                              && Cells.All(c =>
                                  c.Status is not (ResultStatus.failed or ResultStatus.invalid
                                      or ResultStatus.error or ResultStatus.missing));
}

public class SetVerificationCellRender
{
    public string Column { get; init; } = "";
    public ResultStatus Status { get; init; }
    public string DisplayText { get; init; } = "";
    public string? Expected { get; init; }
    public string? Actual { get; init; }
    public string? Note { get; init; }
}

public enum SetVerificationRowType
{
    /// <summary>A row present on both sides, whose cells carry the verdict.</summary>
    Matched,

    /// <summary>Expected and not found.</summary>
    Missing,

    /// <summary>Found and not expected.</summary>
    Extra,

    /// <summary>A row whose own call threw. <see cref="SetVerificationRowRender.Description"/> says what.</summary>
    Errored,

    /// <summary>
    /// An ordered comparison where this row's values are right but its position is not.
    /// </summary>
    OutOfOrder
}
