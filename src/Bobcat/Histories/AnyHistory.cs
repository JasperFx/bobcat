using System.Linq.Expressions;
using Bobcat.Engine;
using Bobcat.Histories;

namespace Bobcat;

/// <summary>
/// A rule that has to hold for any history of events, rather than for one history somebody thought of
/// (bobcat#983). Bobcat generates many, folds each in memory and checks the rule after every event. One that
/// breaks it is cut down to the fewest events and simplest values that still do, and shown as steps.
/// </summary>
/// <remarks>
/// <code>
/// AnyHistory.StartingWith&lt;CartCreated&gt;()
///     .Including&lt;ItemAdded&gt;()
///     .Including&lt;ItemRemoved&gt;()
///     .FoldedBy&lt;Cart&gt;(Cart.Evolve)
///     .Always("a cart holds at most 3 items", cart =&gt; cart.Items.Count &lt;= 3);
/// </code>
/// <para>
/// The histories are the same on every run: the first comes from <see cref="AnyHistoryEvents.Seed"/>, the
/// next from the seed after it, and so on. <c>BOBCAT_HISTORY_SEED</c> starts from another seed, or a random one
/// (<c>random</c>), and <c>BOBCAT_HISTORIES</c> raises how many are checked.
/// </para>
/// </remarks>
public static class AnyHistory
{
    /// <summary>The seed to start from instead of the specification's own: a number, or <c>random</c>.</summary>
    public const string SeedVariable = "BOBCAT_HISTORY_SEED";

    /// <summary>
    /// A replay file (bobcat#1036): the seed each specification's rule failed on, written by <c>bobcat run --failed</c>
    /// and <c>--repeat</c>. A rule it names starts from that seed; <see cref="SeedVariable"/>, when set, still wins.
    /// </summary>
    public const string SeedsVariable = "BOBCAT_HISTORY_SEEDS";

    /// <summary>How many histories to check, when it is more than the specification asks for.</summary>
    public const string HistoriesVariable = "BOBCAT_HISTORIES";

    public const int DefaultHistories = 100;
    public const int DefaultMaxEvents = 50;

    /// <summary>Every history opens with a <typeparamref name="TStart"/>, and has only the one.</summary>
    [StepText("any history starting with {TStart}", Keyword = "Given")]
    public static AnyHistoryEvents StartingWith<TStart>() where TStart : notnull => new(new HistoryPlan(typeof(TStart)));

    /// <summary>
    /// Any history of <typeparamref name="TAggregate"/>, with its events read from the Event Model (bobcat#1037): a
    /// history opens with an event of a slice that starts the stream (<c>StartsStream&lt;TAggregate&gt;()</c>) and goes on
    /// with any number of the events the other slices against it emit. The model's field shapes come first
    /// (<c>Identity()</c>, <c>[Generated]</c>, <c>[Pii]</c>, <c>Optional()</c>), then declared defaults, then generated values.
    /// </summary>
    /// <remarks>
    /// The model is every <c>EventModelDefinition</c> in the loaded assemblies. A model that declares nothing for the
    /// aggregate, or never says what starts its stream, fails naming what is missing, rather than checking an empty
    /// history. <see cref="AnyHistoryEvents.Including{TEvent}"/>, <see cref="AnyHistoryEvents.Each{TEvent, TMember}"/>
    /// and <c>Allowing</c> work on top, as they do for a history listed by hand.
    /// </remarks>
    [StepText("any history of {TAggregate}, from the Event Model", Keyword = "Given")]
    public static AnyHistoryEvents FromEventModel<TAggregate>() => new(EventModelHistories.PlanFor(typeof(TAggregate)));

    /// <summary>
    /// The same, from one model: an <c>EventModelDefinition</c> (built here) or an <c>EventModelDescriptor</c>. For a
    /// process holding several models, or one whose definition has no parameterless constructor.
    /// </summary>
    [StepText("any history of {TAggregate}, from the Event Model", Keyword = "Given")]
    public static AnyHistoryEvents FromEventModel<TAggregate>(object model)
        => new(EventModelHistories.PlanFor(typeof(TAggregate), model ?? throw new ArgumentNullException(nameof(model))));
}

