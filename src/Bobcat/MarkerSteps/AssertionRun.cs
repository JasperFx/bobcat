using System.Runtime.ExceptionServices;
using Bobcat.Engine;

namespace Bobcat;

/// <summary>
/// A run of assertions that all get a chance to be evaluated, throwing only at the next action.
/// </summary>
/// <remarks>
/// <para>
/// <b>The problem.</b> An assertion library throws, so a test's first disagreement is its last: four
/// assertions in a row report one failure and three blanks. Storyteller gathered every wrong in a
/// specification and kept going, and that is most of what makes a specification report worth reading.
/// <see cref="SpecAssert"/> gives that to a Bobcat grammar; this gives it to an ordinary
/// <c>x.ShouldBe(7)</c>, with the test author writing nothing.
/// </para>
/// <para>
/// <b>Why it flushes at the next ACTION rather than at the end of the test.</b> A gathered failure
/// means the system disagreed with the specification, so every later assertion about the same values
/// is still worth hearing — but the next <i>action</i> would be operating on state the assertions just
/// proved wrong, and whatever it reported after that would be noise. So a maximal run of consecutive
/// assertion statements is evaluated together and the run's failures are thrown at its end, which the
/// generator marks as the last call site of the run.
/// </para>
/// <para>
/// <b>Only a statement-level call is ever gathered.</b> That is the generator's rule, and it is what
/// makes chaining safe: <c>x.ShouldNotBeNull().Name.ShouldBe("a")</c> consumes the first assertion's
/// result, so swallowing it would dereference null and report a <c>NullReferenceException</c> instead
/// of the assertion that actually failed. A call whose value is used throws as it always did.
/// </para>
/// </remarks>
public static class AssertionRun
{
    /// <summary>
    /// Run one assertion inside <paramref name="step"/>, gathering an assertion failure rather than
    /// letting it end the test — and, when <paramref name="flush"/>, throwing the run's failures.
    /// </summary>
    public static void Gather(Action assertion, IDisposable step, bool flush)
    {
        // With no scenario open nobody is collecting, and swallowing here would turn a red test green.
        // A decorated helper — or an assertion in a test that never opened a scenario — behaves exactly
        // as it did before.
        if (ScenarioRecorder.Current is not { } recording)
        {
            using (step) assertion();
            return;
        }

        try
        {
            assertion();
        }
        catch (Exception e) when (ProjectedFailure.IsAssertion(e))
        {
            (step as IStepHandle)?.Fail(e);
            recording.GatherAssertionFailure(e);
        }
        catch (Exception e)
        {
            // Not an assertion: the code broke rather than disagreed, and there is nothing to be
            // learned from carrying on. The step takes the blame and the exception goes where it was
            // going.
            (step as IStepHandle)?.Fail(e);
            step.Dispose();
            throw;
        }

        step.Dispose();

        if (flush) recording.FlushAssertionRun();
    }

    /// <summary>
    /// The same, with the CELL built from the call site rather than parsed out of a message.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why the cell has to be built here.</b> Shouldly recovers its subject expression by reading the
    /// source at the call site — which is exactly what interception moves. Intercepted, it finds a line
    /// of generated code and falls back to printing the actual value as the subject and "but was not"
    /// with nothing after it: a message strictly worse than the one it used to produce.
    /// </para>
    /// <para>
    /// So nothing is parsed. The <paramref name="subject"/> is the receiver expression the generator read
    /// from the syntax tree, and the values are the ones the interceptor was handed — which is better
    /// than the message ever was, because it is data rather than prose, and it is available whether the
    /// assertion reads well or not.
    /// </para>
    /// </remarks>
    /// <param name="subject">The receiver expression as written — the cell's name.</param>
    /// <param name="actual">The receiver's value.</param>
    /// <param name="expected">The expectation, when the assertion has exactly one.</param>
    /// <param name="comparison">
    /// What the assertion actually compared (issue #384). The generator only reaches this overload
    /// when its dialect had a member for the assertion, so there is no "unknown" to represent: an
    /// assertion outside the closed set goes through the cell-less overload instead and renders as
    /// a plain step line.
    /// </param>
    public static void Gather(
        Action assertion, IDisposable step, bool flush,
        string subject, object? actual, object? expected,
        Comparison comparison = Comparison.Equals)
    {
        if (ScenarioRecorder.Current is not { } recording)
        {
            using (step) assertion();
            return;
        }

        try
        {
            assertion();
        }
        catch (Exception e) when (ProjectedFailure.IsAssertion(e))
        {
            if (step is IStepHandle handle)
            {
                handle.AddCell(cellFor(subject, actual, expected, comparison));
                handle.Fail(e);
            }

            recording.GatherAssertionFailure(e);
        }
        catch (Exception e)
        {
            (step as IStepHandle)?.Fail(e);
            step.Dispose();
            throw;
        }

        step.Dispose();

        if (flush) recording.FlushAssertionRun();
    }

