using System.Collections.Concurrent;

namespace Bobcat;

/// <summary>
/// The grammar steps a projected test <b>will</b> call, in source order, keyed by the
/// <c>{Feature}/{Scenario}</c> identity they belong to.
/// </summary>
/// <remarks>
/// <para>
/// <b>The third kind of step, and why all three are kept apart.</b>
/// <see cref="DeclaredSteps"/> is what the author <i>said</i> in a marker comment.
/// <see cref="ScenarioRecorder.RecordedStep"/> is what actually <i>ran</i>. This is what the test
/// is <i>going to</i> call — every <c>[BobcatStep]</c> invocation in the method body, read off the
/// syntax tree at compile time.
/// </para>
/// <para>
/// <b>It buys two things that were impossible without it.</b> A projected specification can be
/// <b>previewed</b> — shown without being run, which is what <c>bobcat preview</c> does — because
/// a projected test's steps are a method body, and there is no other plan to read. And a scenario that <b>stopped
/// early</b> can render the steps it never reached in grey, instead of them silently vanishing —
/// Storyteller greyed them out, and the difference between "this step passed" and "this step was
/// never attempted" is the whole value of an aborted spec's report.
/// </para>
/// <para>
/// <b>Matched by ordinal, never by text.</b> Each call site has an index within its test method,
/// and the interceptor passes that index to the recorder — so "which planned steps ran" is a set
/// lookup rather than a guess. Matching on rendered text would break the moment a helper is called
/// twice, in a loop, or behind an <c>if</c>; matching on ordinal handles all three, because the
/// ordinal is a fact about the source rather than about the execution.
/// </para>
/// </remarks>
public static class PlannedSteps
{
    private static readonly ConcurrentDictionary<string, IReadOnlyList<PlannedStep>> _byUid = new();

    /// <summary>
    /// Declare the grammar steps of one scenario, in source order. Called from generated code;
    /// last registration wins.
    /// </summary>
    public static void Register(string uid, params PlannedStep[] steps) => _byUid[uid] = steps;

    /// <summary>The planned steps for a scenario, or an empty list — never null.</summary>
    public static IReadOnlyList<PlannedStep> For(string uid)
        => _byUid.TryGetValue(uid, out var steps) ? steps : [];

    /// <summary>Every scenario identity with a plan. What a preview enumerates.</summary>
    public static IReadOnlyCollection<string> KnownScenarios => _byUid.Keys.ToList();

    /// <summary>
    /// Forget one scenario's planned steps. Test-only, and deliberately per scenario: this registry is
    /// process-wide, test classes run in parallel, and a wholesale clear from one class wiped the
    /// registrations another class had just made — the intermittent empty renders in the
    /// <c>MarkerSteps</c> tests. A test registers under a uid of its own and removes only that.
    /// </summary>
    internal static void Remove(string uid) => _byUid.TryRemove(uid, out _);
}

/// <summary>
/// One <c>[BobcatStep]</c> call a projected test will make.
/// </summary>
/// <param name="Keyword">Given, When, Then — or empty, for a grammar that spells no keyword.</param>
/// <param name="Template">
/// The step text as the attribute declares it, placeholders and all — <c>Start with {value}</c>.
/// Deliberately NOT the rendered sentence: at preview time the arguments have not been evaluated,
/// and a preview that invented values would be describing a run that never happened.
/// </param>
/// <param name="Grammar">
/// The helper this step binds to, as <c>Type.Method</c>. The answer to "why did my step match that
/// grammar".
/// </param>
/// <param name="DeclaredStepNumber">
/// 1-based position in <see cref="DeclaredSteps"/> of the marker comment this call sits under, or
/// null when it sits under none.
/// </param>
/// <param name="Line">1-based line of the call site, so a preview can point at the source.</param>
/// <param name="Table">
/// The table literal the call hands its <see cref="StepTable"/> parameter, exactly as written, when
/// that argument is a compile-time constant (bobcat#827) — a raw string literal, or an interpolation
/// whose holes are all constants such as <c>nameof(Order.Total)</c>. Null when the step takes no
/// table, or when its table is built at run time or passed through a variable: a preview then shows
/// the sentence only, by design, because a table it cannot read is not one it should invent.
/// The TEXT rather than parsed rows, so that <see cref="StepTable.Parse"/> stays the one reader of a
/// table literal: what the preview shows is what the run will hand the helper.
/// </param>
public sealed record PlannedStep(
    string Keyword,
    string Template,
    string Grammar,
    int? DeclaredStepNumber,
    int Line,
    string? Table = null)
{
    public override string ToString() => Keyword.Length > 0 ? $"{Keyword} {Template}" : Template;

    /// <summary>
    /// The helper's id in the suite's vocabulary (bobcat#552, <see cref="Runtime.VocabularyHelper.Id"/>): its
    /// full signature, so overloads stay apart where <see cref="Grammar"/> runs them together. Null from a
    /// generator that predates it. A step that ran from this call site carries it into the results file,
    /// which is how <c>bobcat vocabulary --usage</c> knows what a helper cost.
    /// </summary>
    /// <remarks>
    /// An init property rather than a constructor parameter, so plans compiled against an earlier Bobcat
    /// still construct.
    /// </remarks>
    public string? Helper { get; init; }

    /// <summary>
    /// <see cref="Table"/> read as a table, or null when there is none or the text is not one. Never
    /// throws: a preview must not fail over a literal the run itself would refuse.
    /// </summary>
    public StepTable? ParsedTable()
    {
        if (string.IsNullOrWhiteSpace(Table)) return null;

        try
        {
            return StepTable.Parse(Table!);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
