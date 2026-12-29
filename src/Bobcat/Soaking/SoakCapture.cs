using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bobcat;

/// <summary>
/// Captures evidence between the attempts of a soak (bobcat#1029): called after an attempt of a soaked
/// test failed and before that test's next attempt, while whatever the failure left behind is still
/// there to look at — the rows in a store, a queue's depth, a file the system wrote.
/// </summary>
/// <remarks>
/// <para>
/// Store-agnostic by design: a capture writes text, bytes or files through the
/// <see cref="SoakCaptureContext"/> it is handed, and Bobcat knows nothing about where they came from.
/// Register one in the spec suite with <see cref="SoakCaptures.Register(ISoakCapture)"/> (where the
/// store lives), or on a <c>Bobcat.Supervisor.Soak</c> from a C# host.
/// </para>
/// <para>
/// A capture that throws or runs past its timeout is recorded on the attempt, and never fails the soak
/// or the test. Its output is capped (<see cref="SoakCaptureLimits"/>): a file over the cap is kept as
/// a line saying it was omitted, never truncated.
/// </para>
/// </remarks>
public interface ISoakCapture
{
    Task Capture(SoakCaptureContext context, CancellationToken cancellation);
}

/// <summary>How much one capture may write. The defaults: 1 MiB a file, 4 MiB and 20 files in all.</summary>
public sealed record SoakCaptureLimits
{
    public static readonly SoakCaptureLimits Default = new();

    public long MaxBytesPerFile { get; init; } = 1024 * 1024;
    public long MaxBytes { get; init; } = 4 * 1024 * 1024;
    public int MaxFiles { get; init; } = 20;
}

/// <summary>One file a capture wrote, or asked to write and was refused.</summary>
/// <param name="Name">The file's name in the capture's directory.</param>
/// <param name="Bytes">Its size, or the size it would have been.</param>
/// <param name="Omitted">Why it was not written (over a cap, unreadable); null when it was.</param>
public sealed record SoakCaptureFile(string Name, long Bytes, string? Omitted = null);

/// <summary>
/// What one capture of one failed attempt wrote, as <c>capture.json</c> in its directory says it.
/// </summary>
/// <param name="Source"><c>host</c> for a capture registered on the soak, <c>suite</c> for one the spec suite registered.</param>
/// <param name="Test">The test, by display name on the host and by specification identity in the suite.</param>
/// <param name="Identity">The specification identity, when one is known.</param>
/// <param name="Repetition">The repetition that failed, counted from 1; null when the capture did not know it.</param>
/// <param name="Failure">The failure the capture followed.</param>
/// <param name="Files">What it wrote, in order.</param>
/// <param name="Error">Why the capture did not finish: what it threw, or that it ran out of time. Null when it did.</param>
public sealed record SoakCaptureRecord(
    string Source,
    string Test,
    string? Identity,
    int? Repetition,
    string? Failure,
    IReadOnlyList<SoakCaptureFile> Files,
    string? Error);

/// <summary>
/// What a capture is told about the attempt that failed, and where it writes. Every write is checked
/// against <see cref="SoakCaptureLimits"/>; nothing a capture writes after it returned or timed out is kept.
/// </summary>
public sealed class SoakCaptureContext
{
    private readonly object _gate = new();
    private readonly List<SoakCaptureFile> _files = [];
    private readonly SoakCaptureLimits _limits;
    private long _written;
    private bool _sealed;

    public SoakCaptureContext(string directory, string test, string? identity, int? repetition, int? lane,
        string? failure, SoakCaptureLimits? limits = null)
    {
        Directory = directory;
        Test = test;
        Identity = identity;
        Repetition = repetition;
        Lane = lane;
        Failure = failure;
        _limits = limits ?? SoakCaptureLimits.Default;
    }

    /// <summary>Where this capture's files go. Created on the first write.</summary>
    public string Directory { get; }

    /// <summary>The test whose attempt failed: its display name on the host, its identity in the suite.</summary>
    public string Test { get; }

    /// <summary>The specification identity, when one is known.</summary>
    public string? Identity { get; }

    /// <summary>The repetition that failed, counted from 1; null in the suite, which does not know it.</summary>
    public int? Repetition { get; }

    /// <summary>The soak lane the attempt ran in; null in the suite.</summary>
    public int? Lane { get; }