    private static CellResult cellFor(
        string subject, object? actual, object? expected, Comparison comparison)
        => new(subject, ResultStatus.failed)
        {
            // Null when the assertion has no single expectation — ShouldNotBeNull(),
            // ShouldBeEmpty(). The cell then reports only what the value WAS, which is all there
            // is to say, and the comparison below is what says why that is enough.
            Expected = comparison.HasExpectedValue() ? cellValue(expected) : null,
            Actual = cellValue(actual),

            // Without this the cell claimed an equality it never checked: ShouldBeGreaterThan(10)
            // against 3 rendered "expected '10', got '3'", and 10 is the bound (issue #384).
            Comparison = comparison
        };

    // bobcat#682: a value a sentence would leave as its placeholder -- null, "", an empty list -- still has
    // something to say in a cell: "expected '[]'", not "expected ''", which read as a blank
    private static string cellValue(object? value) => StepText.Value(value) ?? ScenarioValues.Describe(value);

    /// <summary>The same for an assertion that returns a value the caller discards.</summary>
    public static T? Gather<T>(Func<T> assertion, IDisposable step, bool flush)
    {
        var result = default(T);

        // The cast is the point (bobcat#937). `() => result = assertion()` is itself a value-returning
        // lambda, so without it overload resolution prefers this Func<T> overload over the Action one
        // and the method calls itself until the stack overflows.
        Gather((Action)(() => result = assertion()), step, flush);
        return result;
    }

    /// <summary>
    /// Shouldly's <c>ShouldSatisfyAllConditions</c> as a step with one sub-step per condition (bobcat#992, new in
    /// 1.6.0): <paramref name="step"/> is "x satisfies all of", and each condition runs inside its own step titled
    /// <paramref name="texts"/>[i], so every condition is evaluated and each failure shows under its own line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every condition runs, as Shouldly runs them all. An assertion failure is gathered like any other in the run, so
    /// it is thrown at the next action, with the rest. Any other exception fails its condition's step, the remaining
    /// conditions still run, and the first such exception is then rethrown: the code broke rather than disagreed.
    /// </para>
    /// <para>
    /// With no scenario open, or texts that do not line up with the conditions, <paramref name="original"/> runs, the
    /// Shouldly call exactly as written, inside <see cref="Gather(Action, IDisposable, bool)"/>.
    /// </para>
    /// </remarks>
    public static void SatisfyAll(Action original, IDisposable step, bool flush, string[] texts, Action[] conditions)
    {
        if (ScenarioRecorder.Current is not { } recording || texts.Length != conditions.Length)
        {
            Gather(original, step, flush);
            return;
        }

        Exception? broke = null;
        for (var i = 0; i < conditions.Length; i++)
        {
            var condition = ScenarioRecorder.Step("Then", texts[i]);
            try
            {
                conditions[i]();
            }
            catch (Exception e) when (ProjectedFailure.IsAssertion(e))
            {
                (condition as IStepHandle)?.Fail(e);
                recording.GatherAssertionFailure(e);
            }
            catch (Exception e)
            {
                (condition as IStepHandle)?.Fail(e);
                broke ??= e;
            }

            condition.Dispose();
        }

        if (broke is not null)
        {
            (step as IStepHandle)?.Fail(broke);
            step.Dispose();
            ExceptionDispatchInfo.Capture(broke).Throw();
        }

        step.Dispose();

        if (flush) recording.FlushAssertionRun();
    }

    /// <summary>
    /// <see cref="SatisfyAll(Action, IDisposable, bool, string[], Action[])"/> for the <c>Action&lt;T&gt;</c> overload,
    /// each condition handed <paramref name="actual"/>.
    /// </summary>
    public static void SatisfyAll<T>(Action original, IDisposable step, bool flush, string[] texts, T actual,
        Action<T>[] conditions)
        => SatisfyAll(original, step, flush, texts,
            conditions.Select(condition => (Action)(() => condition(actual))).ToArray());

    /// <summary>
    /// Throw what a run gathered: the original exception when there was one — so an IDE still shows
    /// the library's own expected/actual diff — and a summary when there were several.
    /// </summary>
    internal static void Throw(List<Exception> gathered)
    {
        if (gathered.Count == 0) return;

        if (gathered.Count == 1)
        {
            // Rethrown with its stack intact, so the failure a developer sees at the breakpoint is the
            // one their assertion library produced and not a Bobcat wrapper around it.
            ExceptionDispatchInfo.Capture(gathered[0]).Throw();
        }

        var lines = gathered.Select((x, i) => $"  {i + 1}. {x.Message.Replace("\n", "\n     ")}");

        throw new SpecAssertionException(
            $"{gathered.Count} assertions failed before the next action:" + Environment.NewLine
            + string.Join(Environment.NewLine, lines));
    }
}
