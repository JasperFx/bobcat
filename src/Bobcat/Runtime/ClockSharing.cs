using Bobcat.Engine;
using Microsoft.Extensions.DependencyInjection;

namespace Bobcat.Runtime;

/// <summary>
/// Opt-in host-clock unification. Registers a <see cref="TimeProvider"/> in the system
/// under test's DI that delegates to <see cref="BobcatClock.Shared"/>, so the app and
/// the spec agree on time even as the spec freezes/advances the clock between steps.
/// Off by default — call this on the SUT's service registration to enable it.
/// </summary>
/// <remarks>
/// Since bobcat#938 the clock reaches the host's own threads too: a request Alba's TestServer
/// runs, a handler on a Wolverine local queue, a background service. None of them runs on the
/// specification's execution context, so they read the clock the running specification took
/// control of (<c>GivenTheDateIs</c>, <see cref="BobcatClock.Controllable"/>) rather than the
/// specification's <c>AsyncLocal</c>. See <see cref="BobcatClock.Shared"/> for which clock that
/// is when specifications run in parallel.
/// </remarks>
public static class ClockSharing
{
    public static IServiceCollection ShareClock(this IServiceCollection services)
    {
        services.AddSingleton<TimeProvider, AmbientClockTimeProvider>();
        return services;
    }
}
