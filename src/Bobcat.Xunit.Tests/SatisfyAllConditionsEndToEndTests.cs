using System.Text.Json;
using Bobcat.SpecIdentityChecks;
using Shouldly;
using Xunit;

namespace Bobcat.Xunit.Tests;

/// <summary>
/// bobcat#992, against the real <c>Bobcat.Xunit.Samples</c> host: <c>ShouldSatisfyAllConditions</c> is one step
/// with a sub-step per condition, and an inspector's cell names every element that broke it. Read from the results
/// file, which is what every surface renders from.
/// </summary>
public class SatisfyAllConditionsEndToEndTests : IDisposable
{
    private static readonly string host = SpecIdentityHarness.HostIn("Bobcat.Xunit.Samples");

    private readonly string _results = Path.Combine(Path.GetTempPath(), "bobcat-conditions-" + Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        if (Directory.Exists(_results)) Directory.Delete(_results, recursive: true);
    }

    private async Task<List<JsonElement>> scenariosOf(params string[] arguments)
    {
        Directory.CreateDirectory(_results);
        await SpecIdentityHarness.Run(host, new Dictionary<string, string> { ["BOBCAT_RESULTS"] = _results }, arguments);

        var file = Directory.GetFiles(_results, "*.json").Single(x => !x.EndsWith(".schema.json"));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file));
        return document.RootElement.GetProperty("scenarios").EnumerateArray().Select(x => x.Clone()).ToList();
    }

    private static List<(int Depth, string Text, string Status)> stepsOf(JsonElement scenario)
        => scenario.GetProperty("steps").EnumerateArray()
            .Select(x => (
                x.TryGetProperty("depth", out var depth) ? depth.GetInt32() : 0,
                x.GetProperty("text").GetString()!,
                x.GetProperty("status").GetString()!))
            .ToList();

    [Fact]
    public async Task each_condition_is_a_sub_step_of_its_own_and_every_one_runs()
    {
        var scenarios = await scenariosOf("--filter-class", "Bobcat.Xunit.Samples.Specs.ConditionSpecs");

        var holds = scenarios.Single(x => x.GetProperty("title").GetString() == "the order satisfies all of its conditions");
        stepsOf(holds).ShouldBe(
        [
            (0, "order satisfies all of", "success"),
            (1, "order.Total should be 30.004m", "success"),
            (1, "order.ShipTo.City should be \"Austin\"", "success"),
            (1, "order.Lines.Count should be 2", "success"),
            (0, "order satisfies all of", "success"),
            (1, "order.Id should be \"O-1\"", "success"),
            (1, "order.Headers should contain key \"auth\"", "success")
        ]);

        var disagrees = scenarios.Single(x =>
            x.GetProperty("title").GetString() == "every condition runs and each failure is its own line");
        stepsOf(disagrees).ShouldBe(
        [
            (0, "order satisfies all of", "failed"),
            (1, "order.Total should be 25m", "failed"),
            (1, "order.ShipTo.City should be \"Austin\"", "success"),
            (1, "order.Lines.Count should be 3", "failed")
        ]);
    }

    [Fact]
    public async Task an_inspector_names_every_element_that_broke_it()
    {
        var scenarios = await scenariosOf("--filter-method", "*inspector*");

        scenarios.Single(x => x.GetProperty("title").GetString() == "every line satisfies an inspector")
            .GetProperty("succeeded").GetBoolean().ShouldBeTrue();

        var broke = scenarios.Single(x => x.GetProperty("title").GetString() == "an inspector names every line that broke it");
        var cell = broke.GetProperty("steps")[0].GetProperty("cells").EnumerateArray()
            .Single(x => x.GetProperty("column").GetString() == "Lines");

        var expected = cell.GetProperty("expected").GetString()!;
        var actual = cell.GetProperty("actual").GetString()!;

        expected.ShouldContain("every item satisfies l => l.Quantity.ShouldBeGreaterThan(1)");
        actual.ShouldContain("1 of 2 matched, not all");
        actual.ShouldContain("[1]: OrderLine(Sku: \"DEF\", Quantity: 1) (FAILED: should be greater than 1 but was 1)");
        actual.ShouldNotContain("[0]");
    }
}
