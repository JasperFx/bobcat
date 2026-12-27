using Bobcat.Engine;
using Bobcat.Resilience;
using Bobcat.Runtime;
using Spectre.Console;

namespace Bobcat.Rendering;

public class CommandLineRenderer
{
    private readonly IAnsiConsole? _explicitConsole;

    // Resolved per write, not captured at construction: tests (and Spectre's own test console) swap
    // AnsiConsole.Console after a renderer already exists.
    private IAnsiConsole output => (_explicitConsole ?? AnsiConsole.Console).WithUsableWidth();

    /// <summary>
    /// Whether <see cref="Render(SpecRender)"/> draws the scenario's reports. Off for a caller that
    /// writes them its own way — <see cref="SpecOutput"/> keeps them as fixed-width text grids, which
    /// a CI log and grep can read.
    /// </summary>
    public bool IncludeReports { get; init; } = true;

    /// <summary>Render to the process console.</summary>
    public CommandLineRenderer() : this(null)
    {
    }

    /// <summary>
    /// Render to <paramref name="console"/> instead of the process console — a plain-text console
    /// over a <see cref="StringWriter"/> is how a scenario reaches a test runner's per-test output
    /// (<see cref="SpecOutput"/>) without swapping the global <see cref="AnsiConsole.Console"/>,
    /// which parallel tests would race on.
    /// </summary>
    public CommandLineRenderer(IAnsiConsole? console)
    {
        _explicitConsole = console;
    }

    public void RenderFeatureHeader(string featureTitle)
    {
        output.WriteLine();
        output.MarkupLine($"[bold]Feature: {Markup.Escape(featureTitle)}[/]");
        output.MarkupLine($"[dim]{new string('═', Math.Min(featureTitle.Length + 10, 60))}[/]");
    }

    /// <summary>The rule the specifications below it claim, as <c>bobcat preview</c> prints it (bobcat#1008).</summary>
    public void RenderRule(string rule)
    {
        output.WriteLine();
        output.MarkupLine($"  [bold]Rule:[/] {Markup.Escape(rule)}");
    }

    // --- SpecRender-based rendering (primary) ---

    public void Render(SpecRender spec)
    {
        // A scenario with no steps is Bobcat's pending-specification hotspot everywhere else, and the
        // build already warns about it (BOBCAT028). Calling it OK here was the one place that did not
        // agree — a test that declares nothing has not passed anything.
        // bobcat#545: a failing Acceptance spec is its own verdict, never FAILED, and a passing one
        // says it is ready to promote -- the one thing to do about it.
        var statusIcon = spec.Steps.Count == 0 && spec.Succeeded
            ? "[yellow]PENDING[/]"
            : spec.AcceptanceFailing ? "[yellow]ACCEPTANCE: FAILING[/]"
            : spec.ReadyToPromote ? $"[green]OK[/] [cyan](acceptance — {SpecLifecycle.ReadyToPromote})[/]"
            : spec.Succeeded ? "[green]OK[/]" : "[red]FAILED[/]";

        output.WriteLine();
        output.MarkupLine($"  {Markup.Escape(spec.Title)} {statusIcon}");
        output.MarkupLine($"  [dim]{new string('─', Math.Min(spec.Title.Length + 10, 60))}[/]");
        if (spec.SharedGroup is { } group) output.MarkupLine($"    [dim]Shared group: {Markup.Escape(group)}[/]");

        if (spec.Examples is { Length: > 0 } examples) output.MarkupLine($"    [dim]Examples: {Markup.Escape(examples)}[/]");

        foreach (var step in spec.Steps)
        {
            RenderStep(step);
        }

        if (spec.Steps.Count == 0)
        {
            // A scenario with no steps is Bobcat's pending-specification hotspot everywhere else,
            // so it says so here rather than rendering as a blank that reads like a clean pass.
            output.MarkupLine("    [dim]○ this specification declares no steps[/]");
        }

        RenderExceptions(spec);

        if (spec.ScenarioFailure is { } failure)
        {
            output.WriteLine();

            // When the failure's renderer recovered a cell from its message, show the CELL — it says
            // the same thing in one line that the message says in five, and in the same shape every
            // other comparison in the report uses.
            var failureColor = spec.AcceptanceFailing ? "yellow" : "red";
            if (spec.ScenarioFailureCells.Count > 0)
            {
                foreach (var cell in spec.ScenarioFailureCells)
                {
                    output.MarkupLine(
                        $"    [{failureColor}]✗[/] {Markup.Escape(cell.Name)}: {Markup.Escape(cell.DisplayText)}");
                }
            }
            else
            {
                foreach (var line in failure.Split('\n'))
                {
                    output.MarkupLine($"    [{failureColor}]{Markup.Escape(line.TrimEnd())}[/]");
                }
            }
        }

        if (spec.Logs.Count > 0 || spec.SuppressedLogs > 0)
        {
            output.WriteLine();
            RenderLogs(spec.Logs, spec.SuppressedLogs, "  ");
        }

        if (spec.Attachments.Count > 0 || spec.SuppressedAttachments > 0)
        {
            output.WriteLine();
            foreach (var attachment in spec.Attachments)
            {
                output.MarkupLine($"    [dim]{Markup.Escape(attachment.ToString())}[/]");
            }

            if (spec.SuppressedAttachments > 0)
            {
                output.MarkupLine(
                    $"    [dim]…and {spec.SuppressedAttachments} more "
                    + $"{(spec.SuppressedAttachments == 1 ? "attachment" : "attachments")} not kept[/]");
            }
        }

        if (IncludeReports) RenderReports(spec);

        output.WriteLine();
        if (spec.AcceptanceFailing)
        {
            // The counts as they are, under the verdict that explains why a red count fails nothing.
            output.MarkupLine(
                $"  [yellow]{SpecLifecycle.FailingVerdict} — not yet passing, does not fail the build " +
                $"(Rights: {spec.Counts.Rights}, Wrongs: {spec.Counts.Wrongs}, Errors: {spec.Counts.Errors}). " +
                $"{SpecLifecycle.EnvironmentVariable}={SpecLifecycle.StrictValue} makes it a failure.[/]");
        }
        else
        {
            RenderCounts(spec.Counts, spec.Succeeded);
        }

        if (spec.DurationMs > 0)
        {
            // The step figure beside the bracket (issue #466), only where it was measured: a
            // projected scenario whose cost sits outside its steps should read that way here.
            var steps = spec.StepsMs is { } stepsMs ? $" (steps {stepsMs}ms)" : "";
            output.MarkupLine($"  [dim]Duration: {spec.DurationMs}ms{steps}[/]");
        }

        output.WriteLine();
    }

