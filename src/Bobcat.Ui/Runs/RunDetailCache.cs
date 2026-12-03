namespace Bobcat.Ui.Runs;

/// <summary>
/// Settled runs' detail folded back from their archives (bobcat#886), bounded and kept briefly so a person paging
/// through one run does not fold it again for every request. It has its own lock and never takes the registry's, so a
/// fold never holds up ingestion. Single-flight per run: concurrent readers of one run share one fold, and different
/// runs fold at the same time. A folded run is never changed again, so a reader walks it without any lock.
/// </summary>
internal sealed class RunDetailCache
{
    private readonly int _maxRuns;
    private readonly int _maxScenarios;
    private readonly TimeSpan _idle;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Slot> _slots = new();
    private int _folds;

    private sealed class Slot
    {
        public required long ArchiveLength { get; init; }
        public required int Scenarios { get; init; }
        public required Lazy<RunProjection> Fold { get; init; }
        public DateTimeOffset LastUsed { get; set; }
    }

    public RunDetailCache(int maxRuns, int maxScenarios, TimeSpan idle, TimeProvider time)
    {
        _maxRuns = maxRuns;
        _maxScenarios = maxScenarios;
        _idle = idle;
        _time = time;
    }

    /// <summary>How many folds have run: the seam a test counts single-flight by.</summary>
    public int Folds => Volatile.Read(ref _folds);

    /// <summary>The runs held now.</summary>
    public IReadOnlyList<Guid> Held
    {
        get
        {
            lock (_lock) return _slots.Keys.ToList();
        }
    }

    /// <summary>
    /// The run folded from its archive as it stands at <paramref name="archiveLength"/>, from the cache when it is
    /// there. <paramref name="scenarios"/> is the run's size from its summary, known before folding, so a run larger
    /// than the whole budget is folded, handed back and not kept.
    /// </summary>
    public RunProjection Get(Guid runId, long archiveLength, int scenarios, Func<RunProjection> fold)
    {
        Slot slot;
        lock (_lock)
        {
            if (!_slots.TryGetValue(runId, out slot!) || slot.ArchiveLength != archiveLength)
            {
                slot = new Slot
                {
                    ArchiveLength = archiveLength,
                    Scenarios = scenarios,
                    Fold = new Lazy<RunProjection>(() =>
                    {
                        Interlocked.Increment(ref _folds);
                        return fold();
                    }, LazyThreadSafetyMode.ExecutionAndPublication)
                };
                _slots[runId] = slot;
            }

            slot.LastUsed = _time.GetUtcNow();
        }

        RunProjection run;
        try
        {
            // Outside the cache's lock too: one run's fold must not hold up a read of another
            run = slot.Fold.Value;
        }
        catch
        {
            // Lazy keeps the exception; the next read should try the archive again
            evictIf(runId, slot);
            throw;
        }

        lock (_lock)
        {
            trim(runId);
        }

        return run;
    }

    /// <summary>Forget a run: it was ejected, aged out, or its archive grew under a late event.</summary>
    public void Evict(Guid runId)
    {
        lock (_lock) _slots.Remove(runId);
    }

    private void evictIf(Guid runId, Slot slot)
    {
        lock (_lock)
        {
            if (_slots.TryGetValue(runId, out var current) && ReferenceEquals(current, slot)) _slots.Remove(runId);
        }
    }

    private void trim(Guid justRead)
    {
        var now = _time.GetUtcNow();
        foreach (var idle in _slots.Where(x => now - x.Value.LastUsed > _idle).Select(x => x.Key).ToList())
        {
            _slots.Remove(idle);
        }

        // One run over the whole budget is read once and not kept
        if (_slots.TryGetValue(justRead, out var read) && (read.Scenarios > _maxScenarios || _maxRuns <= 0))
        {
            _slots.Remove(justRead);
        }

        while (_slots.Count > _maxRuns || _slots.Values.Sum(x => x.Scenarios) > _maxScenarios)
        {
            var oldest = _slots.OrderBy(x => x.Value.LastUsed).First().Key;
            _slots.Remove(oldest);
        }
    }
}

/// <summary>Whether a detail read found the run, and what the reader made of it (bobcat#886).</summary>
public enum RunDetailState
{
    /// <summary>The reader ran over the run's full detail.</summary>
    Read,

    /// <summary>The board has no such run.</summary>
    NotOnBoard,

    /// <summary>The run has settled and its archive is gone (deleted by hand, or the folder moved); its summary still stands.</summary>
    ArchiveMissing,

    /// <summary>The run has settled and its archive could not be read back.</summary>
    ArchiveUnreadable
}

/// <summary>
/// The answer to <see cref="MonitorRunRegistry.ReadDetailAsync{T}"/> (bobcat#886): "the archive is gone" is a different
/// answer from "no such run", so the state says which.
/// </summary>
public sealed record RunDetailRead<T>(RunDetailState State, T? Value)
{
    /// <summary>What went wrong, said for a person or an agent; null when the read succeeded.</summary>
    public string? Problem { get; init; }

    public bool Succeeded => State == RunDetailState.Read;
}
