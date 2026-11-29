using System.Text;
using JasperFx.Events.EventModeling;

namespace Bobcat.EventModel.Scenarios;

/// <summary>
/// bobcat#861: a board example (<see cref="ScenarioModel"/>) as JasperFx's <see cref="SpecificationBody"/>
/// (jasperfx#1300), one to one, so <c>import-event-model</c> can write <c>LinksToSpecification(identity, body)</c> and
/// the <c>--url</c> push can carry the examples — the Declared rung's body, drawn under the slice before any
/// specification exists. And back again, for a tool reading a pushed model.
/// </summary>
/// <remarks>
/// <para>
/// <b>The kinds map by name.</b> Each <see cref="ScenarioAct"/> is one <see cref="SpecificationActKind"/>, each
/// <see cref="ScenarioOutcome"/> one <see cref="SpecificationOutcomeKind"/>; the body's one <c>Subject</c> stands
/// in for the model's <c>Message</c>, <c>Body</c>, <c>ReadModel</c> and <c>Event</c>; <see cref="ReadModelShape"/>,
/// <see cref="MatchMode"/>, <see cref="RefusalKind"/> and <see cref="ScenarioStatus"/> go to the JasperFx enum of
/// the same members. Values stay the text the board gave them.
/// </para>
/// <para>
/// <b>What is not on the body.</b> <see cref="ScenarioModel.Slice"/>, <c>Chapter</c>, <c>Pattern</c> and
/// <c>SourceId</c> are the binding, which the descriptor carrying the body already has; <see cref="ToScenario"/>
/// leaves them null.
/// </para>
/// </remarks>
public static class SpecificationBodies
{
    /// <summary>The example as a body, every type named as the model names it.</summary>
    public static SpecificationBody ToBody(ScenarioModel model) => ToBody(model, null);

    /// <summary>
    /// The example as a body, every type (an event, a read model, a message, a stream, an HTTP body) renamed through
    /// <paramref name="typeName"/> — the import passes the sanitizer that names its stubs, so a step's subject is
    /// the type the canvas draws (<c>UserRegistered</c>, not <c>User Registered</c>). Reasons, rules, notes,
    /// queries and values are prose and are never renamed.
    /// </summary>
    public static SpecificationBody ToBody(ScenarioModel model, Func<string, string>? typeName)
    {
        ArgumentNullException.ThrowIfNull(model);
        var name = typeName ?? (x => x);

        return new SpecificationBody
        {
            Status = model.Status switch
            {
                ScenarioStatus.Pending => SpecificationStatus.Pending,
                ScenarioStatus.Informational => SpecificationStatus.Informational,
                _ => SpecificationStatus.Normal,
            },
            Rule = model.Rule,
            Note = model.Note,
            GivenEvents = model.GivenEvents.Select(x => new GivenEventDescriptor(name(x.Event))
            {
                Values = x.Values,
                Stream = x.Stream is null ? null : name(x.Stream),
                Tags = x.Tags,
            }).ToList(),
            Context = model.Context.Select(x => new ContextReadModelDescriptor(name(x.ReadModel))
            {
                Values = x.Values,
                Rows = x.Rows,
            }).ToList(),
            Clock = model.Clock,
            Tenant = model.Tenant,
            Actor = model.Actor,
            Act = model.Act is null ? null : act(model.Act, name),
            Outcomes = model.Outcomes.Select(x => outcome(x, name)).ToList(),
        };
    }

    private static SpecificationActDescriptor act(ScenarioAct act, Func<string, string> name) => act switch
    {
        MessageReceived m => SpecificationActDescriptor.MessageReceived(name(m.Message), m.Values),
        MessagePublished m => SpecificationActDescriptor.MessagePublished(name(m.Message), m.Values),
        HttpRequest h => SpecificationActDescriptor.HttpRequest(h.Method, h.Route, h.Body is null ? null : name(h.Body), h.Values, h.RouteValues),
        ReadModelQueried q => SpecificationActDescriptor.ReadModelQueried(name(q.ReadModel), q.Parameters),
        TimeAdvances t => SpecificationActDescriptor.TimeAdvances(t.By),
        ForeignEventReceived f => SpecificationActDescriptor.ForeignEventReceived(name(f.Event), f.Values),
        ScheduledMessagesExecute => SpecificationActDescriptor.ScheduledMessagesExecute(),
        // The set is closed; a kind added to the model without a line here is a bug, not a gap to paper over
        _ => throw new NotSupportedException($"No specification act kind for {act.GetType().Name}."),
    };