    /// <summary>
    /// The scenario's reports, after the verdict and before the figures (issue #408) — Storyteller
    /// rendered custom logging at the bottom of the specification page, for the same reason: a
    /// reader wants the verdict, then the account that explains it.
    /// </summary>
    /// <remarks>
    /// <see cref="SpecRender.Reports"/> is already filtered by
    /// <see cref="Engine.ScenarioReportVisibility"/>, so this renders what it is handed and holds no
    /// opinion about whether a passing scenario's report belongs on screen. The grid goes through
    /// <see cref="RenderSetVerification"/>, so a report's table and a set verification's table
    /// cannot look different.
    /// </remarks>
    public void RenderReports(SpecRender spec)
    {
        foreach (var report in spec.Reports)
        {
            output.WriteLine();
            output.MarkupLine($"  [dim]{Markup.Escape(report.Title)}[/]");

            RenderSetVerification(report.Grid);

            if (report.SuppressedRows > 0)
            {
                // Said, never silent. A truncation nobody mentions is how a report becomes
                // misleading rather than merely short.
                output.MarkupLine(
                    $"  [dim]…and {report.SuppressedRows} more "
                    + $"{(report.SuppressedRows == 1 ? "row" : "rows")} not shown[/]");
            }
        }
    }

    /// <summary>
    /// The exceptions a specification's steps ended in, at the bottom, formatted by Spectre.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>At the bottom, not on the step.</b> A stack trace is the longest thing in a specification
    /// report and the least useful part of scanning it: the reader wants to know WHICH step broke,
    /// and then, separately, why. Inline, one exception pushes the rest of the specification off the
    /// screen. Storyteller collected them into a block for exactly this reason.
    /// </para>
    /// <para>
    /// Only real throws appear. A gathered wrong carries a <c>SpecAssertionException</c> that was
    /// never thrown, and it has no stack — its message belongs on the step's own line, where it is.
    /// </para>
    /// <para>
    /// <b>Rendered here rather than through Spectre's own formatter</b> for one reason: the formatter
    /// cannot be told which frames to leave out, and three of the five frames in a projected step's
    /// stack are Bobcat's plumbing and the test runner's. <see cref="SpecStackTrace"/> is the rule,
    /// and the number of frames it removed is always reported.
    /// </para>
    /// </remarks>
    public void RenderExceptions(SpecRender spec)
    {
        var errored = spec.Steps.Where(x => x.Exception is not null).ToList();
        if (errored.Count == 0) return;

        foreach (var step in errored)
        {
            var exception = step.Exception!;
            var filtered = SpecStackTrace.Filter(exception);

            output.WriteLine();
            output.MarkupLine($"    [yellow]{Markup.Escape(StepText.Sentence(step.StepText))}[/]");
            output.MarkupLine(
                $"    [red]{Markup.Escape(exception.GetType().Name)}[/]: {Markup.Escape(exception.Message)}");

            foreach (var frame in filtered.Frames)
            {
                output.MarkupLine($"      [dim]{Markup.Escape(SpecStackTrace.Shorten(frame))}[/]");
            }

            if (filtered.Hidden > 0)
            {
                // Said out loud. A stack that was quietly edited is a stack a reader cannot trust.
                output.MarkupLine($"      [dim]({filtered.Hidden} framework frames hidden)[/]");
            }

            // An inner exception is usually the real story — a handler wrapping a validation failure,
            // a Task wrapping what actually threw — and Spectre's own formatter is the thing that
            // used to show it. Its stack gets the same treatment.
            for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
            {
                output.MarkupLine(
                    $"    [dim]---[/] [red]{Markup.Escape(inner.GetType().Name)}[/]: {Markup.Escape(inner.Message)}");

                var innerFrames = SpecStackTrace.Filter(inner);
                foreach (var frame in innerFrames.Frames)
                {
                    output.MarkupLine($"      [dim]{Markup.Escape(SpecStackTrace.Shorten(frame))}[/]");
                }
            }
        }
    }

