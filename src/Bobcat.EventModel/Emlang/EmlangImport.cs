using System.Text;

namespace Bobcat.EventModel.Emlang;

public sealed record EmlangImportResult(ImportedEventModel Model, IReadOnlyList<string> Report)
{
    /// <summary>
    /// bobcat#454: every guess the import made and every gap it found, each with a stable code, its
    /// evidence and the flag that settles it. The same sentences are in <see cref="Report"/>.
    /// </summary>
    public IReadOnlyList<ImportCallout> Callouts { get; init; } = [];

    /// <summary>The board as imported: only the chapters asked for, which is the board the spec writer reads.</summary>
    public EmlangBoard? Board { get; init; }
}

/// <summary>
/// Segments an emlang board into curated slices (issue #202). An emlang chapter is a persona
/// timeline holding many slices, and the export's only structure is step order — so this is a
/// pure, deliberately conservative interpretation that reports every guess it makes. The output
/// is a curated file a human corrects, not a descriptor: emlang → curated → descriptor, one
/// loader, two front doors.
/// </summary>
/// <remarks>
/// The rules, in order of application to a chapter's step run:
/// <list type="bullet">
/// <item>A <c>c:</c> starts a slice named for the command; the <c>e:</c> steps that follow it
/// (until the next screen, command, or view) are its emitted events.</item>
/// <item>A command with a <c>triggeredBy</c> prop — or a <c>System/</c> actor and no preceding
/// screen — is an <c>Automation</c> slice (kind <c>MessageHandler</c>); anything else is a
/// <c>Command</c> slice triggered by the last unconsumed screen (<c>Human</c>). A command with no
/// screen of its own takes the last screen in its lane (its actor), called out as
/// <c>trigger-inherited</c> (bobcat#896): a screen named for the command it triggers is that
/// command's form, and a screen an event follows shows an outcome, so neither is carried on.</item>
/// <item>A <c>v:</c> becomes a <c>View</c> slice for that read model; its sample-data props are
/// kept as element hints.</item>
/// <item>An <c>x:</c> becomes a prose hotspot on the open slice.</item>
/// <item>A chapter's GWT tests attach to the slice whose command the <c>when</c> names (or the
/// view slice its <c>then</c> asserts), becoming curated scenarios.</item>
/// <item>The same command or read model appearing in several chapters folds into one slice —
/// slice name is the merge key everywhere.</item>
/// </list>
/// </remarks>
public static class EmlangImport
{
    private static readonly string[] SpecialProps = ["triggeredBy", "module", "cascadedTo"];

    public static EmlangImportResult ToCurated(EmlangBoard board, string modelName, string? @namespace = null)
        => ToCurated(board, modelName, @namespace, null);

    /// <inheritdoc cref="ToCurated(EmlangBoard, string, string?)"/>
    /// <param name="aggregates">
    /// <c>--aggregate Slice=Type</c> overrides (bobcat#444), which win over the aggregates inferred from
    /// the examples. Empty or null infers every one, and calls each out.
    /// </param>
    public static EmlangImportResult ToCurated(EmlangBoard board, string modelName, string? @namespace,
        IReadOnlyList<AggregateOverride>? aggregates)
        => ToCurated(board, modelName, @namespace, aggregates, null);

    /// <inheritdoc cref="ToCurated(EmlangBoard, string, string?, IReadOnlyList{AggregateOverride}?)"/>
    /// <param name="chapters">
    /// Import only these chapters (bobcat#454); every chapter when null or empty. The rest of the board
    /// is still read, as evidence: an example whose only earlier event comes from a chapter left out
    /// is called out as possibly starting the stream (<see cref="ImportCalloutCodes.StreamStartFromUnimportedChapter"/>).
    /// </param>
    /// <exception cref="ArgumentException">A chapter the board does not have.</exception>
    public static EmlangImportResult ToCurated(EmlangBoard board, string modelName, string? @namespace,
        IReadOnlyList<AggregateOverride>? aggregates, IReadOnlyCollection<string>? chapters)
        => ToCurated(board, modelName, @namespace, aggregates, chapters, null);

    /// <inheritdoc cref="ToCurated(EmlangBoard, string, string?, IReadOnlyList{AggregateOverride}?, IReadOnlyCollection{string}?)"/>
    /// <param name="labels">
    /// What the code already calls the board's titles (bobcat#935): a card or field titled with a type's or member's
    /// <c>[EventModelLabel]</c> is read as that type or member before any name is inferred (<see cref="ResolveTitles"/>).
    /// Null, or labels with nothing labelled, imports exactly as before.
    /// </param>
    public static EmlangImportResult ToCurated(EmlangBoard board, string modelName, string? @namespace,
        IReadOnlyList<AggregateOverride>? aggregates, IReadOnlyCollection<string>? chapters, ImportLabels? labels)
    {
        var titles = new List<ImportCallout>();
        if (labels is { HasLabels: true }) board = ResolveTitles(board, labels, titles);

        var whole = board;
        board = SelectChapters(board, chapters);
        var unimported = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var chapter in whole.Chapters.Where(x => !board.Chapters.Contains(x)))
        {
            foreach (var step in chapter.Steps.Where(x => x.Kind == EmlangElementKind.Event))
            {
                unimported.TryAdd(AggregateInference.Name(step.Label), chapter.ChapterTitle);
            }
        }

        var model = new ImportedEventModel { Schema = 1, Model = modelName, Namespace = @namespace };
        var report = titles.Select(ImportLabels.ReportLine).ToList();
        var byName = new Dictionary<string, CuratedSlice>(StringComparer.Ordinal);

        // bobcat#890: a whole import folds a command or view several chapters repeat into the slice of the first
        // chapter that names it, so a slice whose first chapter was left out is that chapter's, not this import's
        var context = new Segmentation(model, byName, report, foreignSlices(whole, board));

        var shape = new List<ImportCallout>();
        var touched = new Dictionary<EmlangChapter, List<CuratedSlice>>();
        foreach (var chapter in board.Chapters)
        {
            touched[chapter] = segmentChapter(chapter, context, shape);
        }

        foreach (var chapter in board.Chapters)
        {
            attachTests(chapter, touched[chapter], context, shape);
        }