    private static SpecificationOutcomeDescriptor outcome(ScenarioOutcome outcome, Func<string, string> name) => outcome switch
    {
        EventEmitted e => SpecificationOutcomeDescriptor.EventEmitted(name(e.Event), e.Values) with
        {
            Stream = e.Stream is null ? null : name(e.Stream),
            Tags = e.Tags,
            IgnoredMembers = e.IgnoredMembers,
        },
        ReadModelOutcome r => SpecificationOutcomeDescriptor.ReadModel(name(r.ReadModel), shape(r.Shape), match(r.Match), r.Values) with
        {
            Rows = r.Rows,
            Id = r.Id,
        },
        Refusal f => SpecificationOutcomeDescriptor.Refusal(f.Reason, refusal(f.Kind), f.Mentioned),
        MessageCaused m => SpecificationOutcomeDescriptor.MessageCaused(name(m.Message), m.Values, m.Scheduled),
        BoundaryExpectation b => SpecificationOutcomeDescriptor.BoundaryExpectation(b.Query, b.Conflicting, b.NotConflicting),
        NothingEmitted => SpecificationOutcomeDescriptor.NothingEmitted(),
        _ => throw new NotSupportedException($"No specification outcome kind for {outcome.GetType().Name}."),
    };

    private static SpecificationReadModelShape shape(ReadModelShape shape) => Enum.Parse<SpecificationReadModelShape>(shape.ToString());
    private static SpecificationMatchMode match(MatchMode match) => Enum.Parse<SpecificationMatchMode>(match.ToString());
    private static SpecificationRefusalKind refusal(RefusalKind kind) => Enum.Parse<SpecificationRefusalKind>(kind.ToString());

    /// <summary>
    /// A body read back as the example it states, named <paramref name="name"/> and bound to nothing (the slice is
    /// the descriptor's). An act or outcome kind this Bobcat has no record for — one from a newer producer — is
    /// left out rather than guessed at.
    /// </summary>
    public static ScenarioModel ToScenario(string name, SpecificationBody body)
    {
        ArgumentNullException.ThrowIfNull(body);

        return new ScenarioModel(name)
        {
            Status = body.Status switch
            {
                SpecificationStatus.Pending => ScenarioStatus.Pending,
                SpecificationStatus.Informational => ScenarioStatus.Informational,
                _ => ScenarioStatus.Normal,
            },
            Rule = body.Rule,
            Note = body.Note,
            GivenEvents = body.GivenEvents.Select(x => new GivenEvent(x.Event, x.Values) { Stream = x.Stream, Tags = x.Tags }).ToList(),
            Context = body.Context.Select(x => new ContextReadModel(x.ReadModel, x.Values) { Rows = x.Rows }).ToList(),
            Clock = body.Clock,
            Tenant = body.Tenant,
            Actor = body.Actor,
            Act = body.Act is null ? null : act(body.Act),
            Outcomes = body.Outcomes.Select(outcome).OfType<ScenarioOutcome>().ToList(),
        };
    }

    private static ScenarioAct? act(SpecificationActDescriptor act) => act.Kind switch
    {
        SpecificationActKind.MessageReceived => new MessageReceived(act.Subject ?? "", act.Values),
        SpecificationActKind.MessagePublished => new MessagePublished(act.Subject ?? "", act.Values),
        SpecificationActKind.HttpRequest => new HttpRequest(act.Method ?? "", act.Route ?? "", act.Subject, act.Values) { RouteValues = act.RouteValues },
        SpecificationActKind.ReadModelQueried => new ReadModelQueried(act.Subject ?? "", act.Values),
        SpecificationActKind.TimeAdvances => new TimeAdvances(act.By ?? ""),
        SpecificationActKind.ForeignEventReceived => new ForeignEventReceived(act.Subject ?? "", act.Values),
        SpecificationActKind.ScheduledMessagesExecute => new ScheduledMessagesExecute(),
        _ => null,
    };

    private static ScenarioOutcome? outcome(SpecificationOutcomeDescriptor outcome) => outcome.Kind switch
    {
        SpecificationOutcomeKind.EventEmitted => new EventEmitted(outcome.Subject ?? "", outcome.Values)
        {
            Stream = outcome.Stream,
            Tags = outcome.Tags,
            IgnoredMembers = outcome.IgnoredMembers,
        },
        SpecificationOutcomeKind.ReadModel => new ReadModelOutcome(outcome.Subject ?? "",
            outcome.Shape is { } s ? Enum.Parse<ReadModelShape>(s.ToString()) : ReadModelShape.Single,
            outcome.Match is { } m ? Enum.Parse<MatchMode>(m.ToString()) : MatchMode.Subset,
            outcome.Values) { Rows = outcome.Rows, Id = outcome.Id },
        SpecificationOutcomeKind.Refusal => new Refusal(outcome.Reason ?? "",
            outcome.RefusalKind is { } k ? Enum.Parse<RefusalKind>(k.ToString()) : RefusalKind.Refused, outcome.Mentioned),
        SpecificationOutcomeKind.MessageCaused => new MessageCaused(outcome.Subject ?? "", outcome.Values, outcome.Scheduled),
        SpecificationOutcomeKind.BoundaryExpectation => new BoundaryExpectation(outcome.Query ?? "", outcome.Conflicting, outcome.NotConflicting),
        SpecificationOutcomeKind.NothingEmitted => new NothingEmitted(),
        _ => null,
    };