    /// <summary>
    /// Renders a scenario preview (issue #208): the planned steps, each annotated with the
    /// helper method it bound to and where every parameter's value comes from.
    /// </summary>
    public void RenderPreview(PreviewRender preview)
    {
        output.WriteLine();
        var tags = preview.Tags.Length > 0
            ? " [blue]" + Markup.Escape(string.Join(" ", preview.Tags.Select(t => $"@{t}"))) + "[/]"
            : "";
        output.MarkupLine($"  {Markup.Escape(preview.Title)}{tags}");
        output.MarkupLine($"  [dim]{new string('─', Math.Min(preview.Title.Length + 10, 60))}[/]");

        if (preview.Error != null)
        {
            output.MarkupLine($"    [red]✗ {Markup.Escape(preview.Error)}[/]");
            return;
        }

        foreach (var step in preview.Steps)
        {
            var kindLabel = step.Keyword switch
            {
                { Length: > 0 } keyword => $"[dim]{Markup.Escape(keyword.PadRight(5))}[/] ",
                "" => "",
                _ => step.Kind switch
                {
                    StepKind.Given => "[dim]Given[/] ",
                    StepKind.When => "[dim]When[/]  ",
                    StepKind.Then => "[dim]Then[/]  ",
                    StepKind.SetUp => "[dim]Setup[/] ",
                    StepKind.TearDown => "[dim]Teardown[/] ",
                    _ => ""
                }
            };

            var indent = step.IsNarrative ? "    " : "      ";

            if (IsNote(step.Keyword))
            {
                output.MarkupLine($"{indent}[dim italic]» {Markup.Escape(step.StepText)}[/]");
                continue;
            }

            output.MarkupLine($"{indent}[dim]○[/] {kindLabel}{Markup.Escape(step.StepText)}");

            if (step.IsNarrative)
            {
                // A marker comment is the narrative the steps below it sit under. It has no binding
                // and saying "(no binding metadata)" about prose would read as a problem.
                continue;
            }

            if (step.Binding == null)
            {
                // Code-first specs and hand-built definitions carry no generated metadata —
                // that is not an error, so say so quietly rather than implying a broken match.
                output.MarkupLine($"{indent}  [dim]↳ (no binding metadata)[/]");
                continue;
            }

            var binding = step.Binding;

            // The expression only earns a line when it differs from the step text. In a projected
            // preview the step text IS the template, and printing it twice is the kind of noise that
            // makes a tool look like it has nothing to say.
            var expression = binding.Expression == step.StepText
                ? ""
                : $" [dim]— \"{Markup.Escape(binding.Expression)}\"[/]";

            output.MarkupLine(
                $"{indent}  [dim]↳[/] [cyan]{Markup.Escape(binding.DeclaringTypeName)}.{Markup.Escape(binding.Method)}[/]"
                + expression);

            // A constant table at the call site is a build fact like the template (bobcat#827), and
            // for a table step it is the specification. Unjudged, so no verdict column: nothing ran.
            if (step.TableGrid is { } grid) RenderSetVerification(grid);
        }
    }

