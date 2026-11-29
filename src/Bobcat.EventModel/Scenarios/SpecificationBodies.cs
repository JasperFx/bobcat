using JasperFx.Events.EventModeling;

namespace Bobcat.EventModel.Scenarios;

/// <summary>
/// The one mapping from a <see cref="ScenarioModel"/> to JasperFx's <see cref="SpecificationBody"/> (bobcat#862,
/// jasperfx#1300): member for member, one act kind per act record, one outcome kind per outcome record, enum
/// members by name. What the import writes into <c>LinksToSpecification(identity, body)</c> and pushes with the
/// model, so a console can draw a declared slice's examples before any spec file exists.
/// </summary>
/// <remarks>
/// <para>
/// <b>The slice binding stays off the body.</b> <see cref="ScenarioModel.Slice"/>, <see cref="ScenarioModel.Chapter"/>,
/// <see cref="ScenarioModel.Pattern"/> and <see cref="ScenarioModel.SourceId"/> belong to the descriptor that carries
/// the body, and the <see cref="ScenarioModel.Name"/> is half of the identity the link is keyed on.
/// </para>
/// <para>
/// <b>Names may be renamed on the way, values never are.</b> A board labels an event <c>User Registered</c> where the
/// stub the import writes is <c>UserRegistered</c>; the optional <c>names</c> function lets the writer put the stub's
/// identifier in the body so it reads as the definition beside it does. Values stay the text the board gave.
/// </para>
/// </remarks>
public static class SpecificationBodies
{
    /// <summary>
    /// The body for <paramref name="model"/>. <paramref name="names"/>, when given, is applied to every type name —
    /// an event, a command, a read model, a stream, a foreign event, a caused message — and to nothing else.
    /// </summary>
    public static SpecificationBody From(ScenarioModel model, Func<string, string>? names = null)
    {
        var name = names ?? (x => x);

        return new SpecificationBody
        {
            Status = Enum.Parse<SpecificationStatus>(model.Status.ToString()),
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
            Act = model.Act is null ? null : Act(model.Act, name),
            Outcomes = model.Outcomes.Select(x => Outcome(x, name)).ToList(),
        };
    }

    /// <summary>One act record to its <see cref="SpecificationActDescriptor"/> factory.</summary>
    public static SpecificationActDescriptor Act(ScenarioAct act, Func<string, string>? names = null)
    {
        var name = names ?? (x => x);

        return act switch
        {
            MessageReceived m => SpecificationActDescriptor.MessageReceived(name(m.Message), m.Values),
            MessagePublished m => SpecificationActDescriptor.MessagePublished(name(m.Message), m.Values),
            HttpRequest h => SpecificationActDescriptor.HttpRequest(h.Method, h.Route, h.Body is null ? null : name(h.Body), h.Values, h.RouteValues),
            ReadModelQueried q => SpecificationActDescriptor.ReadModelQueried(name(q.ReadModel), q.Parameters),
            TimeAdvances t => SpecificationActDescriptor.TimeAdvances(t.By),
            ForeignEventReceived f => SpecificationActDescriptor.ForeignEventReceived(name(f.Event), f.Values),
            ScheduledMessagesExecute => SpecificationActDescriptor.ScheduledMessagesExecute(),
            // ScenarioAct is closed; a kind added there without a kind here is a gap to report, never a guess
            _ => throw new NotSupportedException($"No SpecificationActDescriptor kind for {act.GetType().Name}"),
        };
    }

    /// <summary>One outcome record to its <see cref="SpecificationOutcomeDescriptor"/> factory.</summary>
    public static SpecificationOutcomeDescriptor Outcome(ScenarioOutcome outcome, Func<string, string>? names = null)
    {
        var name = names ?? (x => x);

        return outcome switch
        {
            EventEmitted e => SpecificationOutcomeDescriptor.EventEmitted(name(e.Event), e.Values) with
            {
                Stream = e.Stream is null ? null : name(e.Stream),
                Tags = e.Tags,
                IgnoredMembers = e.IgnoredMembers,
            },
            ReadModelOutcome r => SpecificationOutcomeDescriptor.ReadModel(name(r.ReadModel),
                Enum.Parse<SpecificationReadModelShape>(r.Shape.ToString()),
                Enum.Parse<SpecificationMatchMode>(r.Match.ToString()),
                r.Values) with { Rows = r.Rows, Id = r.Id },
            Refusal f => SpecificationOutcomeDescriptor.Refusal(f.Reason, Enum.Parse<SpecificationRefusalKind>(f.Kind.ToString()), f.Mentioned),
            MessageCaused m => SpecificationOutcomeDescriptor.MessageCaused(name(m.Message), m.Values, m.Scheduled),
            BoundaryExpectation b => SpecificationOutcomeDescriptor.BoundaryExpectation(b.Query, b.Conflicting, b.NotConflicting),
            NothingEmitted => SpecificationOutcomeDescriptor.NothingEmitted(),
            _ => throw new NotSupportedException($"No SpecificationOutcomeDescriptor kind for {outcome.GetType().Name}"),
        };
    }
}
