using System.Globalization;
using Bobcat.Engine;
using Bobcat.Runtime;

namespace Bobcat.Histories;

internal sealed record HistoryPlan(Type Start)
{
    public IReadOnlyList<Type> Included { get; init; } = [];
    public IReadOnlyDictionary<(Type Type, string Member), Func<Random, object?>> Each { get; init; } = new Dictionary<(Type, string), Func<Random, object?>>();
    public int MaxEvents { get; init; } = AnyHistory.DefaultMaxEvents;
    public int Histories { get; init; } = AnyHistory.DefaultHistories;
    public int Seed { get; init; } = 1;

    /// <summary>More events a history may start with, besides <see cref="Start"/> (bobcat#1037): one is drawn per history.</summary>
    public IReadOnlyList<Type> OtherStarts { get; init; } = [];

    /// <summary>What the Event Model says about each event's fields (bobcat#1037). Empty for a hand-listed history.</summary>
    public IReadOnlyDictionary<Type, IReadOnlyDictionary<string, FieldShape>> Shapes { get; init; } = new Dictionary<Type, IReadOnlyDictionary<string, FieldShape>>();

    /// <summary>The aggregate and the model the events were read from, for <c>FromEventModel</c>.</summary>
    public (Type Aggregate, string Model)? FromModel { get; init; }

    public IReadOnlyList<Type> Starts => [Start, .. OtherStarts];

    public string StartNames => string.Join(" or ", Starts.Select(x => x.Name));
}

