using System.Text.Json;
using Bobcat.Console.Specs;
using Shouldly;

namespace Bobcat.Console.Tests;

/// <summary>
/// bobcat#552: <c>bobcat vocabulary</c> driven as a person drives it, against
/// <c>Bobcat.Console.SampleWeb.Specs</c> and the four step helpers of its <c>GreetingSteps</c>: the
/// catalogue its generator baked in, asked for through the real test host.
/// </summary>
public class VocabularyCommandTests
{
    private const string Specs = "Bobcat.Console.SampleWeb.Specs";
    private const string Steps = Specs + ".GreetingSteps";

    private static string project => Path.Combine(Tool.SourceDirectory, Specs, Specs + ".csproj");

    private static Task<(int ExitCode, string Output, string Error)> vocabulary(params string[] flags)
        => Tool.Run(["vocabulary", project, "--no-build", "--configuration", Tool.Configuration, .. flags]);

    /// <summary>
    /// The table as text. On a CI server Spectre writes colour whether or not the output is a terminal
    /// (it reads GITHUB_ACTIONS), so the escape codes come out before the words are compared.
    /// </summary>
    private static string plain(string output)
        => System.Text.RegularExpressions.Regex.Replace(output, @"\x1b\[[0-9;]*[A-Za-z]", "");

    private static JsonElement helperNamed(JsonElement document, string method)
        => document.GetProperty("helpers").EnumerateArray().Single(x => x.GetProperty("method").GetString() == method);

    [Fact]
    public async Task the_table_lists_the_projects_own_helpers_under_their_class()
    {
        var result = await vocabulary();

        result.ExitCode.ShouldBe(0, result.Output + result.Error);
        var text = plain(result.Output);
        text.ShouldContain($"{Steps} this project");

        var row = Tool.Lines(text).Single(x => x.Contains("a visitor named {name}"));
        row.ShouldStartWith("Given");
        row.ShouldEndWith("AVisitorNamed(string name)");

        text.ShouldContain("the greeting is {greeting}");
        text.ShouldContain($"4 helpers in {Specs}: 4 of its own, 0 from the vocabularies it references.");
        text.ShouldNotContain("Calls");
    }

    [Fact]
    public async Task json_puts_the_document_on_standard_output_and_nothing_else()
    {
        var result = await vocabulary("--json");

        result.ExitCode.ShouldBe(0, result.Output + result.Error);

        // Parses whole: the progress lines went to standard error
        var document = JsonDocument.Parse(result.Output).RootElement;
        document.GetProperty("suite").GetString().ShouldBe(Specs);
        document.GetProperty("helpers").GetArrayLength().ShouldBe(4);

        var helper = helperNamed(document, "AVisitorNamed");
        helper.GetProperty("id").GetString().ShouldBe($"{Steps}.AVisitorNamed(string)");
        helper.GetProperty("keyword").GetString().ShouldBe("Given");
        helper.GetProperty("text").GetString().ShouldBe("a visitor named {name}");
        helper.GetProperty("class").GetString().ShouldBe(Steps);
        helper.GetProperty("source").GetString().ShouldBe("project");
        helper.TryGetProperty("usage", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task keyword_and_class_narrow_the_listing()
    {
        var thens = await vocabulary("--json", "--keyword", "then", "--class", "greetingsteps");

        thens.ExitCode.ShouldBe(0, thens.Output + thens.Error);
        JsonDocument.Parse(thens.Output).RootElement.GetProperty("helpers").EnumerateArray()
            .Select(x => x.GetProperty("method").GetString())
            .ShouldBe(["TheGreetingIsShouted", "TheGreetingIs"]);
    }

    [Fact]
    public async Task a_filter_that_matches_nothing_is_refused_and_says_what_there_is()
    {
        var result = await vocabulary("--class", "NoSuchSteps");

        result.ExitCode.ShouldBe(1);
        plain(result.Output).ShouldContain("No helper matches.");
        plain(result.Output).ShouldContain(Steps);
    }

    [Fact]
    public async Task results_without_usage_is_a_usage_error_in_one_line()
    {
        var result = await vocabulary("--results", Path.GetTempPath());

        result.ExitCode.ShouldBe(1);
        Tool.Lines(result.Error).ShouldBe(
        [
            "bobcat vocabulary: --results says where --usage reads step durations from; add --usage. See 'bobcat help vocabulary'."
        ]);
    }

    [Fact]
    public async Task usage_has_calls_before_any_run_and_a_p95_once_a_run_has_timed_the_helpers()
    {
        var timings = Path.Combine(Tool.SourceDirectory, Specs, "obj", "bobcat", HelperTimings.FileName);
        if (File.Exists(timings)) File.Delete(timings);

        // Before a run: what the compiler counted, and no timing at all
        var before = await vocabulary("--usage", "--json");
        before.ExitCode.ShouldBe(0, before.Output + before.Error);

        var counted = JsonDocument.Parse(before.Output).RootElement;
        counted.TryGetProperty("timing", out _).ShouldBeFalse();

        var visitor = helperNamed(counted, "AVisitorNamed").GetProperty("usage");
        visitor.GetProperty("calls").GetInt32().ShouldBe(3);
        visitor.GetProperty("specs").GetInt32().ShouldBe(2);
        visitor.TryGetProperty("p95Ms", out _).ShouldBeFalse();

        var shouted = helperNamed(counted, "TheGreetingIsShouted").GetProperty("usage");
        shouted.GetProperty("calls").GetInt32().ShouldBe(0);
        shouted.GetProperty("specs").GetInt32().ShouldBe(0);

        var table = await vocabulary("--usage");
        plain(table.Output).ShouldContain("No step durations are recorded for this project, so no p95 is shown.");

        // A run, keeping its results as well
        var kept = Directory.CreateTempSubdirectory("bobcat-vocabulary-results-").FullName;
        try
        {
            var run = await Tool.Run("run", project, "--no-build", "--configuration", Tool.Configuration, "--results", kept);
            run.ExitCode.ShouldBe(0, run.Output + run.Error);

            var after = await vocabulary("--usage", "--json");
            after.ExitCode.ShouldBe(0, after.Output + after.Error);
            var timed = JsonDocument.Parse(after.Output).RootElement;

            // One sample per execution: AVisitorNamed ran three times across the two specifications
            var ran = helperNamed(timed, "AVisitorNamed").GetProperty("usage");
            ran.GetProperty("samples").GetInt32().ShouldBe(3);
            ran.GetProperty("p95Ms").GetInt64().ShouldBeGreaterThanOrEqualTo(0);

            // Nothing calls it, so nothing timed it: none, not zero
            var never = helperNamed(timed, "TheGreetingIsShouted").GetProperty("usage");
            never.TryGetProperty("p95Ms", out _).ShouldBeFalse();
            never.TryGetProperty("samples", out _).ShouldBeFalse();

            timed.GetProperty("timing").GetProperty("source").GetString().ShouldBe(timings);

            // The same figures out of a results directory
            var fromResults = await vocabulary("--usage", "--json", "--results", kept);
            fromResults.ExitCode.ShouldBe(0, fromResults.Output + fromResults.Error);
            var read = JsonDocument.Parse(fromResults.Output).RootElement;

            helperNamed(read, "AVisitorNamed").GetProperty("usage").GetProperty("samples").GetInt32().ShouldBe(3);
            read.GetProperty("timing").GetProperty("source").GetString().ShouldBe(kept);
        }
        finally
        {
            Directory.Delete(kept, recursive: true);
        }
    }
}