    /// <summary>The failure, as the framework described it.</summary>
    public string? Failure { get; }

    /// <summary>What has been written so far, and what was refused.</summary>
    public IReadOnlyList<SoakCaptureFile> Files
    {
        get
        {
            lock (_gate) return [.. _files];
        }
    }

    public void AddText(string name, string text) => AddBytes(name, Encoding.UTF8.GetBytes(text));

    public void AddBytes(string name, byte[] bytes)
    {
        var file = safeName(name);
        lock (_gate)
        {
            if (refused(file, bytes.LongLength)) return;

            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllBytes(Path.Combine(Directory, file), bytes);
            kept(file, bytes.LongLength);
        }
    }

    /// <summary>Copy a file the capture found or wrote elsewhere.</summary>
    public void AddFile(string name, string path)
    {
        var file = safeName(name);
        long size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            lock (_gate) _files.Add(new SoakCaptureFile(file, 0, $"could not be read: {e.Message}"));
            return;
        }

        lock (_gate)
        {
            if (refused(file, size)) return;

            System.IO.Directory.CreateDirectory(Directory);
            File.Copy(path, Path.Combine(Directory, file), overwrite: true);
            kept(file, size);
        }
    }

    internal void Seal()
    {
        lock (_gate) _sealed = true;
    }

    private bool refused(string file, long size)
    {
        // A runaway capture still writing after its timeout is ignored rather than recorded file by file
        if (_sealed) return true;

        string? reason = null;
        if (_files.Count(f => f.Omitted is null) >= _limits.MaxFiles) reason = $"over the {_limits.MaxFiles}-file cap";
        else if (size > _limits.MaxBytesPerFile) reason = $"{SpecAttachment.Describe(size)} is over the {SpecAttachment.Describe(_limits.MaxBytesPerFile)} cap for a file";
        else if (_written + size > _limits.MaxBytes) reason = $"would take the capture over its {SpecAttachment.Describe(_limits.MaxBytes)} cap";

        if (reason is null) return false;

        _files.Add(new SoakCaptureFile(file, size, $"omitted: {reason}"));
        return true;
    }

    private void kept(string file, long size)
    {
        _written += size;
        _files.RemoveAll(f => f.Name == file);
        _files.Add(new SoakCaptureFile(file, size));
    }

    private static string safeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(Path.GetFileName(name).Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (cleaned is "" or "." or "..") cleaned = "capture.txt";
        return cleaned == SoakCaptures.RecordFile ? "_" + cleaned : cleaned;
    }
}

/// <summary>
/// The soak captures a spec suite registers (bobcat#1029), and the one way any capture is run: bounded,
/// guarded, and written down in <c>capture.json</c> beside its files.
/// </summary>
/// <remarks>
/// A suite's captures run only inside a soak: <c>bobcat soak</c> (or a <c>Soak</c> with a
/// <c>CaptureDirectory</c>) names a directory in <see cref="DirectoryVariable"/>, and a scenario that
/// fails there is captured as it closes, so before the soak can start that test's next attempt. Anywhere
/// else, registering one does nothing.
/// </remarks>
public static class SoakCaptures
{
    /// <summary>The directory a soak hands each worker for the suite's captures; unset outside a soak.</summary>
    public const string DirectoryVariable = "BOBCAT_SOAK_CAPTURE";

    /// <summary>The file in every capture's directory that says what it wrote.</summary>
    public const string RecordFile = "capture.json";

    private static readonly object gate = new();
    private static readonly List<ISoakCapture> registered = [];
    private static bool subscribed;
    private static int sequence;

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>How long a capture may run before it is abandoned and the attempt says so. 30 seconds.</summary>
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The caps on what a suite's capture writes.</summary>
    public static SoakCaptureLimits Limits { get; set; } = SoakCaptureLimits.Default;

    /// <summary>Register a capture for this suite's failed soak attempts. Registering the same one twice runs it once.</summary>
    public static void Register(ISoakCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        lock (gate)
        {
            if (!registered.Contains(capture)) registered.Add(capture);
            if (subscribed) return;

            subscribed = true;
            ScenarioRecorder.ScenarioCompleted += onScenarioCompleted;
        }
    }

