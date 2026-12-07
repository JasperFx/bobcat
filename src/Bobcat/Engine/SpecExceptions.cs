using Bobcat.Runtime;

namespace Bobcat.Engine;

/// <summary>
/// Throw from a step to signal that the current scenario should be aborted
/// but subsequent scenarios should continue.
/// </summary>
/// <remarks>
/// Links to its page in the error reference through <see cref="Exception.HelpLink"/> only (bobcat#931). Its message is
/// the step's own abort reason, rendered as the step's error in every report, so it carries no <c>See</c> line.
/// </remarks>
public class SpecCriticalException : Exception
{
    public SpecCriticalException(string message) : base(message)
    {
        HelpLink = BobcatErrorReference.For("spec-critical-exception");
    }

    public SpecCriticalException(string message, Exception inner) : base(message, inner)
    {
        HelpLink = BobcatErrorReference.For("spec-critical-exception");
    }
}

/// <summary>
/// Throw from a step to signal that the entire test suite should stop.
/// Use for unrecoverable infrastructure failures (host won't start, database gone, etc).
/// </summary>
/// <remarks>
/// Links to its page in the error reference through <see cref="Exception.HelpLink"/> only (bobcat#931). Its message is
/// the author's account of what was lost, which every halted scenario repeats inside its own
/// <see cref="SpecEnvironmentLostException"/>; that one carries the <c>See</c> line.
/// </remarks>
public class SpecCatastrophicException : Exception
{
    public SpecCatastrophicException(string message) : base(message)
    {
        HelpLink = BobcatErrorReference.For("spec-catastrophic-exception");
    }

    public SpecCatastrophicException(string message, Exception inner) : base(message, inner)
    {
        HelpLink = BobcatErrorReference.For("spec-catastrophic-exception");
    }
}

/// <summary>
/// What every scenario opening after a <see cref="SpecCatastrophicException"/> fails with (bobcat#539):
/// the environment is gone, so the scenario is not run. Its message names where the environment was
/// lost and what the catastrophic failure said; that one failure, not this, is what to fix.
/// </summary>
/// <remarks>
/// A <see cref="SpecCatastrophicException"/> itself, so a retry policy refuses it for the same reason
/// it refuses the original. It carries no inner exception on purpose: a suite of hundreds of halted
/// tests would otherwise print the same startup stack trace hundreds of times. Its message ends with a
/// line linking to its page in the error reference (bobcat#931).
/// </remarks>
public class SpecEnvironmentLostException : SpecCatastrophicException
{
    public SpecEnvironmentLostException(EnvironmentLoss loss)
        : base($"{loss.Describe()} (this scenario did not run)")
    {
        Loss = loss;
        HelpLink = BobcatErrorReference.For("spec-environment-lost-exception");
    }

    /// <summary>The catastrophic failure that lost the environment.</summary>
    public EnvironmentLoss Loss { get; }

    /// <summary>The message, with a last line linking to this exception's page in the error reference (bobcat#931).</summary>
    public override string Message => BobcatErrorReference.AppendTo(base.Message, HelpLink);
}

/// <summary>
/// Signals a misconfigured Bobcat test run (wiring footguns) — surfaced with actionable
/// guidance instead of a cryptic downstream or native failure.
/// </summary>
public class BobcatConfigurationException : Exception
{
    public BobcatConfigurationException(string message) : base(message)
    {
        HelpLink = BobcatErrorReference.For("bobcat-configuration-exception");
    }

    public BobcatConfigurationException(string message, Exception inner) : base(message, inner)
    {
        HelpLink = BobcatErrorReference.For("bobcat-configuration-exception");
    }

    /// <summary>The message, with a last line linking to this exception's page in the error reference (bobcat#931).</summary>
    public override string Message => BobcatErrorReference.AppendTo(base.Message, HelpLink);
}