    /// <summary>
    /// A block of <see cref="SpecLog"/> lines under a <c>Logs:</c> heading, with "…and N more" when
    /// the cap cut it short. Nothing at all when there is nothing to show.
    /// </summary>
    public void RenderLogs(IReadOnlyList<string> logs, int suppressed, string indent)
    {
        if (logs.Count == 0 && suppressed == 0) return;

        output.MarkupLine($"{indent}[dim]Logs:[/]");
        foreach (var log in logs)
        {
            foreach (var line in log.Split('\n'))
            {
                output.MarkupLine($"{indent}  [dim]{Markup.Escape(line.TrimEnd('\r'))}[/]");
            }
        }

        if (suppressed > 0) output.MarkupLine($"{indent}  [dim]{Markup.Escape(StepLog.MoreLine(suppressed))}[/]");
    }

    public void RenderStep(StepRender step)
    {
        var icon = step.Status switch
        {
            ResultStatus.success => "[green]✓[/]",
            ResultStatus.failed => "[red]✗[/]",
            ResultStatus.error => "[yellow]![/]",
            ResultStatus.ok => "[dim]○[/]",
            _ => "[dim]?[/]"
        };

        // The keyword as the specification wrote it wins over the kind, because `And` and `But`
        // are keywords with no kind: StepKind has no member for them, and rendering a continuation
        // as a second `Given` is a small lie the projected lane can avoid telling.
        //
        // An EMPTY keyword is a third state, and a deliberate one: a grammar may spell no keyword at
        // all, the way Storyteller and Gauge sentences read, and such a step gets no label rather
        // than falling back to a kind it never claimed.
        var kindLabel = step.Keyword switch
        {
            { Length: > 0 } keyword => $"[dim]{Markup.Escape(keyword.PadRight(5))}[/] ",
            "" => "",
            _ => step.Kind switch
            {
                StepKind.Given => "[dim]Given[/] ",
                StepKind.When => "[dim]When[/]  ",
                StepKind.Then => "[dim]Then[/]  ",
                StepKind.SetUp => "[dim]Setup[/] ",
                StepKind.TearDown => "[dim]Teardown[/] ",
                _ => ""
            }
        };

        var duration = step.DurationMs > 0 ? $" [dim]({step.DurationMs}ms)[/]" : "";
        var indent = new string(' ', 4 + step.Depth * 2);

        if (IsNote(step.Keyword))
        {
            // Text for the reader, with no verdict: no icon, no keyword column, no timing.
            output.MarkupLine($"{indent}[dim italic]» {Markup.Escape(step.StepText)}[/]");
            return;
        }
        var (sentenceMarkup, inlineCells) = sentence(step);

        if (step.NotRun)
        {
            // Greyed out whole, Storyteller's rendering for a step the run never reached.
            output.MarkupLine($"{indent}[dim]{icon} {kindLabel}{sentenceMarkup} — not run[/]");
            renderBlock(step, indent);
            return;
        }

        if (step.IsNarrative && step.Status == ResultStatus.ok)
        {
            // A marker comment nothing observed: no verdict and no duration, and NOT the ○ of a step
            // the run never reached — in a green scenario that glyph made the narrative read as
            // partly skipped (bobcat#688).
            output.MarkupLine($"{indent}[dim]· {kindLabel}{sentenceMarkup} — declared[/]");
            return;
        }

        output.MarkupLine($"{indent}{icon} {kindLabel}{sentenceMarkup}{duration}");
        renderBlock(step, indent);

        if (step.Status == ResultStatus.failed && step.ErrorMessage != null)
        {
            // A wrong says what it is, on the line, with no stack. Storyteller's whole argument for
            // StoryTellerAssert over an exception.
            foreach (var line in step.ErrorMessage.Split('\n'))
            {
                output.MarkupLine($"{indent}  [red]{Markup.Escape(line.TrimEnd())}[/]");
            }
        }
        else if (step.Status == ResultStatus.error && step.ErrorMessage != null)
        {
            // An ERROR gets one line here and its detail at the bottom of the specification — the
            // stack is the longest thing in the report and the least useful to the reader scanning
            // for which step broke. Storyteller collected exceptions in a block for the same reason.
            var exType = step.ExceptionType != null ? Markup.Escape(step.ExceptionType) : "exception";
            output.MarkupLine($"{indent}  [yellow]{exType} — see below[/]");
        }

        if (step.SetVerification != null)
        {
            RenderSetVerification(step.SetVerification);
        }

        // No "Assertion failed" line for a step with nothing else to show. The red ✗ already says the
        // step failed, and a bare Fact has nothing to add — that manufactured sentence is the noise
        // Storyteller's own StoryTellerAssert existed to replace.


        // A grid has already shown every cell that belongs to a row. Listing those again underneath
        // reads as a second, flatter report of the same comparison — but a step-level cell
        // (RowIndex < 0) is in no row, so the grid never showed it (bobcat#617).
        foreach (var cell in step.Cells)
        {
            if (step.SetVerification != null && SetVerificationRender.BelongsToARow(cell.RowIndex, cell.Name)) continue;

            // Already in the sentence, where its value was.
            if (inlineCells.Contains(cell.Name)) continue;

            var cellIcon = cell.Status switch
            {
                ResultStatus.success => "[green]✓[/]",
                ResultStatus.failed => "[red]✗[/]",
                ResultStatus.error => "[yellow]![/]",
                _ => " "
            };
            output.MarkupLine(
                $"{indent}    {cellIcon} {Markup.Escape(cell.Name)}: {Markup.Escape(cell.DisplayText)}");
        }

        // Failure evidence (issue #571): one line each, the path a reader opens.
        foreach (var attachment in step.Attachments)
        {
            output.MarkupLine($"{indent}  [dim]{Markup.Escape(attachment.ToString())}[/]");
        }

        // What the step logged through SpecLog (bobcat#547), already latched by the render model.
        RenderLogs(step.Logs, step.SuppressedLogs, indent + "  ");

        // Render diagnostics
        if (step.Diagnostics.Count > 0)
        {
            output.MarkupLine($"{indent}  [dim]Diagnostics:[/]");
            foreach (var (key, value) in step.Diagnostics)
            {
                output.MarkupLine($"{indent}    [dim]{Markup.Escape(key)}: {Markup.Escape(value)}[/]");
            }
        }
    }

