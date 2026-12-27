using System.Diagnostics;

namespace Bobcat;

/// <summary>
/// Which scenarios are open in this process, and the trace each runs in (bobcat#551): how a log line
/// written on a thread the scenario's <c>AsyncLocal</c> never reached is still matched to it.
/// </summary>
internal static class SpecTrace
{
    private static readonly List<ScenarioRecorder.Recording> _open = new();
    private static volatile bool _armed;
    private static ActivityListener? _listener;

    /// <summary>
    /// From now on every scenario opens a trace. Off until a harness asks, because an application can see
    /// its parent trace.
    /// </summary>
    internal static void Arm()
    {
        lock (_open)
        {
            if (_armed) return;
            _armed = true;

            // A library starts its span only when something listens, and a message handler with no span
            // has no trace to be matched by. Inside a specification's trace only, so nothing else the
            // process does gains a span. Recorded, because a span that is not tells an OpenTelemetry
            // sampler downstream to drop everything under it.
            _listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                    find(options.TraceId) is null
                        ? ActivitySamplingResult.None
                        : ActivitySamplingResult.AllDataAndRecorded
            };
            ActivitySource.AddActivityListener(_listener);
        }
    }

    internal static bool AnyOpen
    {
        get
        {
            lock (_open) return _open.Count > 0;
        }
    }

    internal static IReadOnlyList<ScenarioRecorder.Recording> Open
    {
        get
        {
            lock (_open) return _open.ToArray();
        }
    }

    internal static void Opened(ScenarioRecorder.Recording recording)
    {
        if (_armed) recording.Trace = new Scope();
        lock (_open) _open.Add(recording);
    }

    internal static void Closed(ScenarioRecorder.Recording recording)
    {
        lock (_open) _open.Remove(recording);
        recording.Trace?.Dispose();
    }

    /// <summary>The open scenario the calling code is provably part of, or null.</summary>
    /// <remarks>
    /// The trace first: a background service captures the context of whichever scenario started its host, and
    /// goes on carrying it while it works for the others. A closed scenario is no answer, for the same reason.
    /// </remarks>
    internal static ScenarioRecorder.Recording? Caller()
    {
        if (Activity.Current is { } activity && find(activity.TraceId) is { } traced) return traced;
        if (ScenarioRecorder.Current is not { } current) return null;
        lock (_open) return _open.Contains(current) ? current : null;
    }

    private static ScenarioRecorder.Recording? find(ActivityTraceId trace)
    {
        lock (_open)
        {
            foreach (var recording in _open)
            {
                if (recording.Trace is { } scope && scope.Id == trace) return recording;
            }
        }

        return null;
    }

    /// <summary>
    /// A scenario's own trace. A root rather than a child of whatever was current, because the runner may
    /// have one trace for the whole session and then every specification would share an id.
    /// </summary>
    internal sealed class Scope : IDisposable
    {
        private readonly Activity? _previous = Activity.Current;
        private readonly Activity _activity;

        internal Scope()
        {
            Activity.Current = null;
            _activity = new Activity("bobcat.specification") { ActivityTraceFlags = ActivityTraceFlags.Recorded };
            _activity.SetIdFormat(ActivityIdFormat.W3C);
            _activity.Start();
        }

        internal ActivityTraceId Id => _activity.TraceId;

        public void Dispose()
        {
            var wasCurrent = Activity.Current == _activity;
            _activity.Stop();
            if (wasCurrent) Activity.Current = _previous;
        }
    }
}
