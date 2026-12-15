namespace Bobcat.Engine;

/// <summary>
/// The ambient clock specs resolve time against (relative tokens, clock grammars, and —
/// when shared — the system under test). Backed by an <see cref="AsyncLocal{T}"/> so each
/// scenario's flow has its own clock; the test runner resets it to a fresh controllable
/// clock per scenario. Falls back to <see cref="TimeProvider.System"/> outside a test run.
/// </summary>
/// <remarks>
/// <para>
/// <b>A clock a specification takes control of is also published to the host (bobcat#938).</b> An
/// <see cref="AsyncLocal{T}"/> only reaches code running on the specification's own execution
/// context. Alba's TestServer runs a request on the thread pool without it, and Wolverine's local
/// queues and background agents run on loops the host started, so before #938 a handler there read
/// the real time however the specification had frozen the clock. <see cref="Set"/>,
/// <see cref="Controllable"/> and <see cref="ResetToControllable"/> therefore also publish the
/// flow's clock process-wide, and <see cref="Shared"/> — what <c>services.ShareClock()</c> serves the
/// application — falls back to it on a flow that has no clock of its own.
/// </para>
/// <para>
/// The published clock is withdrawn when its scenario closes, or when its flow calls
/// <see cref="Reset"/>. A specification run outside a Bobcat scenario (no runner adapter) keeps it
/// published until it resets the clock or another specification publishes one.
/// </para>
/// </remarks>
public static class BobcatClock
{
    private static readonly AsyncLocal<TimeProvider?> _current = new();

    // The clock the most recent specification took control of, and the scenario it belongs to.
    // Immutable and swapped whole, so a reader on any thread sees one consistent pair.
    private static Published? _published;

    private sealed record Published(TimeProvider Clock, ScenarioRecorder.Recording? Owner);

    /// <summary>This flow's clock, or the real time when the flow has none.</summary>
    public static TimeProvider Current => _current.Value ?? TimeProvider.System;

    /// <summary>
    /// The clock the system under test reads through <c>services.ShareClock()</c> (bobcat#938): this
    /// flow's own clock when it has one, otherwise the clock a running specification took control of,
    /// otherwise the real time.
    /// </summary>
    /// <remarks>
    /// A flow inside a scenario that fixed no clock of its own reads the real time, as it always did,
    /// rather than a clock another specification running in parallel fixed — unless the published
    /// clock is that same scenario's, which is how a host the scenario started itself (its background
    /// loops captured the scenario's context before the clock was fixed) still follows it. A flow
    /// that belongs to no scenario — a TestServer request, a Wolverine listener, a background agent —
    /// reads the published clock. With several specifications fixing clocks at once that is the one
    /// that fixed it most recently, so specifications that share a host and fix its time should not
    /// run in parallel, which they already cannot do safely over one host's state.
    /// </remarks>
    public static TimeProvider Shared
    {
        get
        {
            if (_current.Value is { } own) return own;

            var published = Volatile.Read(ref _published);
            if (published is null) return TimeProvider.System;

            var scenario = ScenarioRecorder.Current;
            return scenario is null || ReferenceEquals(published.Owner, scenario)
                ? published.Clock
                : TimeProvider.System;
        }
    }

    /// <summary>Install <paramref name="provider"/> as this flow's clock, and publish it to the host.</summary>
    public static void Set(TimeProvider provider)
    {
        _current.Value = provider;
        publish(provider);
    }

    /// <summary>
    /// Clear this flow's clock, and withdraw it from the host if it is the one published there.
    /// </summary>
    public static void Reset()
    {
        var own = _current.Value;
        _current.Value = null;
        if (own is not null) withdraw(published => ReferenceEquals(published.Clock, own));
    }

    /// <summary>
    /// Return the current clock as a <see cref="ControllableTimeProvider"/>, installing a fresh
    /// one frozen at the current instant if the ambient clock is not already controllable. Either
    /// way the clock is published to the host, since a caller asks for it to control time.
    /// </summary>
    public static ControllableTimeProvider Controllable()
    {
        if (_current.Value is ControllableTimeProvider controllable)
        {
            publish(controllable);
            return controllable;
        }

        var fresh = new ControllableTimeProvider(Current.GetUtcNow());
        Set(fresh);
        return fresh;
    }

    /// <summary>
    /// Install a fresh controllable clock frozen at the real current instant. Called per
    /// scenario by the runner so time-travel never leaks between scenarios.
    /// </summary>
    public static ControllableTimeProvider ResetToControllable()
    {
        var fresh = new ControllableTimeProvider(TimeProvider.System.GetUtcNow());
        Set(fresh);
        return fresh;
    }

    /// <summary>The scenario closed: a clock it published stops being the host's.</summary>
    internal static void ScenarioClosed(ScenarioRecorder.Recording recording)
        => withdraw(published => ReferenceEquals(published.Owner, recording));

    private static void publish(TimeProvider clock)
    {
        var owner = ScenarioRecorder.Current;
        var published = Volatile.Read(ref _published);
        if (published is not null && ReferenceEquals(published.Clock, clock) && ReferenceEquals(published.Owner, owner))
            return;

        Volatile.Write(ref _published, new Published(clock, owner));
    }

    // Only ever removes the published clock it matched: one published since by another flow stays
    private static void withdraw(Func<Published, bool> matches)
    {
        var published = Volatile.Read(ref _published);
        while (published is not null && matches(published))
        {
            var seen = Interlocked.CompareExchange(ref _published, null, published);
            if (ReferenceEquals(seen, published)) return;
            published = seen;
        }
    }
}
