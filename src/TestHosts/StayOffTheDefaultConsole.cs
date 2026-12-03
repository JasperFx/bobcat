using System.Runtime.CompilerServices;

namespace Bobcat.TestHosts;

/// <summary>
/// Compiled into every test suite and spec host in this repository (src/Directory.Build.props), so
/// none of them publishes to the developer's own console on the default port (bobcat#907).
/// </summary>
/// <remarks>
/// <para>
/// A suite with an Event Model — <c>Bobcat.Ui.Tests</c>' wallets, a sample spec project a test runs in
/// a scratch folder — publishes its half, and every run bracket its run, to whatever answers on
/// <c>localhost:5525</c>. On a development box that is a real console, where sample models piled up
/// beside real ones until someone removed them by hand. CI sets <c>BOBCAT_MONITOR=0</c> for the whole
/// job; this is the same for a local run, and every child process a test launches inherits it.
/// </para>
/// <para>
/// One exception, which is how a test that WANTS a process to publish gives it a console of its own:
/// when <c>BOBCAT_MONITOR_URL</c> names only consoles other than the default port, nothing changes.
/// Those are the test-owned hosts (<c>FakeMonitorHost</c>, an in-process console) a parent hands a
/// child, always on a port the OS assigned. A list that includes the default port, or no list at all,
/// switches the probe off — even under <c>BOBCAT_MONITOR=1</c>, which a shell may export for its own
/// specs.
/// </para>
/// </remarks>
internal static class StayOffTheDefaultConsole
{
    private const int defaultConsolePort = 5525;

    [ModuleInitializer]
    internal static void Apply()
    {
        if (NamesOnlyOtherConsoles(Environment.GetEnvironmentVariable("BOBCAT_MONITOR_URL"))) return;
        Environment.SetEnvironmentVariable("BOBCAT_MONITOR", "0");
    }

    /// <summary>True when <paramref name="urls"/> names at least one console and none on the default port.</summary>
    internal static bool NamesOnlyOtherConsoles(string? urls)
    {
        if (string.IsNullOrWhiteSpace(urls)) return false;

        var entries = urls.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length == 0) return false;

        return entries.All(entry => Uri.TryCreate(entry, UriKind.Absolute, out var uri) && uri.Port != defaultConsolePort);
    }
}