    // Text of several lines the step was given (bobcat#1007), under the sentence as a table is
    private void renderBlock(StepRender step, string indent)
    {
        foreach (var line in StepText.Block(step.StepText)) output.MarkupLine($"{indent}      [dim]{Markup.Escape(line)}[/]");
    }

    /// <summary>
    /// A step's sentence as markup, with its input values in <b>italics</b>.
    /// </summary>
    /// <remarks>
    /// Storyteller set a sentence's input cells apart from its prose, and it earns its keep: a step
    /// reads as a sentence and the one thing anyone scans for is which parts of it were the data.
    /// The spans come from the substitution itself rather than from searching the finished text for
    /// the values, so a value that also occurs in the prose cannot mark the wrong run of characters.
    /// </remarks>
    /// <summary>Whether a step is a note (<see cref="ScenarioRecorder.Note"/>) rather than a step.</summary>
    public static bool IsNote(string? keyword)
        => string.Equals(keyword, ScenarioRecorder.NoteKeyword, StringComparison.Ordinal);

    public static string Sentence(StepRender step) => sentence(step).Markup;

    /// <summary>
    /// The names of the cells <see cref="Sentence"/> rendered inside the sentence, which therefore
    /// need no line of their own underneath.
    /// </summary>
    public static ISet<string> CellsRenderedInline(StepRender step) => sentence(step).Inline;

    /// <summary>
    /// The sentence as markup, and which cells were written into it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A comparison renders where its value was, not on a line below.</b> Storyteller put the
    /// verdict in the sentence's own cell, and the reason is that the sentence already says what the
    /// value means: <c>the Sum should be 6</c> with <c>6</c> green has said everything a
    /// <c>✓ Sum: 6</c> line underneath would, in a third of the space, and a step with two
    /// comparisons stops being four lines.
    /// </para>
    /// <para>
    /// A failure takes the value's place rather than sitting beside it, so
    /// <c>the Sum should be expected '6', got '8'</c> reads as the correction to that exact word.
    /// </para>
    /// <para>
    /// <b>A cell with nowhere to go keeps its line.</b> The join is the placeholder name, so a cell
    /// whose name matches no placeholder — and every cell in a lane that records no spans at all —
    /// still reports underneath. Dropping those would lose the only place the value appears.
    /// </para>
    /// </remarks>
    private static (string Markup, HashSet<string> Inline) sentence(StepRender step)
    {
        var inline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var text = StepText.Sentence(step.StepText);
        if (step.ValueSpans.Count == 0) return (Markup.Escape(text), inline);

        // Only a scalar comparison competes for a place in the sentence. A grid's cells belong to a
        // row (RowIndex >= 0) and an input echo carries no verdict, so neither is a candidate.
        var verdicts = step.Cells
            .Where(c => c.RowIndex < 0
                        && c.Status is ResultStatus.success or ResultStatus.failed or ResultStatus.error)
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var markup = new System.Text.StringBuilder();
        var at = 0;

        foreach (var span in step.ValueSpans.OrderBy(x => x.Start))
        {
            if (span.Start < at || span.Start + span.Length > text.Length) continue;

            markup.Append(Markup.Escape(text[at..span.Start]));

            var written = text.Substring(span.Start, span.Length);

            if (span.Name is { Length: > 0 } name
                && verdicts.TryGetValue(name, out var cell))
            {
                inline.Add(cell.Name);

                markup.Append(cell.Status switch
                {
                    // The value the specification wrote, in green: it is what happened.
                    ResultStatus.success => $"[green]{Markup.Escape(written)}[/]",

                    // The correction, in the value's place.
                    ResultStatus.failed => $"[red]{Markup.Escape(cell.DisplayText)}[/]",
                    _ => $"[yellow]{Markup.Escape(cell.DisplayText.Length > 0 ? cell.DisplayText : written)}[/]"
                });
            }
            else
            {
                markup.Append("[italic]").Append(Markup.Escape(written)).Append("[/]");
            }

            at = span.Start + span.Length;
        }

        markup.Append(Markup.Escape(text[at..]));
        return (markup.ToString(), inline);
    }

