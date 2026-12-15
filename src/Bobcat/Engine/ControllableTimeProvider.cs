namespace Bobcat.Engine;

/// <summary>
/// A <see cref="TimeProvider"/> whose "now" is set explicitly and frozen until changed —
/// for deterministic time in specs. Successor to Storyteller's hand-rolled ISystemTime.
/// </summary>
/// <remarks>
/// The instant is held as UTC ticks and read and written atomically: since bobcat#938 the host's
/// threads read the clock a specification moves, and a <see cref="DateTimeOffset"/> field could be
/// read torn halfway through a write.
/// </remarks>
public sealed class ControllableTimeProvider : TimeProvider
{
    private long _utcTicks;

    public ControllableTimeProvider(DateTimeOffset start) => _utcTicks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Volatile.Read(ref _utcTicks), TimeSpan.Zero);

    /// <summary>Freeze the clock at a new instant.</summary>
    public void SetUtcNow(DateTimeOffset value) => Volatile.Write(ref _utcTicks, value.UtcTicks);

    /// <summary>Move the frozen clock forward (or back) by a span.</summary>
    public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
}

/// <summary>
/// A <see cref="TimeProvider"/> that always delegates to <see cref="BobcatClock.Shared"/>.
/// Registered into a system-under-test's DI by <c>ShareClock()</c> so the app and the spec
/// agree on time even as the spec advances the clock between steps — on the spec's own flow, and
/// on the host's threads that never see it (a TestServer request, a Wolverine local queue, a
/// background service), bobcat#938.
/// </summary>
public sealed class AmbientClockTimeProvider : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => BobcatClock.Shared.GetUtcNow();
}