/// <summary>
/// Throw from a step to signal an <b>assertion</b> failure from plain code — the step is marked
/// <see cref="ResultStatus.failed"/> at <see cref="FailureLevel.Assertion"/> and the scenario
/// continues, exactly as a <c>[Check]</c> returning false or a failed cell comparison would.
/// Any other exception escaping a step is <see cref="FailureLevel.Critical"/> and aborts the
/// scenario. This is what lets a typed assertion helper (<c>ThenEvents(...)</c>,
/// <c>ThenDocument&lt;T&gt;(...)</c>) keep "assertion failures accumulate, action failures stop"
/// semantics without the step having to return a bool.
/// </summary>
/// <remarks>
/// Links to its page in the error reference through <see cref="Exception.HelpLink"/> only (bobcat#931). Its message is
/// the specification's failure text, the wrongs it gathered, so it carries no <c>See</c> line: an ordinary red
/// specification is not a Bobcat problem to look up.
/// </remarks>
public class SpecAssertionException : Exception
{
    public SpecAssertionException(string message) : base(message)
    {
        HelpLink = BobcatErrorReference.For("spec-assertion-exception");
    }

    public SpecAssertionException(string message, Exception inner) : base(message, inner)
    {
        HelpLink = BobcatErrorReference.For("spec-assertion-exception");
    }
}

/// <summary>
/// A written cell that cannot be read as the type it binds to.
/// </summary>
/// <remarks>
/// <b>Deliberately outside the <c>Spec*</c> tier vocabulary.</b> Those three words mean something to
/// the runner — assertion, critical, catastrophic — and a bad cell is none of them: it is one row's
/// problem, which <c>DecisionTableComparer.IsRowFailure</c> therefore admits so the row fails, the
/// grid shows which cell, and the remaining rows still run. A table literal only exists at run
/// time, so this is where the mistake surfaces. A grid that knows which column the cell came from
/// reports it as an <c>invalid</c> cell in that column rather than as the row's error (bobcat#544),
/// because it is a defect in the specification, decidable without running the system.
/// <para>
/// Links to its page in the error reference through <see cref="Exception.HelpLink"/> only (bobcat#931). Its message is
/// the text of the invalid cell in the grid, so it carries no <c>See</c> line.
/// </para>
/// </remarks>
public class BadCellException : Exception
{
    public BadCellException(string message) : base(message)
    {
        Reason = message;
        HelpLink = BobcatErrorReference.For("bad-cell-exception");
    }

    public BadCellException(string message, Exception inner) : base(message, inner)
    {
        Reason = message;
        HelpLink = BobcatErrorReference.For("bad-cell-exception");
    }

    /// <summary>
    /// The member path the cell was written for (a table column), when the reader knew it; null
    /// otherwise.
    /// </summary>
    public string? Path { get; init; }

    /// <summary>What was wrong with the cell, without the path prefix <see cref="Path"/> carries.</summary>
    public string Reason { get; init; }
}

/// <summary>
/// A <c>Pending = true</c> specification in a strict run (<c>BOBCAT_LIFECYCLE=strict</c>, C13 of the
/// BDD tools comparison): strict means nothing unfinished, so a stub fails instead of being skipped.
/// The message is <c>pending specification in strict mode: &lt;identity&gt;</c>, then a line linking to this
/// exception's page in the error reference (bobcat#931).
/// </summary>
public class PendingSpecificationException : Exception
{
    public PendingSpecificationException(string identity) : base(SpecLifecycle.PendingInStrictMode(identity))
    {
        Identity = identity;
        HelpLink = BobcatErrorReference.For("pending-specification-exception");
    }

    /// <summary>The pending specification's <c>{Feature}/{Scenario}</c> identity.</summary>
    public string Identity { get; }

    /// <summary>The message, with a last line linking to this exception's page in the error reference (bobcat#931).</summary>
    public override string Message => BobcatErrorReference.AppendTo(base.Message, HelpLink);
}