    /// <summary>
    /// One line of the grid for a row present on only one side: its own values where it has
    /// them, and a placeholder per column when the producer carried only a description.
    /// </summary>
    private static List<string> absentRow(SetVerificationRender sv, SetVerificationRowRender row,
        int rowNum, string colour, string label, string placeholder)
    {
        var cols = new List<string> { $"[dim]{rowNum}[/]" };

        if (row.Cells.Count > 0)
        {
            foreach (var cell in row.Cells)
            {
                var text = string.IsNullOrEmpty(cell.DisplayText) ? placeholder : cell.DisplayText;
                cols.Add($"[{colour}]{Markup.Escape(text)}[/]");
            }
        }
        else
        {
            cols.AddRange(sv.Columns.Select(_ => $"[{colour}]{placeholder}[/]"));
        }

        cols.Add($"[{colour}]{label}[/]");
        return cols;
    }

    /// <summary>
    /// Whether a grid has anything to report in a Status column: a row present on only one side, a
    /// row that threw or turned up in the wrong place, or any cell carrying a verdict of its own.
    /// </summary>
    /// <remarks>
    /// <b>An arrange table is data, not a judgement.</b> <c>Given the names are</c> hands a grammar
    /// three names; every cell is an echo of what the document wrote and nothing has been compared,
    /// so a Status column reading <c>OK</c> three times says only that the table was read. Dropping
    /// it is what lets an input table read as data and a comparison grid read as verdicts — which is
    /// the distinction the column exists to draw, and it cannot draw it if it is always there.
    /// <para>
    /// A <see cref="ResultStatus.success"/> cell is a verdict and keeps the column: something agreed.
    /// Only <see cref="ResultStatus.ok"/> — the status an input echo carries — is silent.
    /// </para>
    /// </remarks>
    public static bool ShowsStatusColumn(SetVerificationRender sv)
        => sv.Rows.Any(row => row.RowType != SetVerificationRowType.Matched
                              || row.Cells.Any(cell => cell.Status != ResultStatus.ok));