/// <summary>The events a history is made of, and the values they take. Each call gives a new one.</summary>
public sealed class AnyHistoryEvents
{
    private readonly HistoryPlan _plan;

    internal AnyHistoryEvents(HistoryPlan plan) => _plan = plan;

    /// <summary>After the first event, a history can have any number of these, in any order.</summary>
    [StepText("including any number of {TEvent}", Keyword = "Given")]
    public AnyHistoryEvents Including<TEvent>() where TEvent : notnull
        => new(_plan with { Included = [.. _plan.Included.Where(x => x != typeof(TEvent)), typeof(TEvent)] });

    /// <summary>
    /// How <paramref name="member"/> gets its value, where a generated one would be wrong for the type.
    /// Take every random choice from the <see cref="Random"/> given, or the same seed won't give the same history.
    /// </summary>
    public AnyHistoryEvents Each<TEvent, TMember>(Expression<Func<TEvent, TMember>> member, Func<Random, TMember> value)
    {
        if (member.Body is not MemberExpression { Expression: ParameterExpression } named)
            throw new SpecCriticalException($"Each(...) names one member of {typeof(TEvent).Name}, such as x => x.Price, not '{member.Body}'.");

        return new(_plan with
        {
            Each = new Dictionary<(Type, string), Func<Random, object?>>(_plan.Each) { [(typeof(TEvent), named.Member.Name)] = random => value(random) }
        });
    }

    /// <summary>The most events a history has, the starting one included. 50 unless this says otherwise.</summary>
    public AnyHistoryEvents UpTo(int events)
        => events > 0 ? new(_plan with { MaxEvents = events }) : throw new SpecCriticalException("A history has at least its starting event, so UpTo(...) takes 1 or more.");

    /// <summary>How many histories to check. 100 unless this says otherwise.</summary>
    public AnyHistoryEvents Histories(int count)
        => count > 0 ? new(_plan with { Histories = count }) : throw new SpecCriticalException("Checking no histories proves nothing, so Histories(...) takes 1 or more.");

    /// <summary>The seed of the first history. 1 unless this says otherwise.</summary>
    public AnyHistoryEvents Seed(int seed) => new(_plan with { Seed = seed });

    /// <summary>
    /// How a history becomes state: the state so far (<c>default</c> before the first event) and an event give the
    /// next state. A null state ends the history there, as deleting an aggregate does.
    /// </summary>
    public AnyHistoryOf<TState> FoldedBy<TState>(Func<TState?, object, TState?> evolve) => new(_plan, evolve, null);
}

/// <summary>Any history, folded into a <typeparamref name="TState"/>.</summary>
public sealed class AnyHistoryOf<TState>
{
    private readonly HistoryPlan _plan;
    private readonly Func<TState?, object, TState?> _evolve;
    private readonly Func<TState, object, bool>? _allowing;

    internal AnyHistoryOf(HistoryPlan plan, Func<TState?, object, TState?> evolve, Func<TState, object, bool>? allowing)
    {
        _plan = plan;
        _evolve = evolve;
        _allowing = allowing;
    }

    /// <summary>
    /// Which events can happen next, given the state so far. An event it refuses never joins the history, as the
    /// application would never have recorded it. Given twice, both have to allow the event.
    /// </summary>
    public AnyHistoryOf<TState> Allowing(Func<TState, object, bool> allowed)
        => new(_plan, _evolve, _allowing is { } before ? (state, e) => before(state, e) && allowed(state, e) : allowed);

    /// <summary>
    /// The rule <paramref name="holds"/> states is true after every event of every history. Recorded as one step.
    /// </summary>
    /// <param name="rule">The rule in the reader's words: <c>a cart holds at most 3 items</c>.</param>
    [StepText("always {rule}", Keyword = "Then")]
    public AnyHistoryOf<TState> Always(string rule, Func<TState, bool> holds)
    {
        new HistoryCheck<TState>(_plan, _evolve, _allowing, holds).Run(rule);
        return this;
    }

    /// <summary>The same rule as assertions: it holds unless <paramref name="assertions"/> throws or records a wrong.</summary>
    [StepText("always {rule}", Keyword = "Then")]
    public AnyHistoryOf<TState> Always(string rule, Action<TState> assertions)
        => Always(rule, state =>
        {
            assertions(state);
            return true;
        });
}