        if (context.Unfilled.Count > 0)
        {
            report.Add($"{context.Unfilled.Count} example step(s) give only empty values, read as not filled in and left out: {string.Join("; ", context.Unfilled)}.");
        }

        shape.AddRange(foreignCallouts(context));
        shape.AddRange(placeDroppedEvents(context));

        report.Add($"{model.Slices.Count} slice(s) from {board.Chapters.Count} chapter(s).");

        // bobcat#444: every command gets an aggregate, declared or inferred, and every inference is said
        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in board.Chapters.SelectMany(x => x.Steps)
                     .Where(x => x.Kind == EmlangElementKind.Event && x.Stream is { Length: > 0 }))
        {
            declared.TryAdd(PascalName(step.Label), step.Stream!);
        }

        var callouts = AggregateInference.Apply(model, declared, aggregates, report, unimported);

        // After the aggregates, which reset each slice's callouts before writing their own
        foreach (var inherited in shape.Where(x => x.Code == ImportCalloutCodes.TriggerInherited))
        {
            byName[inherited.Slice].Callouts.Add(inherited.Message);
        }

        shape.AddRange(boardShape(model, report));
        return new EmlangImportResult(model, report) { Callouts = [.. titles, .. callouts, .. shape], Board = board };
    }

    // ---- titles in the domain's language (bobcat#935) ------------------------------------------------

    /// <summary>
    /// The board with every title the code already labels replaced by the code's name for it (bobcat#935): a command,
    /// event or read model card titled with a type's <c>[EventModelLabel]</c> (or spelled like the type's name) becomes
    /// that type, an aggregate (an event's stream) likewise, a field of a resolved type the member labelled with its
    /// title, and an example value of an enum member the member labelled with it. Every reader of an emlang board or an
    /// eventmodelers.ai export (<see cref="EventModelersJsonReader"/>) produces this same <see cref="EmlangBoard"/>, so
    /// this is where their titles are resolved, before <see cref="PascalName"/> infers a name from any of them.
    /// </summary>
    /// <remarks>
    /// A title the code does not label stays as the board wrote it, so the import infers its name as before; when the
    /// code carries labels, it is called out (<c>title-matches-no-label</c>, or <c>title-label-ambiguous</c> when two
    /// types share the label) in <paramref name="callouts"/>. Screens, exceptions and chapters are no types and are
    /// left alone.
    /// </remarks>
    public static EmlangBoard ResolveTitles(EmlangBoard board, ImportLabels labels, ICollection<ImportCallout> callouts)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(labels);
        if (!labels.HasLabels) return board;

        var titles = new BoardTitles(labels, callouts);
        return new EmlangBoard(board.Chapters.Select(chapter => chapter with
        {
            Steps = chapter.Steps.Select(titles.Step).ToList(),
            Tests = chapter.Tests.Select(titles.Test).ToList(),
        }).ToList());
    }

    /// <summary>One board's title resolution: every rewrite asks <see cref="ImportLabels"/>, and collects what it calls out.</summary>
    private sealed class BoardTitles(ImportLabels labels, ICollection<ImportCallout> callouts)
    {
        private static bool isType(EmlangElementKind kind) => kind is EmlangElementKind.Command or EmlangElementKind.Event or EmlangElementKind.View;

        /// <summary>The code type a title stands for, or null when it is to be inferred as before.</summary>
        private string? typeOf(string title) => labels.Type(title, PascalName, callouts);

        private string name(string title) => typeOf(title) ?? title;

        public EmlangStep Step(EmlangStep step)
        {
            var stream = step.Stream is { Length: > 0 } s ? name(s) : step.Stream;
            if (!isType(step.Kind)) return stream == step.Stream ? step : step with { Stream = stream };

            var type = typeOf(step.Label);
            return step with
            {
                Label = type ?? step.Label,
                Stream = stream,
                Props = Props(type, step.Props),
                Values = values(type, step.Values),
                Identities = members(type, step.Identities),
                Generated = members(type, step.Generated),
                TagFields = members(type, step.TagFields),
                Fields = step.Fields.Select(x => field(type, x)).ToList(),
            };
        }

        public EmlangTest Test(EmlangTest test)
        {
            // The scenario as the reader stated it, resolved the same way, so the specification body and the
            // element-naming shape agree
            var model = Scenario(test.Model);
            return test with
            {
                Given = test.Given.Select(reference).ToList(), When = test.When.Select(reference).ToList(),
                Then = test.Then.Select(reference).ToList(), Model = model,
            };
        }

        private EmlangRef reference(EmlangRef reference)
        {
            if (!isType(reference.Kind)) return reference;

            var type = typeOf(reference.Label);
            return reference with
            {
                Label = type ?? reference.Label,
                Props = Props(type, reference.Props),
                Values = values(type, reference.Values),
            };
        }

        public Scenarios.ScenarioModel Scenario(Scenarios.ScenarioModel model) => model with
        {
            GivenEvents = model.GivenEvents.Select(x => x with
            {
                Event = name(x.Event),
                Values = Props(typeOf(x.Event), x.Values),
                Stream = x.Stream is { Length: > 0 } stream ? name(stream) : x.Stream,
            }).ToList(),
            Context = model.Context.Select(x => x with
            {
                ReadModel = name(x.ReadModel),
                Values = Props(typeOf(x.ReadModel), x.Values),
                Rows = x.Rows?.Select(row => Props(typeOf(x.ReadModel), row)).ToList(),
            }).ToList(),
            Act = model.Act switch
            {
                Scenarios.MessageReceived m => m with { Message = name(m.Message), Values = Props(typeOf(m.Message), m.Values) },
                Scenarios.MessagePublished m => m with { Message = name(m.Message), Values = Props(typeOf(m.Message), m.Values) },
                Scenarios.HttpRequest { Body: { } body } h => h with { Body = name(body), Values = Props(typeOf(body), h.Values) },
                Scenarios.ReadModelQueried q => q with { ReadModel = name(q.ReadModel) },
                Scenarios.ForeignEventReceived f => f with { Event = name(f.Event), Values = Props(typeOf(f.Event), f.Values) },
                var other => other,
            },
            Outcomes = model.Outcomes.Select(outcome).ToList(),
        };

        private Scenarios.ScenarioOutcome outcome(Scenarios.ScenarioOutcome outcome) => outcome switch
        {
            Scenarios.EventEmitted e => e with
            {
                Event = name(e.Event),
                Values = Props(typeOf(e.Event), e.Values),
                Stream = e.Stream is { Length: > 0 } stream ? name(stream) : e.Stream,
                IgnoredMembers = members(typeOf(e.Event), e.IgnoredMembers),
            },
            Scenarios.ReadModelOutcome r => r with
            {
                ReadModel = name(r.ReadModel),
                Values = Props(typeOf(r.ReadModel), r.Values),
                Rows = r.Rows.Select(row => Props(typeOf(r.ReadModel), row)).ToList(),
            },
            Scenarios.MessageCaused m => m with { Message = name(m.Message), Values = Props(typeOf(m.Message), m.Values) },
            _ => outcome,
        };

        /// <summary>The member of <paramref name="type"/> a field title stands for, else the title.</summary>
        private string member(string? type, string title)
            => type is null ? title : labels.Field(type, title, PascalName, callouts) ?? title;

        private IReadOnlyList<string> members(string? type, IReadOnlyList<string> titles)
            => type is null || titles.Count == 0 ? titles : titles.Select(x => member(type, x)).ToList();

        /// <summary>Field titles to members, and each value an enum member's label to that member.</summary>
        public IReadOnlyDictionary<string, string> Props(string? type, IReadOnlyDictionary<string, string> props)
        {
            if (type is null || props.Count == 0) return props;

            var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in props)
            {
                var field = member(type, key);
                resolved[field] = labels.Value(type, field, value, callouts) ?? value;
            }

            return resolved;
        }

        private IReadOnlyDictionary<string, object?> values(string? type, IReadOnlyDictionary<string, object?> values)
        {
            if (type is null || values.Count == 0) return values;

            var resolved = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, value) in values)
            {
                var field = member(type, key);
                resolved[field] = value is string text ? labels.Value(type, field, text, callouts) ?? text : value;
            }

            return resolved;
        }

        private EmlangField field(string? type, EmlangField field)
        {
            var schema = field.Schema is { Length: > 0 } s ? typeOf(s) : null;
            return field with
            {
                Name = member(type, field.Name),
                Schema = schema ?? field.Schema,
                Subfields = field.Subfields.Select(x => this.field(schema, x)).ToList(),
            };
        }
    }

    /// <summary>
    /// The board cut to the named chapters (bobcat#454), in the board's order; the whole board when
    /// none are named.
    /// </summary>
    /// <exception cref="ArgumentException">A chapter the board does not have, with the ones it does.</exception>
    public static EmlangBoard SelectChapters(EmlangBoard board, IReadOnlyCollection<string>? chapters)
    {
        if (chapters is null || chapters.Count == 0) return board;

        // A name selects the board's chapter of that name (every slice in it) or, as before, the
        // one slice of that name (bobcat#845)
        var unknown = chapters.Where(x => board.Chapters.All(c => c.Name != x && c.ChapterTitle != x)).ToList();
        if (unknown.Count > 0)
        {
            var known = board.Chapters.Select(x => x.ChapterTitle).Distinct(StringComparer.Ordinal);
            throw new ArgumentException(
                $"No chapter named {string.Join(", ", unknown.Select(x => $"'{x}'"))}. The board has: {string.Join(", ", known)}",
                nameof(chapters));
        }

        return new EmlangBoard(board.Chapters.Where(x => chapters.Contains(x.Name) || chapters.Contains(x.ChapterTitle)).ToList());
    }

    /// <returns>Every slice the chapter opened or folded into, in order.</returns>
    /// <param name="shape">Where the board's own gaps are called out (bobcat#847): a screen no command follows, an exception no command precedes.</param>
    private static List<CuratedSlice> segmentChapter(EmlangChapter chapter, Segmentation context, List<ImportCallout> shape)
    {
        var (model, byName, report, _) = context;
        string? pendingScreen = null;

        // bobcat#896: the screen a lane's later commands are triggered by when no screen comes right before them
        string? pendingActor = null;
        var pendingShowsOutcome = false;
        var laneScreens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var carriedUnused = new List<string>();
        CuratedSlice? current = null;
        var touched = new List<CuratedSlice>();

        // Issue #422: events before any command are not orphans until the chapter says so. The
        // next command is an automation triggered by the last of them (a processor slice), or the
        // next view folds them; only what neither takes is reported, at the chapter's end.
        var unattached = new List<EmlangStep>();

        // bobcat#891: the unattached events that came after the pending screen, which no command takes as its trigger
        var afterScreen = new List<EmlangStep>();

        // Issue #297: the events a view folds are the `e:` steps since the chapter start or the
        // last `v:`. The segmentation already used that run to decide a `v:` opens a View slice;
        // now the run is recorded on the slice as ConsumedEvents rather than discarded.
        var pendingViewInputs = new List<string>();

        foreach (var step in chapter.Steps)
        {
            switch (step.Kind)
            {
                case EmlangElementKind.Screen:
                    if (pendingScreen is not null)
                    {
                        // bobcat#896: the first of two screens in a row is carried to the lane's later commands; it
                        // triggers nothing only if none takes it, or if it showed an outcome
                        if (pendingShowsOutcome)
                        {
                            triggerWithoutCommand(chapter, pendingScreen, report, shape);
                        }
                        else
                        {
                            laneScreens[pendingActor!] = pendingScreen;
                            if (!carriedUnused.Contains(pendingScreen)) carriedUnused.Add(pendingScreen);
                        }
                    }

                    pendingScreen = step.Label;
                    pendingActor = step.Actor;
                    pendingShowsOutcome = false;
                    current = null;
                    break;

                case EmlangElementKind.Command:
                    // bobcat#891: an event after the screen that triggers this command is no trigger of it, and
                    // nothing else has taken it. Where it goes is settled once the examples are attached
                    foreach (var dropped in unattached.Where(x => afterScreen.Contains(x)))
                    {
                        context.Dropped.Add(new DroppedEvent(chapter, dropped, $"follows screen '{pendingScreen}' and no command"));
                    }

                    // bobcat#896: a screen an event follows shows an earlier command's outcome, so the lane's own screen
                    // wins over it; with none, it is still the next command's trigger
                    var laneScreen = laneScreens.GetValueOrDefault(step.Actor);
                    var outcome = pendingScreen is not null && pendingShowsOutcome && laneScreen is not null ? pendingScreen : null;
                    var ownScreen = outcome is null ? pendingScreen : null;
                    var inherited = ownScreen is null ? laneScreen : null;
                    var triggeringEvent = unattached.Where(x => !afterScreen.Contains(x)).LastOrDefault()?.Label;

                    if (context.Foreign.TryGetValue(PascalName(step.Label), out var owner))
                    {
                        current = context.ForeignSlice(chapter, step, owner, "command");
                    }
                    else
                    {
                        var opened = !byName.ContainsKey(PascalName(step.Label));
                        current = commandSlice(chapter, step, ownScreen, triggeringEvent, inherited, model, byName, report);
                        if (!touched.Contains(current)) touched.Add(current);

                        if (opened && inherited is not null && current.Trigger is { Kind: "Human" } trigger && trigger.Label == inherited)
                        {
                            carriedUnused.Remove(inherited);
                            triggerInherited(chapter, step, current, inherited, outcome, report, shape);
                        }
                    }

                    // bobcat#896: the screen this command was triggered from carries on to the lane's later commands,
                    // unless it is this command's own form (named for it) or showed an earlier command's outcome
                    if (pendingScreen is not null && !pendingShowsOutcome
                                                  && !PascalName(pendingScreen).Equals(PascalName(step.Label), StringComparison.Ordinal))
                    {
                        laneScreens[pendingActor!] = pendingScreen;
                    }

                    pendingScreen = null;
                    pendingActor = null;
                    pendingShowsOutcome = false;
                    unattached.Clear();
                    afterScreen.Clear();
                    break;

                case EmlangElementKind.Event:
                    var eventName = PascalName(step.Label);
                    if (!pendingViewInputs.Contains(eventName)) pendingViewInputs.Add(eventName);

                    if (current is null)
                    {
                        unattached.Add(step);
                        if (pendingScreen is not null)
                        {
                            afterScreen.Add(step);
                            pendingShowsOutcome = true;
                        }

                        break;
                    }

                    addEvent(current, step);
                    break;

                case EmlangElementKind.View:
                    if (context.Foreign.TryGetValue(PascalName(step.Label), out var viewOwner))
                    {
                        context.ForeignSlice(chapter, step, viewOwner, "view");
                    }
                    else
                    {
                        var view = viewSlice(chapter, step, pendingViewInputs, model, byName, report);
                        if (!touched.Contains(view)) touched.Add(view);
                    }

                    pendingViewInputs = new List<string>();
                    unattached.Clear();
                    afterScreen.Clear();
                    current = null;
                    break;

                case EmlangElementKind.Error:
                    if (current is null)
                    {
                        var orphan = $"⚠ chapter '{chapter.Name}': exception '{step.Label}' has no command before it — not attached to a slice.";
                        report.Add(orphan);
                        shape.Add(new ImportCallout("", ImportCalloutCodes.OrphanException, [], orphan, null) { Chapters = [chapter.Name] });
                        break;
                    }

                    current.Hotspots.Add(step.Label);
                    break;
            }
        }

        foreach (var step in unattached)
        {
            context.Dropped.Add(new DroppedEvent(chapter, step, "precedes any command"));
        }

        // In board order: a screen carried and never taken came before the last one
        foreach (var screen in carriedUnused) triggerWithoutCommand(chapter, screen, report, shape);
        if (pendingScreen is not null && !carriedUnused.Contains(pendingScreen)) triggerWithoutCommand(chapter, pendingScreen, report, shape);

        return touched;
    }

    /// <summary>
    /// bobcat#896: a command with no screen right before it was given the last screen in its lane. A guess, so the
    /// review sees it: on the report, as a coded callout, and (once the aggregates are inferred) as a comment above the
    /// slice's declaration.
    /// </summary>
    private static void triggerInherited(EmlangChapter chapter, EmlangStep step, CuratedSlice slice, string screen, string? outcome,
        List<string> report, List<ImportCallout> shape)
    {
        var lane = step.Actor is { Length: > 0 } actor ? $" in lane '{actor}'" : "";
        var before = outcome is null
            ? "no screen comes right before"
            : $"the screen right before, '{outcome}', shows an outcome (an event follows it), not a trigger of";
        var message = $"⚠ slice '{slice.Name}': {before} command '{step.Label}', so it is triggered by "
                      + $"'{screen}', the last screen{lane} in chapter '{chapter.Name}'. Check that the command is made from that screen.";
        report.Add(message);
        shape.Add(new ImportCallout(slice.Name, ImportCalloutCodes.TriggerInherited, [], message, null) { Chapters = [chapter.Name] });
    }

    private static void triggerWithoutCommand(EmlangChapter chapter, string screen, List<string> report, List<ImportCallout> shape)
    {
        var message = $"⚠ chapter '{chapter.Name}': screen '{screen}' is followed by no command — it triggers nothing.";
        report.Add(message);
        shape.Add(new ImportCallout("", ImportCalloutCodes.TriggerWithoutCommand, [], message, null) { Chapters = [chapter.Name] });
    }

    /// <summary>
    /// bobcat#847: the Emlang Project's two slice-level lint rules, judged over the whole board once
    /// every chapter has folded in — a command folded from two chapters emits in either, and a view is
    /// fed by an event in any slice, which is also how <c>emlang lint</c> reads it.
    /// </summary>
    private static IEnumerable<ImportCallout> boardShape(ImportedEventModel model, List<string> report)
    {
        foreach (var slice in model.Slices)
        {
            if (slice.Pattern is "Command" or "Automation" or "Translation" && slice.Events.Count == 0 && slice.Hotspots.Count == 0)
            {
                var message = $"⚠ slice '{slice.Name}': the command emits no event and raises no exception — nothing on the board says what it does.";
                report.Add(message);
                slice.Callouts.Add(message);
                yield return new ImportCallout(slice.Name, ImportCalloutCodes.CommandWithoutEvent, [], message, null);
            }

            if (slice.Pattern is "View" && slice.ConsumedEvents.Count == 0)
            {
                var message = $"⚠ slice '{slice.Name}': the view consumes no event — no event precedes '{slice.Name}' in any chapter.";
                report.Add(message);
                slice.Callouts.Add(message);
                yield return new ImportCallout(slice.Name, ImportCalloutCodes.ViewWithoutEvent, [], message, null);
            }
        }
    }

    private static CuratedSlice commandSlice(EmlangChapter chapter, EmlangStep step, string? pendingScreen,
        string? triggeringEvent, string? laneScreen, ImportedEventModel model, Dictionary<string, CuratedSlice> byName, List<string> report)
    {
        var name = PascalName(step.Label);
        if (byName.TryGetValue(name, out var existing))
        {
            report.Add($"chapter '{chapter.Name}': command '{step.Label}' folded into existing slice '{name}'."
                       + keptChapter(existing, chapter));
            return existing;
        }

        // A command after an event and no screen is a processor slice: the event triggers it
        var triggeredBy = step.Props.GetValueOrDefault("triggeredBy")
                          ?? (pendingScreen is null ? triggeringEvent : null);
        var inferredAutomation = triggeredBy is not null
                                 || (step.Actor.Equals("System", StringComparison.OrdinalIgnoreCase) && pendingScreen is null);

        // bobcat#845: a pattern the board declares (an EM Spec sliceType) is honoured over the
        // inference above, which stays as the rule for emlang, whose slices carry no type. A View
        // sliceType cannot describe a slice that opens with a command, so it is left to the inference
        var declared = chapter.SliceType is "Command" or "Automation" or "Translation" ? chapter.SliceType : null;
        var pattern = declared ?? (inferredAutomation ? "Automation" : "Command");
        var isAutomation = pattern is "Automation" or "Translation";

        var slice = new CuratedSlice
        {
            Name = name,
            Command = name,
            Pattern = pattern,
            Domain = step.Props.GetValueOrDefault("module"),
            Chapter = chapter.ChapterTitle,
            Trigger = isAutomation
                ? new CuratedTrigger { Kind = "MessageHandler", Label = triggeredBy }
                : (pendingScreen ?? laneScreen) is { } screen
                    ? new CuratedTrigger { Kind = "Human", Label = screen }
                    : null,
            Notes = note($"From chapter '{chapter.Name}', actor '{step.Actor}'.", step, chapter),
            Description = chapter.Description,
        };

        hints(slice, name, sketches(step.Props, step.Values), step.Description, step.Identities, step.Fields);
        model.Slices.Add(slice);
        byName[name] = slice;
        report.Add($"chapter '{chapter.Name}': {slice.Pattern} slice '{name}'"
                   + (slice.Trigger?.Label is { } label ? $" triggered by '{label}'" : "")
                   + (declared is not null ? " (pattern from the board's sliceType)." : "."));
        return slice;
    }

    private static void addEvent(CuratedSlice slice, EmlangStep step)
    {
        var name = PascalName(step.Label);
        if (!slice.Events.Contains(name)) slice.Events.Add(name);

        hints(slice, name, sketches(step.Props, step.Values), step.Description, step.Identities, step.Fields);
    }

    private static CuratedSlice viewSlice(EmlangChapter chapter, EmlangStep step, List<string> consumed,
        ImportedEventModel model, Dictionary<string, CuratedSlice> byName, List<string> report)
    {
        var readModel = PascalName(step.Label);
        if (byName.TryGetValue(readModel, out var existing))
        {
            if (!existing.ReadModels.Contains(readModel)) existing.ReadModels.Add(readModel);
            foreach (var name in consumed.Where(x => !existing.ConsumedEvents.Contains(x)))
            {
                existing.ConsumedEvents.Add(name);
            }

            hints(existing, readModel, sketches(step.Props, step.Values), step.Description, step.Identities, step.Fields);
            report.Add($"chapter '{chapter.Name}': view '{step.Label}' folded into existing slice '{readModel}'."
                       + keptChapter(existing, chapter));
            reportConsumed(chapter, existing, report);
            return existing;
        }

        var slice = new CuratedSlice
        {
            Name = readModel,
            Pattern = "View",
            Domain = step.Props.GetValueOrDefault("module"),
            Chapter = chapter.ChapterTitle,
            ReadModels = [readModel],
            ConsumedEvents = [.. consumed],
            Notes = note($"From chapter '{chapter.Name}', actor '{step.Actor}'.", step, chapter),
            Description = chapter.Description,
        };

        hints(slice, readModel, sketches(step.Props, step.Values), step.Description, step.Identities, step.Fields);
        model.Slices.Add(slice);
        byName[readModel] = slice;
        report.Add($"chapter '{chapter.Name}': View slice '{readModel}'.");
        reportConsumed(chapter, slice, report);
        return slice;
    }

    /// <summary>
    /// Issue #298: a slice folded from a second chapter keeps the FIRST chapter — the descriptor
    /// carries one chapter per slice, and the first chapter to name the slice is where the board
    /// introduces it. Said in the report rather than done silently, because a reader of the board
    /// sees the slice in both chapters and the canvas will show it under one band.
    /// </summary>
    private static string keptChapter(CuratedSlice existing, EmlangChapter chapter)
        => existing.Chapter is { } kept && !string.Equals(kept, chapter.ChapterTitle, StringComparison.Ordinal)
            ? $" Kept chapter '{kept}'; the descriptor carries one chapter per slice."
            : string.Empty;

    private static void reportConsumed(EmlangChapter chapter, CuratedSlice slice, List<string> report)
    {
        if (slice.ConsumedEvents.Count == 0)
        {
            report.Add($"⚠ chapter '{chapter.Name}': View slice '{slice.Name}' consumes no event — no `e:` precedes it since the chapter start or the last `v:`.");
            return;
        }

        report.Add($"chapter '{chapter.Name}': View slice '{slice.Name}' consumes {slice.ConsumedEvents.Count} event(s): {string.Join(", ", slice.ConsumedEvents)}.");
    }

    /// <summary>
    /// Non-special props are field/sample hints for the scaffolding layer, never roles. The first
    /// sketch of a field wins, and steps are read before tests, so a type a step declares
    /// (<c>email: string</c>) is never displaced by a test's sample value.
    /// </summary>
    private static void hints(CuratedSlice slice, string typeName, IReadOnlyDictionary<string, string> props, string? description,
        IReadOnlyList<string>? identities = null, IReadOnlyList<EmlangField>? declared = null)
    {
        var fields = props.Where(x => !SpecialProps.Contains(x.Key)).ToList();
        if (fields.Count == 0 && description is null && (identities is null || identities.Count == 0)) return;

        if (!slice.Elements.TryGetValue(typeName, out var element))
        {
            element = new CuratedElement();
            slice.Elements[typeName] = element;
        }

        element.Description ??= description;
        foreach (var (key, value) in fields)
        {
            // An empty example (bobcat#1022) names the field and says nothing about its type, so a later sample does
            if (!element.Fields.TryGetValue(key, out var sketched) || sketched.Length == 0) element.Fields[key] = value;
        }

        // bobcat#851: the typed declaration beside the sketch, first declaration wins like the sketch does
        foreach (var field in declared ?? [])
        {
            if (!SpecialProps.Contains(field.Name)) element.DeclaredFields.TryAdd(field.Name, Curated(field));
        }

        foreach (var identity in identities ?? [])
        {
            if (!element.Identities.Contains(identity)) element.Identities.Add(identity);
        }
    }

    /// <summary>
    /// A board field in the import's terms (bobcat#851): the EM Spec type word as the C# type the stub writer
    /// emits, and a <c>Custom</c> field with subfields as a nested record named by its <c>schema</c>, else by
    /// the field itself. A <c>Custom</c> field with no subfields is a <c>string</c>, as its sketch always was.
    /// </summary>
    public static CuratedField Curated(EmlangField field)
    {
        var custom = field.Type.Trim().Equals("Custom", StringComparison.OrdinalIgnoreCase);
        var type = custom
            ? field.Subfields.Count > 0 ? CSharpModelWriter.Identifiers.Sanitize(PascalName(field.Schema ?? field.Name)) : "string"
            : CuratedFieldTypes.TryInfer(boardTypeWord(field.Type), out var inferred) ? inferred : "string";

        return new CuratedField
        {
            Name = field.Name,
            Type = type.Length > 0 ? type : "string",
            Many = field.List,
            Optional = field.Optional,
            Identity = field.Identity,
            Generated = field.Generated,
            Pii = field.Pii,
            Tag = field.Tag ? field.Name : null,
            Mapping = field.Mapping,
            Description = field.Description,
            Subfields = custom ? field.Subfields.Select(Curated).ToList() : [],
        };
    }

    /// <summary>The EM Spec type enum in the spellings <see cref="CuratedFieldTypes"/> knows.</summary>
    private static string boardTypeWord(string type) => type.Trim().ToLowerInvariant() switch
    {
        "uuid" => "uuid",
        "int" or "integer" => "int",
        "long" => "long",
        "double" => "double",
        "decimal" or "number" => "decimal",
        "boolean" or "bool" => "boolean",
        "date" => "date",
        "datetime" => "datetime",
        _ => "string",
    };

    private static string? note(string provenance, EmlangStep step)
    {
        var cascaded = step.Props.GetValueOrDefault("cascadedTo");
        return cascaded is null ? provenance : $"{provenance} Cascades to: {cascaded}.";
    }

    /// <summary>The slice's board description (bobcat#846) under the provenance line, one note per line.</summary>
    private static string? note(string provenance, EmlangStep step, EmlangChapter chapter)
    {
        var text = note(provenance, step);
        if (chapter.Description is not { Length: > 0 } description) return text;

        var lines = description.Replace("\r\n", "\n").Split('\n').Select(x => x.TrimEnd()).Where(x => x.Length > 0);
        return text + "\n" + string.Join("\n", lines);
    }

    /// <summary>What an example says that the import had to interpret (bobcat#1022, #1023), each with the question it leaves.</summary>
    private static IEnumerable<ImportCallout> exampleCallouts(string slice, string scenario, EmlangTest test)
    {
        ImportCallout about(string code, string message) => new(slice, code, [], message, null) { Examples = [scenario] };

        if (test.EmptyValues.Count > 0)
        {
            var one = test.EmptyValues.Count == 1;
            yield return about(ImportCalloutCodes.EmptyExampleValue,
                $"⚠ slice '{slice}': example '{test.Name}' gives {string.Join(", ", test.EmptyValues)} an empty value, kept as \"\". "
                + $"If nobody filled {(one ? "it" : "them")} in, give {(one ? "it a value" : "them values")} on the board, or delete {(one ? "it" : "them")} from the example.");
        }

        if (test.Model.Act is null) yield break;

        if (test.Model.Outcomes is [Scenarios.NothingEmitted])
        {
            yield return about(ImportCalloutCodes.NothingEmittedAssumed,
                $"⚠ slice '{slice}': example '{test.Name}' has an empty then, read as: the act succeeds and emits nothing. "
                + "If the example is unfinished, or the act is refused, say so on the board.");
        }
        else if (test.Model.Outcomes.Count == 0)
        {
            yield return about(ImportCalloutCodes.ExampleWithoutOutcome,
                $"⚠ slice '{slice}': example '{test.Name}' states no outcome, so its specification asserts nothing. Say on the board what happens.");
        }
    }

    private static void attachTests(EmlangChapter chapter, List<CuratedSlice> touched, Segmentation context, List<ImportCallout> callouts)
    {
        var (_, byName, report, _) = context;
        foreach (var test in chapter.Tests)
        {
            var command = test.When.FirstOrDefault(x => x.Kind == EmlangElementKind.Command);
            var readModel = test.Then.FirstOrDefault(x => x.Kind == EmlangElementKind.View);

            // bobcat#890: an example of a slice another chapter, not imported here, declares stays that chapter's
            var foreignName = command is not null ? PascalName(command.Label) : readModel is not null ? PascalName(readModel.Label) : null;
            if (foreignName is not null && !byName.ContainsKey(foreignName) && context.Skipped.TryGetValue(foreignName, out var skipped))
            {
                skipped.Examples.Add(ProjectedSpecNaming.ExampleScenarioTitle(test.Name));
                report.Add($"chapter '{chapter.Name}': test '{test.Name}' is an example of slice '{foreignName}', which chapter "
                           + $"'{skipped.Owner}' declares and was not imported — not attached.");
                continue;
            }

            var target = command is not null
                ? byName.GetValueOrDefault(PascalName(command.Label))
                : readModel is not null
                    ? byName.GetValueOrDefault(PascalName(readModel.Label))
                    : null;

            // Issue #422: a test that names neither a command nor a view — "no order yet, so no
            // summary" — belongs to the slice it is written under, when that is unambiguous
            if (target is null && command is null && readModel is null && touched.Count == 1)
            {
                target = touched[0];
                report.Add($"chapter '{chapter.Name}': test '{test.Name}' names no command or view — attached to the chapter's only slice '{target.Name}'.");
            }

            if (target is null)
            {
                report.Add($"⚠ chapter '{chapter.Name}': test '{test.Name}' names no known slice — not attached.");
                continue;
            }

            // The scenario is named for the title its generated specification reports, not the
            // board's spelling of it: a projected test's title IS its method name read back as a
            // sentence, so "AppointmentConfirmed" runs as "appointment confirmed". Naming it
            // anything else links the definition to an identity no run ever reports.
            var scenario = ProjectedSpecNaming.ExampleScenarioTitle(test.Name);

            target.Specifications ??= new CuratedSpecifications();
            if (target.Specifications.Scenarios.Any(x => x.Name == scenario))
            {
                // Two chapters exercising one folded slice can carry the same test; the identity
                // must stay unique to join run evidence, so keep the first and say so.
                report.Add($"chapter '{chapter.Name}': test '{test.Name}' already exists on slice '{target.Name}' — kept the first.");
                continue;
            }

            foreach (var view in test.Given.Where(x => x.Kind == EmlangElementKind.View))
            {
                report.Add($"⚠ chapter '{chapter.Name}': test '{test.Name}' gives the view '{view.Label}', which cannot be arranged directly — arrange the events that build it.");
            }

            foreach (var refusal in test.Then.Where(x => x.Kind == EmlangElementKind.Error && x.Props.Count > 0))
            {
                report.Add($"⚠ chapter '{chapter.Name}': test '{test.Name}' refuses with '{refusal.Label}' carrying props ({string.Join(", ", refusal.Props.Keys)}); only the refusal is kept.");
            }

            // A test's example values are samples of the fields its elements carry, so they are
            // field hints as well as scenario values: often the only place a board says a field exists
            foreach (var reference in test.Given.Concat(test.When).Concat(test.Then)
                         .Where(x => x.Kind is EmlangElementKind.Command or EmlangElementKind.Event or EmlangElementKind.View))
            {
                hints(target, PascalName(reference.Label), sketches(reference.Props, reference.Values), description: null);
            }

            context.Unfilled.AddRange(test.UnfilledSteps.Select(x => $"{x} in '{test.Name}'"));
            foreach (var callout in exampleCallouts(target.Name, scenario, test))
            {
                report.Add(callout.Message);
                callouts.Add(callout);
            }

            target.Specifications.Scenarios.Add(new CuratedScenario
            {
                Name = scenario,
                Source = test,
                SourceChapter = chapter,
                // bobcat#846: the typed record, bound to the slice it landed on
                Model = test.Model with
                {
                    Slice = target.Name,
                    Chapter = chapter.ChapterTitle,
                    Pattern = target.Pattern,
                    Status = test.Model.Status == Scenarios.ScenarioStatus.Normal ? chapter.ScenarioStatus : test.Model.Status,
                    Actor = test.Model.Actor ?? (chapter.Actors.Count == 1 ? chapter.Actors[0].Name : null),
                },
                Given = test.Given
                    .Where(x => x.Kind == EmlangElementKind.Event)
                    .Select(x => new CuratedGiven { Event = PascalName(x.Label), With = values(x) })
                    .ToList(),
                When = command is null ? null : new CuratedWhen { Command = PascalName(command.Label), With = values(command) },
                Then = test.Then.Where(x => x.Kind != EmlangElementKind.Screen).Select(thenEntry).ToList(),
            });
        }
    }

    /// <summary>
    /// A prop's sketch: its text, except that a list of values sketches as <c>List&lt;string&gt;</c>,
    /// the one collection a board can show (issue #423).
    /// </summary>
    private static IReadOnlyDictionary<string, string> sketches(IReadOnlyDictionary<string, string> props,
        IReadOnlyDictionary<string, object?> values)
        => props.ToDictionary(x => x.Key,
            x => values.GetValueOrDefault(x.Key) is List<object> ? CuratedFieldTypes.StringList : x.Value,
            StringComparer.Ordinal);

    private static Dictionary<string, string> values(EmlangRef reference)
        => new(reference.Props, StringComparer.Ordinal);

    private static CuratedThen thenEntry(EmlangRef reference) => reference.Kind switch
    {
        EmlangElementKind.View => new CuratedThen { ReadModel = PascalName(reference.Label), Contains = values(reference) },
        EmlangElementKind.Error => new CuratedThen { ValidationFails = reference.Label },
        _ => new CuratedThen { Event = PascalName(reference.Label), With = values(reference) },
    };

    /// <summary>What the chapters' segmentation shares (bobcat#890, #891).</summary>
    private sealed record Segmentation(ImportedEventModel Model, Dictionary<string, CuratedSlice> ByName, List<string> Report,
        IReadOnlyDictionary<string, string> Foreign)
    {
        /// <summary>The slices another chapter declares, by name, that an imported chapter repeats.</summary>
        public Dictionary<string, SkippedSlice> Skipped { get; } = new(StringComparer.Ordinal);

        /// <summary>The example steps read as not filled in (bobcat#1022), as "Step in 'example'".</summary>
        public List<string> Unfilled { get; } = [];

        /// <summary>Events no slice took during segmentation, in board order.</summary>
        public List<DroppedEvent> Dropped { get; } = [];

        /// <summary>
        /// A detached slice for a command or view another chapter declares: what follows it in this chapter (its
        /// events) goes to it and nowhere, as a whole import folds it into the other chapter's slice.
        /// </summary>
        public CuratedSlice ForeignSlice(EmlangChapter chapter, EmlangStep step, string owner, string kind)
        {
            var name = PascalName(step.Label);
            if (!Skipped.TryGetValue(name, out var skipped))
            {
                Skipped[name] = skipped = new SkippedSlice(name, owner, new CuratedSlice { Name = name, Command = kind == "command" ? name : null });
            }

            if (!skipped.Chapters.Contains(chapter.Name)) skipped.Chapters.Add(chapter.Name);
            Report.Add($"chapter '{chapter.Name}': {kind} '{step.Label}' is slice '{name}' of chapter '{owner}', which was not imported — "
                       + "not imported here.");
            return skipped.Slice;
        }
    }

    /// <summary>A slice an imported chapter repeats from <paramref name="Owner"/>, a chapter left out (bobcat#890).</summary>
    private sealed record SkippedSlice(string Name, string Owner, CuratedSlice Slice)
    {
        public List<string> Chapters { get; } = [];
        public List<string> Examples { get; } = [];
    }

    /// <summary>An event no slice took while its chapter was segmented (bobcat#891), and why.</summary>
    private sealed record DroppedEvent(EmlangChapter Chapter, EmlangStep Step, string Why);

    /// <summary>
    /// bobcat#890: every command or view name whose first chapter on the whole board, the one a whole import folds it
    /// into, is not among the chapters imported, with that chapter's title.
    /// </summary>
    private static Dictionary<string, string> foreignSlices(EmlangBoard whole, EmlangBoard imported)
    {
        var foreign = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ReferenceEquals(whole, imported)) return foreign;

        var owners = new Dictionary<string, EmlangChapter>(StringComparer.Ordinal);
        foreach (var chapter in whole.Chapters)
        {
            foreach (var step in chapter.Steps.Where(x => x.Kind is EmlangElementKind.Command or EmlangElementKind.View))
            {
                owners.TryAdd(PascalName(step.Label), chapter);
            }
        }

        foreach (var (name, owner) in owners.Where(x => !imported.Chapters.Contains(x.Value)))
        {
            foreign[name] = owner.ChapterTitle;
        }

        return foreign;
    }

    private static IEnumerable<ImportCallout> foreignCallouts(Segmentation context)
    {
        foreach (var skipped in context.Skipped.Values)
        {
            var message = $"⚠ slice '{skipped.Name}' is chapter '{skipped.Owner}'s, which was not imported; chapter(s) "
                          + $"{string.Join(", ", skipped.Chapters.Select(x => $"'{x}'"))} repeat it, so it was not imported here. "
                          + $"Import '{skipped.Owner}' to declare it.";
            yield return new ImportCallout(skipped.Name, ImportCalloutCodes.SliceFromUnimportedChapter, [], message, null)
            {
                Events = skipped.Slice.Events.ToList(),
                Examples = skipped.Examples,
                Chapters = [skipped.Owner],
            };
        }
    }

    /// <summary>
    /// bobcat#891: an event no slice took is attached to the slices whose examples produce it (an example acting with
    /// the slice's command expects it), and reported, with a code, when none does and no view consumes it.
    /// </summary>
    private static IEnumerable<ImportCallout> placeDroppedEvents(Segmentation context)
    {
        var (model, _, report, _) = context;
        var callouts = new List<ImportCallout>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dropped in context.Dropped)
        {
            var name = PascalName(dropped.Step.Label);
            var chapter = dropped.Chapter.Name;
            if (model.Slices.Any(x => x.Events.Contains(name)) && !placed.Contains(name)) continue;

            var producers = model.Slices
                .Select(x => (Slice: x, Examples: (x.Specifications?.Scenarios ?? [])
                    .Where(e => e.When is not null && e.Then.Any(t => t.Event == name)).Select(e => e.Name).ToList()))
                .Where(x => x.Examples.Count > 0)
                .ToList();

            foreach (var (slice, examples) in producers)
            {
                if (slice.Events.Contains(name)) continue;

                addEvent(slice, dropped.Step);
                placed.Add(name);
                var message = $"chapter '{chapter}': event '{dropped.Step.Label}' {dropped.Why}; attached to slice '{slice.Name}', "
                              + $"whose example{(examples.Count == 1 ? "" : "s")} {string.Join(", ", examples.Select(x => $"'{x}'"))} produce{(examples.Count == 1 ? "s" : "")} it.";
                report.Add(message);
                callouts.Add(new ImportCallout(slice.Name, ImportCalloutCodes.EventAttachedFromExample, [], message, null)
                {
                    Events = [name], Examples = examples, Chapters = [chapter],
                });
            }

            if (producers.Count > 0 || placed.Contains(name)) continue;
            if (model.Slices.Any(x => x.ConsumedEvents.Contains(name))) continue;

            var orphan = $"⚠ chapter '{chapter}': event '{dropped.Step.Label}' {dropped.Why} — not attached to a slice.";
            report.Add(orphan);
            callouts.Add(new ImportCallout("", ImportCalloutCodes.OrphanEvent, [], orphan, null) { Events = [name], Chapters = [chapter] });
        }

        return callouts;
    }

    /// <summary>
    /// The board's naming rule: runs of letters/digits from the display label, first character
    /// of each run upper-cased, concatenated — "RSVP Blocked: Event Full" → "RSVPBlockedEventFull".
    /// </summary>
    public static string PascalName(string label)
    {
        var result = new StringBuilder(label.Length);
        var startOfRun = true;

        foreach (var character in label)
        {
            if (!char.IsLetterOrDigit(character))
            {
                startOfRun = true;
                continue;
            }

            result.Append(startOfRun ? char.ToUpperInvariant(character) : character);
            startOfRun = false;
        }

        return result.ToString();
    }
}