    // ---- the C# the import writes --------------------------------------------------------------

    /// <summary>
    /// The body as the C# <c>import-event-model</c> writes into a definition: a <c>new SpecificationBody { … }</c>
    /// over the JasperFx factories, collection expressions for its lists, one line per step, indented under its
    /// opening line by four spaces per level.
    /// Quotes are written as <c>"</c> (never the writer's backtick stand-in, which a board's own text could carry).
    /// Needs <c>using JasperFx.Events.EventModeling;</c>, and <see cref="SourceNeedsCollections"/> says when it needs
    /// <c>System.Collections.Generic</c> too.
    /// </summary>
    internal static string ToSource(SpecificationBody body)
    {
        var lines = new List<string> { "new SpecificationBody", "{" };

        if (body.Status != SpecificationStatus.Normal) lines.Add($"    Status = SpecificationStatus.{body.Status},");
        if (body.Rule is not null) lines.Add($"    Rule = {quote(body.Rule)},");
        if (body.Note is not null) lines.Add($"    Note = {quote(body.Note)},");

        if (body.GivenEvents.Count > 0)
        {
            lines.Add("    GivenEvents =");
            lines.Add("    [");
            foreach (var given in body.GivenEvents)
            {
                var init = new List<string>();
                if (given.Values.Count > 0) init.Add($"Values = {dictionary(given.Values)}");
                if (given.Stream is not null) init.Add($"Stream = {quote(given.Stream)}");
                if (given.Tags.Count > 0) init.Add($"Tags = {dictionary(given.Tags)}");
                lines.Add($"        new GivenEventDescriptor({quote(given.Event)}){initializer(init)},");
            }

            lines.Add("    ],");
        }

        if (body.Context.Count > 0)
        {
            lines.Add("    Context =");
            lines.Add("    [");
            foreach (var context in body.Context)
            {
                var init = new List<string>();
                if (context.Values.Count > 0) init.Add($"Values = {dictionary(context.Values)}");
                if (context.Rows is not null) init.Add($"Rows = {rows(context.Rows)}");
                lines.Add($"        new ContextReadModelDescriptor({quote(context.ReadModel)}){initializer(init)},");
            }

            lines.Add("    ],");
        }

        if (body.Clock is not null) lines.Add($"    Clock = {quote(body.Clock)},");
        if (body.Tenant is not null) lines.Add($"    Tenant = {quote(body.Tenant)},");
        if (body.Actor is not null) lines.Add($"    Actor = {quote(body.Actor)},");
        if (body.Act is { } act) lines.Add($"    Act = {actSource(act)},");

        if (body.Outcomes.Count > 0)
        {
            lines.Add("    Outcomes =");
            lines.Add("    [");
            foreach (var outcome in body.Outcomes) lines.Add($"        {outcomeSource(outcome)},");
            lines.Add("    ],");
        }

        lines.Add("}");
        return string.Join("\n", lines);
    }

    /// <summary>Whether <see cref="ToSource"/> of this body writes a <c>Dictionary</c>, so the file needs <c>using System.Collections.Generic;</c>.</summary>
    internal static bool SourceNeedsCollections(SpecificationBody body)
        => body.GivenEvents.Any(x => x.Values.Count > 0 || x.Tags.Count > 0)
           || body.Context.Any(x => x.Values.Count > 0 || x.Rows is not null)
           || body.Act is { } act && (act.Values.Count > 0 || act.RouteValues.Count > 0)
           || body.Outcomes.Any(x => x.Values.Count > 0 || x.Tags.Count > 0 || x.Rows.Count > 0);

    private static string actSource(SpecificationActDescriptor act)
    {
        var factory = "SpecificationActDescriptor." + act.Kind;
        switch (act.Kind)
        {
            case SpecificationActKind.MessageReceived:
            case SpecificationActKind.MessagePublished:
            case SpecificationActKind.ReadModelQueried:
            case SpecificationActKind.ForeignEventReceived:
                return $"{factory}({quote(act.Subject ?? "")}{optional(act.Values)})";

            case SpecificationActKind.HttpRequest:
                var arguments = new List<string> { quote(act.Method ?? ""), quote(act.Route ?? "") };
                if (act.Subject is not null || act.Values.Count > 0 || act.RouteValues.Count > 0) arguments.Add(act.Subject is null ? "null" : quote(act.Subject));
                if (act.Values.Count > 0 || act.RouteValues.Count > 0) arguments.Add(act.Values.Count > 0 ? dictionary(act.Values) : "null");
                if (act.RouteValues.Count > 0) arguments.Add(dictionary(act.RouteValues));
                return $"{factory}({string.Join(", ", arguments)})";

            case SpecificationActKind.TimeAdvances:
                return $"{factory}({quote(act.By ?? "")})";

            default:
                return $"{factory}()";
        }
    }

