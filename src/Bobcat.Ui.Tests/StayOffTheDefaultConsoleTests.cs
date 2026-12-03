using Bobcat.TestHosts;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#907: this suite has an Event Model (the wallets), and before the guard every local run pushed
/// it, as "Wallets from Bobcat-Ui-Tests", to whatever console the developer had on the default port.
/// Every test suite and spec host in the repository compiles <see cref="StayOffTheDefaultConsole"/>.
/// </summary>
public class StayOffTheDefaultConsoleTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" , ", false)]
    [InlineData("http://localhost:5525", false)]
    [InlineData("http://localhost:5525/", false)]
    [InlineData("http://127.0.0.1:61234,http://localhost:5525", false)]
    [InlineData("not a url", false)]
    // A console a test stood up for its child, on a port the OS assigned: left alone.
    [InlineData("http://127.0.0.1:61234", true)]
    [InlineData("http://127.0.0.1:61234; http://127.0.0.1:61235", true)]
    public void only_a_list_naming_no_default_console_keeps_the_probe(string? urls, bool keeps)
    {
        StayOffTheDefaultConsole.NamesOnlyOtherConsoles(urls).ShouldBe(keeps);
    }

    [Fact]
    public void this_suite_runs_with_the_probe_off_unless_it_was_handed_a_console_of_its_own()
    {
        var urls = Environment.GetEnvironmentVariable("BOBCAT_MONITOR_URL");
        if (StayOffTheDefaultConsole.NamesOnlyOtherConsoles(urls)) return;

        Environment.GetEnvironmentVariable("BOBCAT_MONITOR").ShouldBe("0");
    }
}
