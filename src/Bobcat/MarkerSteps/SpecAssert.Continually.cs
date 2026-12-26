using System.Diagnostics;
using Bobcat.Engine;
using Bobcat.Engine.Verification;
using Bobcat.Runtime;

namespace Bobcat;

/// <summary>
/// The checks that something STAYS true for a window of time, or that nothing happens during it
/// (bobcat#986): the counterpart to <c>EventuallyAsync</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Asked throughout, not once at the end.</b> The check runs at once, then every interval, then
/// once more when the window closes. The first violation ends it, so a value that went wrong and
/// came back is still caught, as long as a check fell while it was wrong.
/// </para>
/// <para>
/// <b>The window has no default</b>, because every passing run waits all of it: how long is long
/// enough is the author's call and part of the claim.
/// </para>
/// <para>
/// <b>An exception is a violation</b>, where <c>EventuallyAsync</c> reads one as "not ready yet".
/// Cancellation, <see cref="SpecCriticalException"/> and <see cref="SpecCatastrophicException"/>
/// pass straight through, as they do there.
/// </para>
/// </remarks>
public static partial class SpecAssert
{
    /// <summary>How often a watch asks when no interval is given.</summary>
    public static readonly TimeSpan DefaultContinuallyInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>The name of the cell a watched condition or action records.</summary>
    public const string ContinuallyCell = "continually";

    /// <summary>
    /// Check that <paramref name="actual"/> matches <paramref name="expected"/> for the whole of
    /// <paramref name="window"/>, and record one cell: the last value seen, or the first that disagreed.
    /// </summary>
    /// <param name="name">The cell's name, as for <see cref="Check{T}(string,T,T,CheckOptions?,int)"/>.</param>
    /// <param name="actual">Reads the current value. A throw is a violation.</param>
    /// <param name="expected">The value it should keep.</param>
    /// <param name="window">How long it has to hold. A passing check takes this long.</param>
    /// <param name="interval">How long to wait between asks. Defaults to <see cref="DefaultContinuallyInterval"/>.</param>
    /// <param name="options">The comparison options, a tolerance among them.</param>
    /// <param name="rowIndex">The table row this cell belongs to, or <c>-1</c> for the step's own.</param>
    /// <param name="cancellation">Stops the watch. Never recorded as a verdict.</param>
    /// <returns>Whether the value held for the whole window.</returns>
    public static Task<bool> ContinuallyAsync<T>(string name, Func<T> actual, T expected,
        TimeSpan window, TimeSpan? interval = null, CheckOptions? options = null,
        int rowIndex = -1, CancellationToken cancellation = default)
        => ContinuallyAsync(name, () => Task.FromResult(actual()), expected, window, interval, options,
            rowIndex, cancellation);

    /// <summary>
    /// The asynchronous form of <see cref="ContinuallyAsync{T}(string,Func{T},T,TimeSpan,TimeSpan?,CheckOptions?,int,CancellationToken)"/>,
    /// for a value that has to be fetched -- a document load, a query, an HTTP call.
    /// </summary>
    public static async Task<bool> ContinuallyAsync<T>(string name, Func<Task<T>> actual, T expected,
        TimeSpan window, TimeSpan? interval = null, CheckOptions? options = null,
        int rowIndex = -1, CancellationToken cancellation = default)
    {
        var expectedText = CheckFormat.Of(expected);

        var outcome = await watch(async () =>
        {
            var cell = CellCheck.For(name, await actual(), expectedText, options, rowIndex);
            return (isGood(cell), cell);
        }, window, interval, cancellation);

        // No cell means the read threw: there is no actual value to show, only the note.
        var last = outcome.Cell ?? new CellResult(name, ResultStatus.failed)
        {
            Expected = expectedText,
            RowIndex = rowIndex
        };

        return record(last.WithNote(outcome.Note));
    }

    /// <summary>Check that <paramref name="condition"/> answers true for the whole of <paramref name="window"/>.</summary>
    /// <param name="because">Context for the failure, shown ahead of the violation note.</param>
    public static Task<bool> ContinuallyAsync(Func<bool> condition, TimeSpan window,
        TimeSpan? interval = null, string? because = null, CancellationToken cancellation = default)
        => ContinuallyAsync(() => Task.FromResult(condition()), window, interval, because, cancellation);

    /// <summary>The asynchronous form of <see cref="ContinuallyAsync(Func{bool},TimeSpan,TimeSpan?,string?,CancellationToken)"/>.</summary>
    public static async Task<bool> ContinuallyAsync(Func<Task<bool>> condition, TimeSpan window,
        TimeSpan? interval = null, string? because = null, CancellationToken cancellation = default)
    {
        var outcome = await watch(async () => (await condition(), null), window, interval, cancellation);
        return record(watchedCell(outcome, because));
    }

    /// <summary>
    /// Run <paramref name="action"/> throughout <paramref name="window"/>, checking that it never throws.
    /// </summary>
    public static Task<bool> ContinuallyAsync(Action action, TimeSpan window,
        TimeSpan? interval = null, string? because = null, CancellationToken cancellation = default)
        => ContinuallyAsync(() =>
        {
            action();
            return Task.CompletedTask;
        }, window, interval, because, cancellation);

    /// <summary>The asynchronous form of <see cref="ContinuallyAsync(Action,TimeSpan,TimeSpan?,string?,CancellationToken)"/>.</summary>
    public static async Task<bool> ContinuallyAsync(Func<Task> action, TimeSpan window,
        TimeSpan? interval = null, string? because = null, CancellationToken cancellation = default)
    {
        var outcome = await watch(async () =>
        {
            await action();
            return (true, null);
        }, window, interval, cancellation);

        return record(watchedCell(outcome, because));
    }

    private readonly record struct WatchOutcome(bool Held, CellResult? Cell, string Note);

    private static CellResult watchedCell(WatchOutcome outcome, string? because)
        => new(ContinuallyCell, outcome.Held ? ResultStatus.success : ResultStatus.failed)
        {
            Note = outcome.Held || string.IsNullOrEmpty(because) ? outcome.Note : $"{because}; {outcome.Note}"
        };

    /// <summary>
    /// The loop itself: check at once, then every <paramref name="interval"/>, ending on a check that
    /// STARTS once the window is over, so the end of the window is always looked at. Records nothing;
    /// the caller records the one cell.
    /// </summary>
    private static async Task<WatchOutcome> watch(Func<Task<(bool Good, CellResult? Cell)>> check,
        TimeSpan window, TimeSpan? interval, CancellationToken cancellation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        var every = interval ?? DefaultContinuallyInterval;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(every, TimeSpan.Zero, nameof(interval));

        var windowMs = (long)window.TotalMilliseconds;
        var clock = Stopwatch.StartNew();
        var checks = 0;

        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var startedAt = clock.Elapsed;
            checks++;

            try
            {
                var (good, cell) = await check();
                if (!good) return new WatchOutcome(false, cell, violated());
                if (startedAt >= window) return new WatchOutcome(true, cell, $"held for {windowMs}ms ({checks} checks)");
            }
            catch (Exception e) when (DecisionTableComparer.IsRowFailure(e))
            {
                return new WatchOutcome(false, null, $"{violated()}; threw {e.GetType().Name}: {e.Message}");
            }

            var remaining = window - clock.Elapsed;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining < every ? remaining : every, cancellation);
        }

        string violated() => $"violated after {clock.ElapsedMilliseconds}ms of {windowMs}ms (check {checks})";
    }
}
