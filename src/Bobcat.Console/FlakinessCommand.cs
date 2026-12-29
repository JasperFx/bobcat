using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bobcat.Ledger;
using JasperFx.CommandLine;
using Spectre.Console;

namespace Bobcat.Console;

public class FlakinessInput
{
    [Description("The test ledger file: the CI artifact `run --ledger` balances from, which `soak --ledger` also writes to")]
    public string Ledger { get; set; } = "";

    [Description("Print the report as JSON on standard output")]
    public bool JsonFlag { get; set; }
}

/// <summary>
/// <c>bobcat flakiness</c> (bobcat#984): each test's retry history in a test ledger beside its newest soak,
/// so a test retried on CI can be read against how often a soak measured it failing.
/// </summary>
[Description("Show each test's retry history in a test ledger beside its latest soak", Name = "flakiness")]
public class FlakinessCommand : JasperFxCommand<FlakinessInput>
{
    public FlakinessCommand()
    {
        Usage("Read this test ledger file").Arguments(x => x.Ledger);
    }

    public override bool Execute(FlakinessInput input)
    {
        if (!File.Exists(input.Ledger))
        {
            System.Console.Error.WriteLine($"No ledger at {input.Ledger}. `bobcat soak --ledger <file>` writes one, as does a supervisor host's SupervisorLedger.");
            return false;
        }

        TestLedger ledger;
        try
        {
            ledger = TestLedger.Load(input.Ledger);
        }
        catch (Exception e) when (e is JsonException or Bobcat.Engine.BobcatConfigurationException)
        {
            System.Console.Error.WriteLine($"The ledger at {input.Ledger} could not be read: {e.Message}");
            return false;
        }

        var lines = ledger.Flakiness();
        if (input.JsonFlag)
        {
            System.Console.WriteLine(ToJson(lines));
            return true;
        }

        if (lines.Count == 0)
        {
            AnsiConsole.WriteLine($"Nothing in {input.Ledger} was retried, failed or soaked.");
            return true;
        }

        var table = new Table().AddColumns("Test", "Runs", "Passed on retry", "Failed", "Last failure", "Latest soak");
        foreach (var line in lines)
        {
            table.AddRow(
                Markup.Escape(line.DisplayName),
                line.Runs.ToString(CultureInfo.InvariantCulture),
                line.PassedOnRetry.ToString(CultureInfo.InvariantCulture),
                line.Failed.ToString(CultureInfo.InvariantCulture),
                Markup.Escape(line.LastHistorySeed is { } seed
                    ? $"{line.LastFailure} (seed {seed.ToString(CultureInfo.InvariantCulture)})"
                    : line.LastFailure ?? ""),
                Markup.Escape(line.LatestSoak is { } soak ? Describe(soak) : "never soaked"));
        }

        AnsiConsole.Write(table);
        return true;
    }

    /// <summary>"3 of 200 failed (0.5%–4.3%), parallel ×4, 2026-12-28, abc1234"</summary>
    internal static string Describe(LedgerSoak soak)
    {
        var mode = soak.Workers > 1 ? $"{soak.Mode} ×{soak.Workers}" : soak.Mode;
        var text = FormattableString.Invariant(
            $"{soak.Failed} of {soak.Runs} failed ({percent(soak.RangeLow)}–{percent(soak.RangeHigh)}), {mode}, {soak.At:yyyy-MM-dd}");
        return soak.Commit is { Length: > 0 } commit ? $"{text}, {commit}" : text;
    }

    private static string percent(double fraction) => (fraction * 100).ToString(fraction * 100 < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%";

    internal static string ToJson(IReadOnlyList<LedgerFlakiness> lines)
    {
        var tests = new JsonArray();
        foreach (var line in lines)
        {
            var node = new JsonObject
            {
                ["key"] = line.Key,
                ["displayName"] = line.DisplayName,
                ["runs"] = line.Runs,
                ["passedOnRetry"] = line.PassedOnRetry,
                ["failed"] = line.Failed,
                ["lastFailure"] = line.LastFailure
            };

            // bobcat#1036: the seed a broken AnyHistory rule failed on, absent when none
            if (line.LastHistorySeed is { } historySeed) node["lastHistorySeed"] = historySeed;

            if (line.LatestSoak is { } soak)
            {
                var causes = new JsonArray();
                foreach (var cause in soak.Causes)
                {
                    causes.Add(new JsonObject { ["type"] = cause.Type, ["shape"] = cause.Shape, ["count"] = cause.Count });
                }

                node["latestSoak"] = new JsonObject
                {
                    ["at"] = soak.At.ToString("O", CultureInfo.InvariantCulture),
                    ["commit"] = soak.Commit,
                    ["mode"] = soak.Mode,
                    ["workers"] = soak.Workers,
                    ["runs"] = soak.Runs,
                    ["failed"] = soak.Failed,
                    ["failureRate"] = soak.FailureRate,
                    ["range"] = new JsonObject { ["low"] = soak.RangeLow, ["high"] = soak.RangeHigh },
                    ["causes"] = causes
                };
            }
            else
            {
                node["latestSoak"] = null;
            }

            tests.Add(node);
        }

        return new JsonObject { ["tests"] = tests }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