/// <summary>One rule checked over many generated histories, and the shortest one that breaks it.</summary>
internal sealed class HistoryCheck<TState>(
    HistoryPlan plan, Func<TState?, object, TState?> evolve, Func<TState, object, bool>? allowing, Func<TState, bool> holds)
{
    // How often an event is drawn again after Allowing refused one, before the history is left as long as it got
    private const int DrawsPerEvent = 20;

    // Folds are in memory, so this is well under a second; it only stops a slow one from simplifying for minutes
    private const int MaxSimplifications = 5_000;

    /// <summary>What went wrong. Two histories break a rule the same way when their kinds agree.</summary>
    private sealed record Broken(string Kind, string Message);

    /// <summary>One history as it is folded, event by event.</summary>
    private sealed class Fold
    {
        public readonly List<GeneratedObject> Kept = new();
        public TState? State;
        public Broken? Broken;
        public bool Ended;
        public bool Stopped => Ended || Broken is not null;
    }

    public void Run(string rule)
    {
        var seed = seedFrom(Environment.GetEnvironmentVariable(AnyHistory.SeedVariable), rule);
        var count = countFrom(Environment.GetEnvironmentVariable(AnyHistory.HistoriesVariable));

        recordGiven();
        using var step = ScenarioRecorder.Step("Then", "always " + rule);

        var occurred = new HashSet<Type>();
        var (wanted, continued) = (0, 0);
        for (var i = 0; i < count; i++)
        {
            var historySeed = unchecked(seed + i);
            var (fold, target) = generate(historySeed);
            if (fold.Broken is not null)
            {
                fail(rule, simplify(fold), i, historySeed);
                return;
            }

            occurred.UnionWith(fold.Kept.Select(x => x.Type));
            if (target <= 1) continue;
            wanted++;
            if (fold.Kept.Count > 1 || fold.Ended) continued++;
        }

        // A rule that was hardly tried has not been shown to hold, and a green step would say that it had
        if (continued * 2 < wanted)
        {
            var problem = $"proved too little: only {continued} of {wanted} histories got past {plan.StartNames}, because Allowing(...) refused the events after it";
            recordWrong(problem);
            throwOutsideAScenario($"always {rule}: {problem}");
            return;
        }

        var never = plan.Included.Where(x => !occurred.Contains(x)).Select(x => x.Name).ToList();
        ScenarioRecorder.RecordCell(new CellResult("histories", ResultStatus.ok, $"held for {count} {(count == 1 ? "history" : "histories")} of up to {plan.MaxEvents} events, seed {seed}"
                                     + (never.Count > 0 ? $"; {string.Join(", ", never)} never happened" : "")));
    }

    private void recordGiven()
    {
        if (plan.FromModel is { } model)
        {
            using (ScenarioRecorder.Step("Given", $"any history of {model.Aggregate.Name}, from the Event Model {model.Model}")) { }
        }

        using (ScenarioRecorder.Step("Given", $"any history starting with {plan.StartNames}")) { }

        foreach (var type in plan.Included)
        {
            using (ScenarioRecorder.Step("Given", $"including any number of {type.Name}")) { }
        }
    }

    // ---- generating ----------------------------------------------------------------------------

    private (Fold Fold, int Target) generate(int seed)
    {
        // Neighbouring seeds give Random neighbouring first numbers, so they are spread apart first
        var random = new Random(unchecked((int)((uint)seed * 2654435769u) ^ (seed >>> 15)));
        var values = new HistoryValues(random, plan.Each, plan.Shapes);

        // Short histories more often than long ones: they are as likely to break a rule, and quicker to read
        var target = plan.Included.Count == 0 ? 1 : 1 + random.Next(random.Next(plan.MaxEvents) + 1);

        return (probing(isHeld =>
        {
            var fold = new Fold();
            add(fold, values.StartingEvent(plan.OtherStarts.Count == 0 ? plan.Start : plan.Starts[random.Next(plan.Starts.Count)]), isHeld);

            while (fold.Kept.Count < target && !fold.Stopped)
            {
                var added = false;
                for (var draw = 0; draw < DrawsPerEvent && !added; draw++)
                    added = add(fold, values.Event(plan.Included[random.Next(plan.Included.Count)]), isHeld);

                if (!added) break;
            }

            return fold;
        }), target);
    }

    private Fold replay(IReadOnlyList<GeneratedObject> events) => probing(isHeld =>
    {
        var fold = new Fold();
        foreach (var e in events)
        {
            if (fold.Stopped) break;
            add(fold, e, isHeld);
        }

        return fold;
    });

    /// <summary>Fold one event in and check the rule. False when <c>Allowing</c> refused it.</summary>
    private bool add(Fold fold, GeneratedObject generated, Func<Broken?> wrongs)
    {
        var e = generated.Build();
        if (fold.Kept.Count > 0 && allowing is not null && !allowing(fold.State!, e)) return false;

        fold.Kept.Add(generated);
        var doing = $"folding {generated.Type.Name}";
        try
        {
            fold.State = evolve(fold.State, e);
            if (fold.State is null)
            {
                fold.Ended = true;
                return true;
            }

            doing = "checking the rule";
            fold.Broken = holds(fold.State) ? wrongs() : new Broken("rule", "");
        }
        catch (Exception exception) when (DecisionTableComparer.IsRowFailure(exception))
        {
            fold.Broken = ProjectedFailure.IsAssertion(exception)
                ? new Broken("rule", exception.Message.Trim())
                : new Broken(doing + exception.GetType().FullName, $"{doing} threw {exception.GetType().Name}: {exception.Message}");
        }

        return true;
    }

    /// <summary>
    /// Run with a recording of its own open. A rule may be written with SpecAssert and step helpers, and what those
    /// record while a hundred histories are tried is not what the specification did; but a wrong they record is one.
    /// </summary>
    private static Fold probing(Func<Func<Broken?>, Fold> run)
        => ScenarioRecorder.Probe(recording => run(
            () => recording.GatheredFailures() is { } wrong ? new Broken("rule", wrong.Trim()) : null));

    // ---- simplifying ---------------------------------------------------------------------------

    /// <summary>
    /// The fewest events and simplest values that still break the rule in the same way: leave out runs of events,
    /// the longest first, then make each value simpler, until neither helps. The starting event always stays.
    /// </summary>
    private Fold simplify(Fold broken)
    {
        var kind = broken.Broken!.Kind;
        var best = broken;
        var tries = 0;

        bool isBetter(IReadOnlyList<GeneratedObject> events)
        {
            if (tries++ >= MaxSimplifications) return false;
            var fold = replay(events);
            if (fold.Broken?.Kind != kind) return false;

            best = fold;
            return true;
        }

        bool leaveOut()
        {
            var any = false;
            for (var length = Math.Max(1, (best.Kept.Count - 1) / 2); length > 0; length /= 2)
            {
                for (var at = 1; at + length <= best.Kept.Count;)
                {
                    if (isBetter([.. best.Kept.Take(at), .. best.Kept.Skip(at + length)])) any = true;
                    else at++;
                }
            }

            return any;
        }

        bool simplerValues()
        {
            var any = false;
            for (var i = 0; i < best.Kept.Count; i++)
            {
                while (i < best.Kept.Count && best.Kept[i].Simpler().Any(x => isBetter([.. best.Kept.Take(i), (GeneratedObject)x, .. best.Kept.Skip(i + 1)])))
                    any = true;
            }

            return any;
        }

        while (leaveOut() | simplerValues())
        {
        }

        return best;
    }

    // ---- reporting -----------------------------------------------------------------------------

    private void fail(string rule, Fold fold, int before, int seed)
    {
        var broken = fold.Broken!;
        var events = fold.Kept.Select(x => ScenarioValues.Describe(x.Build())).ToList();
        var state = broken.Kind.StartsWith("folding", StringComparison.Ordinal) ? null : ScenarioValues.Describe(fold.State);

        var problem = $"broken by {(events.Count == 1 ? "1 event" : events.Count + " events")}"
                      + (broken.Message.Length > 0 ? ": " + broken.Message : "")
                      + $" ({(before == 0 ? "the first history" : $"after {before} that held")}; replay it with {AnyHistory.SeedVariable}={seed.ToString(CultureInfo.InvariantCulture)})";

        recordWrong(problem);

        // bobcat#1036: kept with the failure, so the results file, the monitor and `bobcat run --failed` have it
        ScenarioRecorder.Current?.RecordHistorySeed(new HistorySeed(rule, seed));
        for (var i = 0; i < events.Count; i++)
        {
            using (ScenarioRecorder.Step(i > 0 && i == events.Count - 1 ? "When" : "Given", events[i])) { }
        }

        using (ScenarioRecorder.Step("Then", state is null ? broken.Message : $"the state is {state}")) { }

        throwOutsideAScenario($"always {rule}: {problem}\n  " + string.Join("\n  ", events) + (state is null ? "" : "\n  => " + state));
    }

    private static void recordWrong(string problem)
        => ScenarioRecorder.RecordCell(new CellResult("histories", ResultStatus.failed) { Note = problem });

    // SpecAssert is silent outside a scenario. A rule is only ever checked to fail a test, so this isn't
    private static void throwOutsideAScenario(string message)
    {
        if (ScenarioRecorder.Current is null) throw new SpecAssertionException(message);
    }

    private int seedFrom(string? variable, string rule)
    {
        // An explicit seed always wins; then the one this rule last failed on, when a replay named it (bobcat#1036)
        if (string.IsNullOrWhiteSpace(variable))
            return HistorySeeds.ReplayFor(ScenarioRecorder.Current?.Uid, rule) ?? plan.Seed;
        if (variable.Trim().Equals("random", StringComparison.OrdinalIgnoreCase)) return Random.Shared.Next();
        return int.TryParse(variable, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seed)
            ? seed
            : throw new SpecCriticalException($"{AnyHistory.SeedVariable} is '{variable}'. Give it a whole number, or 'random'.");
    }

    private int countFrom(string? variable)
    {
        if (string.IsNullOrWhiteSpace(variable)) return plan.Histories;
        return int.TryParse(variable, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? Math.Max(count, plan.Histories)
            : throw new SpecCriticalException($"{AnyHistory.HistoriesVariable} is '{variable}'. Give it a whole number.");
    }
}