    private static string outcomeSource(SpecificationOutcomeDescriptor outcome)
    {
        var factory = "SpecificationOutcomeDescriptor." + outcome.Kind;
        switch (outcome.Kind)
        {
            case SpecificationOutcomeKind.EventEmitted:
                var with = new List<string>();
                if (outcome.Stream is not null) with.Add($"Stream = {quote(outcome.Stream)}");
                if (outcome.Tags.Count > 0) with.Add($"Tags = {dictionary(outcome.Tags)}");
                if (outcome.IgnoredMembers.Count > 0) with.Add($"IgnoredMembers = {strings(outcome.IgnoredMembers)}");
                return $"{factory}({quote(outcome.Subject ?? "")}{optional(outcome.Values)}){withClause(with)}";

            case SpecificationOutcomeKind.ReadModel:
                var readModel = new List<string>();
                if (outcome.Rows.Count > 0) readModel.Add($"Rows = {rows(outcome.Rows)}");
                if (outcome.Id is not null) readModel.Add($"Id = {quote(outcome.Id)}");
                return $"{factory}({quote(outcome.Subject ?? "")}, SpecificationReadModelShape.{outcome.Shape ?? SpecificationReadModelShape.Single}, "
                       + $"SpecificationMatchMode.{outcome.Match ?? SpecificationMatchMode.Subset}{optional(outcome.Values)}){withClause(readModel)}";

            case SpecificationOutcomeKind.Refusal:
                var refusal = new List<string> { quote(outcome.Reason ?? "") };
                if (outcome.RefusalKind is { } kind && (kind != SpecificationRefusalKind.Refused || outcome.Mentioned.Count > 0))
                    refusal.Add($"SpecificationRefusalKind.{kind}");
                if (outcome.Mentioned.Count > 0) refusal.Add(strings(outcome.Mentioned));
                return $"{factory}({string.Join(", ", refusal)})";

            case SpecificationOutcomeKind.MessageCaused:
                var caused = new List<string> { quote(outcome.Subject ?? "") };
                if (outcome.Values.Count > 0 || outcome.Scheduled) caused.Add(outcome.Values.Count > 0 ? dictionary(outcome.Values) : "null");
                if (outcome.Scheduled) caused.Add("scheduled: true");
                return $"{factory}({string.Join(", ", caused)})";

            case SpecificationOutcomeKind.BoundaryExpectation:
                var boundary = new List<string> { quote(outcome.Query ?? "") };
                if (outcome.Conflicting.Count > 0 || outcome.NotConflicting.Count > 0) boundary.Add(outcome.Conflicting.Count > 0 ? strings(outcome.Conflicting) : "null");
                if (outcome.NotConflicting.Count > 0) boundary.Add(strings(outcome.NotConflicting));
                return $"{factory}({string.Join(", ", boundary)})";

            default:
                return $"{factory}()";
        }
    }

    private static string optional(IReadOnlyDictionary<string, string> values) => values.Count == 0 ? "" : ", " + dictionary(values);

    private static string initializer(List<string> members) => members.Count == 0 ? "" : $" {{ {string.Join(", ", members)} }}";

    private static string withClause(List<string> members) => members.Count == 0 ? "" : $" with {{ {string.Join(", ", members)} }}";

    private static string dictionary(IReadOnlyDictionary<string, string> values)
        => "new Dictionary<string, string> { " + string.Join(", ", values.Select(x => $"[{quote(x.Key)}] = {quote(x.Value)}")) + " }";

    private static string rows(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
        => "[" + string.Join(", ", rows.Select(dictionary)) + "]";

    private static string strings(IReadOnlyList<string> values) => "[" + string.Join(", ", values.Select(quote)) + "]";

    /// <summary>
    /// A C# string literal. A backtick in the text becomes a quote mark on the way through the source writer, so it
    /// is written as an apostrophe, the way the rest of the import writes board text.
    /// </summary>
    private static string quote(string text)
    {
        var builder = new StringBuilder(text.Length + 2).Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '`': builder.Append('\''); break;
                case '\r': break;
                case '\n': builder.Append("\\n"); break;
                case '\t': builder.Append("\\t"); break;
                default: builder.Append(c); break;
            }
        }

        return builder.Append('"').ToString();
    }
}
