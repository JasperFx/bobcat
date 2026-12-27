using Bobcat.Runtime;
using Microsoft.Extensions.Logging;

namespace Bobcat.Engine;

/// <summary>One line the application logged through <see cref="ILogger"/> (bobcat#551).</summary>
internal sealed record AppLogLine(DateTimeOffset At, LogLevel Level, string Category, string Message, Exception? Exception)
{
    private const int MaxLength = 2000;
    private const int MaxExceptionLines = 20;

    /// <summary><c>fail Shop.Orders: message</c>, and the exception with its stack below it.</summary>
    internal string ToLogText()
    {
        var line = $"{Word} {Category}: {clip(Message)}";
        if (Exception is null) return line;

        var trace = Exception.ToString().Split('\n').Select(x => x.TrimEnd('\r')).ToList();
        var kept = trace.Take(MaxExceptionLines).Select(clip).ToList();
        if (trace.Count > MaxExceptionLines) kept.Add(StepLog.MoreLine(trace.Count - MaxExceptionLines));
        return line + "\n" + string.Join("\n", kept);
    }

    /// <summary>The message for a table cell: on one line, with each exception's message and where the innermost was thrown.</summary>
    internal string ToCellText()
    {
        var text = Message;
        for (var e = Exception; e is not null; e = e.InnerException)
        {
            text += $" ---> {e.GetType().Name}: {e.Message}";
            if (e.InnerException is null && e.StackTrace is { } stack) text += " " + stack.Split('\n')[0].Trim();
        }

        return clip(string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
    }

    /// <summary>The words ASP.NET Core's console prints, so the two read alike.</summary>
    internal string Word => Level switch
    {
        LogLevel.Trace => "trce",
        LogLevel.Debug => "dbug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "fail",
        _ => "crit"
    };

    private static string clip(string text) => text.Length <= MaxLength ? text : text[..MaxLength] + "…";
}

/// <summary>Places a line on the specification it can be traced to, or on none.</summary>
internal static class AppLogs
{
    internal static void Write(AppLogLine line)
    {
        if (SpecTrace.Caller() is { } recording)
        {
            recording.WriteAppLog(line);
            return;
        }

        var open = SpecTrace.Open;
        if (open.Count == 1) open[0].UntracedLogs.Add(line);
        else foreach (var each in open) each.UntracedLogs.CountUnplaced();
    }
}

/// <summary>
/// The application's log lines that hang on no step, as a scenario report: a report is what every surface
/// already shows for something that belongs to the whole specification.
/// </summary>
/// <remarks>Capped at <see cref="MaxRows"/>, keeping the most severe. Locked, because an application logs from any thread.</remarks>
internal abstract class AppLogReport(DateTimeOffset startedAt) : IScenarioReport
{
    internal const int MaxRows = StepLog.MaxLines;

    private readonly CappedLines<AppLogLine> _lines = new(MaxRows);

    public abstract string Title { get; }

    public virtual string? ShortTitle => null;

    public ReportVisibility Visibility => ReportVisibility.OnFailure;

    public IReadOnlyList<string> Columns => ["At", "Level", "Category", "Message"];

    public int SuppressedRows
    {
        get
        {
            lock (_lines) return _lines.Suppressed;
        }
    }

    internal void Add(AppLogLine line)
    {
        lock (_lines) _lines.Add(line, (int)line.Level);
    }

    public virtual IReadOnlyList<CellResult> Cells
    {
        get
        {
            List<AppLogLine> lines;
            lock (_lines) lines = _lines.Items.ToList();

            // Milliseconds into the specification, which is how its steps are timed
            return lines
                .SelectMany((x, row) => Row(row,
                    $"+{Math.Max(0, (long)(x.At - startedAt).TotalMilliseconds)}ms", x.Word, x.Category, x.ToCellText()))
                .ToList();
        }
    }

    protected IEnumerable<CellResult> Row(int row, params string[] values)
        => values.Select((value, i) => new CellResult(Columns[i], ResultStatus.ok, value).WithRowIndex(row));
}

/// <summary>Lines traced to the specification while none of its steps was open.</summary>
internal sealed class TracedAppLogs(DateTimeOffset startedAt) : AppLogReport(startedAt)
{
    public override string Title => "Application log, outside any step";
}

/// <summary>
/// Lines nothing ties to the specification except that it was the only one open. The title says no more
/// than that: one can be a late line from the specification before.
/// </summary>
internal sealed class UntracedAppLogs(DateTimeOffset startedAt) : AppLogReport(startedAt)
{
    private int _unplaced;

    public override string Title => "Application log while this specification ran (not traced to it)";

    internal void CountUnplaced() => Interlocked.Increment(ref _unplaced);

    public override IReadOnlyList<CellResult> Cells
    {
        get
        {
            var cells = base.Cells;
            var unplaced = Volatile.Read(ref _unplaced);
            if (unplaced == 0) return cells;

            var row = cells.Count == 0 ? 0 : cells.Max(x => x.RowIndex) + 1;
            return
            [
                .. cells,
                .. Row(row, "", "", "Bobcat",
                    $"{unplaced} more line(s) were logged while other specifications were open too, and could be from any of "
                    + $"them, so they are not shown. {DiagnosticLinks.LogCapture}")
            ];
        }
    }
}

/// <summary>A list that stops growing, dropping the least severe line first and counting what it dropped.</summary>
internal sealed class CappedLines<T>(int max)
{
    private readonly List<(T Item, int Severity)> _items = new();

    internal IEnumerable<T> Items => _items.Select(x => x.Item);

    internal int Suppressed { get; private set; }

    internal void Add(T item, int severity)
    {
        if (_items.Count < max)
        {
            _items.Add((item, severity));
            return;
        }

        Suppressed++;

        var at = 0;
        for (var i = 1; i < _items.Count; i++)
        {
            if (_items[i].Severity < _items[at].Severity) at = i;
        }

        if (_items[at].Severity >= severity) return;

        _items.RemoveAt(at);
        _items.Add((item, severity));
    }
}
