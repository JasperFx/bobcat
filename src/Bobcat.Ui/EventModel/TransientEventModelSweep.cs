using Bobcat.Ui.Contracts;

namespace Bobcat.Ui.EventModel;

/// <summary>
/// Forgets the Event Model halves test suites push from scratch folders (bobcat#907): a half whose
/// push named a checkout under the system temp folder is dropped once it is older than
/// <c>Monitor:TransientModelMinutes</c> or <c>BOBCAT_MONITOR_TRANSIENT_MODEL_MINUTES</c> (an hour by
/// default; zero keeps them). Each model it changes
/// is pushed to the page as an <see cref="EventModelChanged"/>, so the canvas follows without a refresh.
/// </summary>
public class TransientEventModelSweep : BackgroundService
{
    private static readonly TimeSpan period = TimeSpan.FromMinutes(1);

    private readonly EventModelStore _store;
    private readonly SignalRBatchAccumulator _accumulator;
    private readonly ILogger<TransientEventModelSweep> _logger;

    public TransientEventModelSweep(
        EventModelStore store, SignalRBatchAccumulator accumulator, IConfiguration configuration,
        ILogger<TransientEventModelSweep> logger)
    {
        _store = store;
        _accumulator = accumulator;
        _logger = logger;
        Lifetime = LifetimeFrom(configuration.GetValue<double?>("Monitor:TransientModelMinutes"),
            Environment.GetEnvironmentVariable(LifetimeVariable));
    }

    /// <summary><c>BOBCAT_MONITOR_TRANSIENT_MODEL_MINUTES</c>: the lifetime, when the configuration key is not set.</summary>
    public const string LifetimeVariable = "BOBCAT_MONITOR_TRANSIENT_MODEL_MINUTES";

    /// <summary>The configuration key wins, then the variable, then <see cref="EventModelStore.DefaultTransientLifetime"/>.</summary>
    public static TimeSpan LifetimeFrom(double? configuredMinutes, string? variable)
        => configuredMinutes is { } minutes ? TimeSpan.FromMinutes(minutes)
            : double.TryParse(variable, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fromVariable)
                ? TimeSpan.FromMinutes(fromVariable)
                : EventModelStore.DefaultTransientLifetime;

    /// <summary>How old a transient half may get; zero or less keeps every one.</summary>
    public TimeSpan Lifetime { get; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Lifetime <= TimeSpan.Zero) return;

        using var timer = new PeriodicTimer(period);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                SweepOnce();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Transient Event Model sweep failed");
            }
        }
    }

    /// <summary>One sweep, as the timer runs it: public so a test can drive it without the clock.</summary>
    public void SweepOnce()
    {
        foreach (var model in _store.SweepTransient(Lifetime))
        {
            _logger.LogInformation(
                "Event Model {Model}: forgot halves pushed from the system temp folder more than {Lifetime} ago", model, Lifetime);
            _accumulator.Notify(new EventModelChanged(model));
        }
    }
}