    /// <summary>Register a capture written as a delegate.</summary>
    public static ISoakCapture Register(Func<SoakCaptureContext, CancellationToken, Task> capture)
    {
        var wrapped = Of(capture);
        Register(wrapped);
        return wrapped;
    }

    /// <summary>A capture written as a delegate.</summary>
    public static ISoakCapture Of(Func<SoakCaptureContext, CancellationToken, Task> capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        return new DelegateCapture(capture);
    }

    /// <summary>Unregister one; mostly for tests.</summary>
    public static void Unregister(ISoakCapture capture)
    {
        lock (gate) registered.Remove(capture);
    }

    /// <summary>
    /// Run <paramref name="captures"/> into one directory, one after the other, within
    /// <paramref name="timeout"/> in all, and write <c>capture.json</c>. Never throws: whatever went wrong
    /// is the record's <see cref="SoakCaptureRecord.Error"/>.
    /// </summary>
    public static async Task<SoakCaptureRecord> Run(IReadOnlyList<ISoakCapture> captures, SoakCaptureContext context,
        string source, TimeSpan timeout)
    {
        string? error = null;
        using var cancel = new CancellationTokenSource(timeout);

        foreach (var capture in captures)
        {
            // Off the caller's thread, so a capture blocking synchronously cannot hold it past the deadline
            var running = Task.Run(() => capture.Capture(context, cancel.Token), CancellationToken.None);
            var finished = await Task.WhenAny(running, Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancel.Token));

            if (finished != running)
            {
                error = $"the capture ran past its {timeout.TotalSeconds:0.#}s timeout";
                _ = running.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                break;
            }

            if (running.Exception?.GetBaseException() is { } thrown)
            {
                error = $"the capture threw {thrown.GetType().Name}: {thrown.Message}";
                break;
            }
        }

        context.Seal();

        var record = new SoakCaptureRecord(source, context.Test, context.Identity, context.Repetition, context.Failure,
            context.Files, error);

        try
        {
            Directory.CreateDirectory(context.Directory);
            await File.WriteAllTextAsync(Path.Combine(context.Directory, RecordFile), JsonSerializer.Serialize(record, json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            record = record with { Error = (record.Error is null ? "" : record.Error + "; ") + $"capture.json could not be written: {e.Message}" };
        }

        return record;
    }

    /// <summary>The capture in <paramref name="directory"/>, from its <c>capture.json</c>; null when it has none or it cannot be read.</summary>
    public static SoakCaptureRecord? Read(string directory)
    {
        try
        {
            var path = Path.Combine(directory, RecordFile);
            return File.Exists(path) ? JsonSerializer.Deserialize<SoakCaptureRecord>(File.ReadAllText(path), json) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static void Reset()
    {
        lock (gate)
        {
            registered.Clear();
            if (subscribed) ScenarioRecorder.ScenarioCompleted -= onScenarioCompleted;
            subscribed = false;
        }
    }

    private static void onScenarioCompleted(ScenarioRecorder.Recording recording)
    {
        try
        {
            if (Environment.GetEnvironmentVariable(DirectoryVariable) is not { Length: > 0 } root) return;

            var failure = recording.FailureDescription ?? recording.Failure?.Message ?? recording.GatheredFailures();
            if (failure is null) return;

            ISoakCapture[] captures;
            lock (gate) captures = [.. registered];
            if (captures.Length == 0) return;

            // The process id keeps two processes in one lane (a fresh soak) from naming the same directory
            var name = $"{Environment.ProcessId}-{Interlocked.Increment(ref sequence):0000}";
            var context = new SoakCaptureContext(Path.Combine(root, name), recording.Uid, recording.Uid, null, null, failure, Limits);

            // Synchronously, so the attempt is not over until its capture is: the next attempt starts after this one
            Task.Run(() => Run(captures, context, "suite", Timeout)).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            // A capture must never fail the test it followed
            try { Console.Error.WriteLine($"bobcat: a soak capture could not be run: {e.Message}"); }
            catch { /* nowhere left to say it */ }
        }
    }

    private sealed class DelegateCapture(Func<SoakCaptureContext, CancellationToken, Task> capture) : ISoakCapture
    {
        public Task Capture(SoakCaptureContext context, CancellationToken cancellation) => capture(context, cancellation);
    }
}