    /// <summary>
    /// The header of the verdict column: <c>Verdict</c>, unless the grid already has a column of that name, when
    /// it is <c>Bobcat verdict</c>, so the grid never shows two columns with the same header. Always
    /// <c>Verdict</c> rather than <c>Status</c> first (bobcat#682): a type with its own <c>Status</c> member got
    /// a different header from every other grid in the same spec.
    /// </summary>
    public static string VerdictColumnHeader(SetVerificationRender sv)
    {
        string[] candidates = ["Verdict", "Bobcat verdict"];
        return candidates.FirstOrDefault(candidate => !sv.Columns.Any(column =>
                   string.Equals(column.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
               ?? "Bobcat verdict";
    }

    public void RenderSetVerification(SetVerificationRender sv)
    {
        if (sv.Columns.Count == 0) return;

        var judged = ShowsStatusColumn(sv);

        var table = new Spectre.Console.Table();
        table.Border(TableBorder.Rounded);
        table.AddColumn(new TableColumn("[dim]#[/]").Centered());
        foreach (var col in sv.Columns)
        {
            table.AddColumn(new TableColumn(Markup.Escape(col)));
        }

        if (judged) table.AddColumn(new TableColumn($"[dim]{Markup.Escape(VerdictColumnHeader(sv))}[/]").Centered());

        var rowNum = 0;
        foreach (var row in sv.Rows)
        {
            rowNum++;
            switch (row.RowType)
            {
                case SetVerificationRowType.Missing:
                {
                    // The expected values of the row that never showed up — a row of dashes
                    // told you a row was missing but never which one.
                    table.AddRow(absentRow(sv, row, rowNum, "red", "MISSING", "-").ToArray());
                    break;
                }
                case SetVerificationRowType.Extra:
                {
                    table.AddRow(absentRow(sv, row, rowNum, "red", "EXTRA", "...").ToArray());
                    break;
                }
                default:
                {
                    var values = new List<string> { $"[dim]{rowNum}[/]" };
                    foreach (var cell in row.Cells)
                    {
                        values.Add(cell.Status switch
                        {
                            ResultStatus.success => $"[green]{Markup.Escape(cell.DisplayText)}[/]",
                            ResultStatus.failed => $"[red]{Markup.Escape(cell.DisplayText)}[/]",
                            // A compared column whose row threw produced nothing to compare.
                            ResultStatus.error when cell.DisplayText.Length == 0 => "[red]![/]",
                            _ => Markup.Escape(cell.DisplayText)
                        });
                    }

                    // The Status column is the whole reason a set verification is worth reading as a
                    // grid, so the four outcomes it can report have to be told apart at a glance.
                    // The WORD says which kind, and the COLOUR says how bad:
                    //
                    //   OK       green   matched, and in the position the document wrote it
                    //   ORDER    yellow  matched on every column — only the position is wrong, so the
                    //                    row's own values stay green and the reader looks at the order
                    //   MISSING  red     the document expects it and the system never produced it
                    //   EXTRA    red     the system produced it and the document does not describe it
                    //   FAIL     red     matched to a row, and a column disagreed
                    //
                    // EXTRA was yellow and is now red: a set verification says the set is exactly
                    // this, so an unexpected row is as much a disagreement as an absent one — the
                    // comparer has always failed the step for it. ORDER keeps yellow for the opposite
                    // reason: every value agreed, which is a different finding from a wrong value and
                    // reads differently when strict ordering is the claim being tested.
                    if (judged)
                    {
                        values.Add(row.RowType switch
                        {
                            SetVerificationRowType.Errored => "[red]ERROR[/]",
                            SetVerificationRowType.OutOfOrder => "[yellow]ORDER[/]",
                            _ => row.AllCellsOk ? "[green]OK[/]" : "[red]FAIL[/]"
                        });
                    }
                    table.AddRow(values.ToArray());
                    break;
                }
            }
        }

        output.Write(table);

        // A row's own reason — the exception it threw, or where an out-of-order row really was —
        // under the grid rather than squeezed into a cell, because it is a sentence and the cell
        // is as wide as its column.
        var rowNumber = 0;
        foreach (var row in sv.Rows)
        {
            rowNumber++;
            if (row.RowType is not (SetVerificationRowType.Errored or SetVerificationRowType.OutOfOrder)) continue;
            if (string.IsNullOrEmpty(row.Description)) continue;

            output.MarkupLine($"  [red]row {rowNumber}:[/] {Markup.Escape(row.Description!)}");
        }
    }

    public void RenderCounts(Counts counts) => RenderCounts(counts, counts.Succeeded);

    /// <summary>
    /// The counts, with the verdict word supplied by the caller rather than derived from the
    /// figures.
    /// </summary>
    /// <remarks>
    /// A specification can fail with every count at zero — an assertion library threw between steps,
    /// or nothing got far enough to make a claim — and <c>Counts.Succeeded</c> reads "no wrongs, no
    /// errors" and says <i>Succeeded</i>. Printing that in green under a red heading is the one
    /// contradiction a report must never contain, so the outcome is passed in by whoever knows it.
    /// </remarks>
    public void RenderCounts(Counts counts, bool succeeded)
    {
        var color = succeeded ? "green" : "red";
        var word = succeeded ? "Succeeded" : "Failed";
        output.MarkupLine(
            $"  [{color}]{word} with Rights: {counts.Rights}, Wrongs: {counts.Wrongs}, Errors: {counts.Errors}[/]");
    }

    /// <summary>
    /// Where the run spent its time (issue #142): the slowest scenarios with their share of the
    /// measured time, what the costliest grammar steps and lifecycle points cost across the
    /// whole suite, the largest stretches no stop point owns, and the scenarios that assert
    /// nothing. Report, don't act — evidence for a judgement, never a verdict. Silent when
    /// nothing was measured and nothing is flagged. The console shows a summary; the JSON
    /// artifact carries every figure.
    /// </summary>
    public void RenderTimingSummary(SuiteTiming timing)
    {
        if (!timing.IsMeasured && timing.WithoutAssertions.Count == 0) return;

        output.WriteLine();
        output.MarkupLine(
            $"  [bold]Timing[/] [grey]— {SuiteTiming.Humanize(timing.Measured)} measured across " +
            $"{timing.Scenarios.Count} scenario(s){(timing.Unmeasured > 0 ? $", {timing.Unmeasured} unmeasured (figures are a floor)" : "")}[/]");

        foreach (var scenario in timing.Slowest(3))
        {
            var share = timing.Share(scenario.WallClock);
            var shareText = share is { } s ? $" ({SuiteTiming.Percent(s)} of measured time)" : "";

            // Unmeasured lifecycle (a projected scenario, issue #466) reads as what is outside the
            // steps, never as "lifecycle 0ms".
            var rest = scenario.Lifecycle is { } lifecycle
                ? $"lifecycle {SuiteTiming.Humanize(lifecycle)}"
                : $"outside steps {SuiteTiming.Humanize(scenario.Unowned)}";
            output.MarkupLine(
                $"    [grey]•[/] {Markup.Escape(scenario.Title)} " +
                $"[grey]{SuiteTiming.Humanize(scenario.WallClock)}{shareText} — " +
                $"steps {SuiteTiming.Humanize(scenario.Steps)}, {rest}[/]");
        }

        foreach (var step in timing.Steps.Take(3))
        {
            output.MarkupLine(
                $"    [grey]step[/] [italic]{Markup.Escape(step.Text)}[/] " +
                $"[grey]cost {SuiteTiming.Humanize(step.Total)} across {step.Occurrences} occurrence(s)[/]");
        }

        foreach (var point in timing.Lifecycle.Take(3))
        {
            output.MarkupLine(
                $"    [grey]lifecycle[/] {Markup.Escape(point.Text)} " +
                $"[grey]cost {SuiteTiming.Humanize(point.Total)} across {point.Occurrences} scenario(s)[/]");
        }

        if (!timing.LifecycleMeasured && timing.IsMeasured)
        {
            output.MarkupLine(
                "    [grey]lifecycle not measured -- fixture setup belongs to the test runner in the projected lane[/]");
        }

        // A 100ms console floor keeps micro-gaps (observer callbacks, loop overhead) from
        // burying the real ones; the JSON carries them all, so nothing is silently dropped.
        var notable = timing.Gaps.Where(g => g.Duration >= TimeSpan.FromMilliseconds(100)).ToList();
        // With no lifecycle points the only stop points are steps, so a gap is time outside any
        // step and nothing more is known about it.
        var gapLabel = timing.LifecycleMeasured ? "unowned" : "outside any step (unattributed)";
        foreach (var gap in notable.Take(3))
        {
            output.MarkupLine(
                $"    [yellow]⏳ {SuiteTiming.Humanize(gap.Duration)} {gapLabel}[/] [grey]in {Markup.Escape(gap.Scenario)} " +
                $"between '{Markup.Escape(gap.After)}' and '{Markup.Escape(gap.Before)}'[/]");
        }

        if (notable.Count > 3)
        {
            output.MarkupLine($"    [grey]… {notable.Count - 3} more gap(s) over 100ms in the JSON output[/]");
        }

        if (timing.WithoutAssertions.Count > 0)
        {
            output.MarkupLine(
                $"  [yellow]⚠ {timing.WithoutAssertions.Count} scenario(s) ran steps but asserted nothing[/]");
            foreach (var uid in timing.WithoutAssertions)
            {
                output.MarkupLine($"    [yellow]•[/] {Markup.Escape(uid)}");
            }
        }
    }

    public void Render(Line line)
    {
        output.MarkupLine(string.Concat(line.Cells.Select(ToMarkup)));
    }

    public static string ToMarkup(Cell cell)
    {
        return cell.Mode switch
        {
            Mode.Text => Markup.Escape(cell.Text),
            Mode.Input => $"[italic]{Markup.Escape(cell.Text)}[/]",
            Mode.Right => $"[green italic]{Markup.Escape(cell.Text)}[/]",
            Mode.Error => $"[yellow italic]{Markup.Escape(cell.Text)}[/]",
            Mode.Wrong => $"[red italic]{Markup.Escape(cell.Text)}[/]",
            _ => Markup.Escape(cell.Text)
        };
    }
}
