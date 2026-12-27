using System.Text.Json;
using Shouldly;

namespace Bobcat.Console.Tests;

/// <summary>
/// bobcat#967: <c>bobcat preview</c> reads every step, with its values, from the built spec assembly. No host
/// starts, so these run against the build alone.
/// </summary>
public class PreviewReviewTests
{
    private const string Specs = "Bobcat.Console.SampleWeb.Specs";

    private static string project => Path.Combine(Tool.SourceDirectory, Specs, Specs + ".csproj");

    private static Task<(int ExitCode, string Output, string Error)> preview(params string[] flags)
        => Tool.Run(["preview", project, "--no-build", "--configuration", Tool.Configuration, .. flags]);

    private static string plain(string output)
        => System.Text.RegularExpressions.Regex.Replace(output, @"\x1b\[[0-9;]*[A-Za-z]", "");

    [Fact]
    public async Task a_step_helpers_template_is_filled_with_the_values_the_spec_passes()
    {
        var (exitCode, output, error) = await preview();
        exitCode.ShouldBe(0, error);

        var text = plain(output);
        text.ShouldContain("Feature: Greeting");
        text.ShouldContain("greets two visitors in turn");
        text.ShouldContain("Grace");
        text.ShouldContain("Hello, Ada");
        text.ShouldContain("read from source");
        text.ShouldContain("nothing was run");
    }

    /// <summary>bobcat#987</summary>
    [Fact]
    public async Task tree_shows_a_given_that_specifications_share_once()
    {
        var (exitCode, output, error) = await preview("--tree");
        exitCode.ShouldBe(0, error);

        var text = plain(output);
        text.Split("a visitor named Grace").Length.ShouldBe(2);
        text.ShouldContain("greets a visitor through step helpers");
        text.ShouldContain("greets two visitors in turn");
        text.ShouldContain("read from source");
    }

    [Fact]
    public async Task json_is_the_review_document_and_nothing_else()
    {
        var (exitCode, output, error) = await preview("--json");
        exitCode.ShouldBe(0, error);

        using var document = JsonDocument.Parse(output);
        var spec = document.RootElement.GetProperty("specs").EnumerateArray()
            .Single(x => x.GetProperty("id").GetString() == "Greeting/greets two visitors in turn");

        var steps = spec.GetProperty("steps").EnumerateArray().ToList();
        steps.Select(x => x.GetProperty("kind").GetString()).ShouldBe(["Given", "When", "Given", "When", "Then"]);
        steps.ShouldAllBe(x => x.GetProperty("origin").GetString() == "step");
        steps[0].GetProperty("text").GetString()!.ShouldContain("Grace");
        steps[4].GetProperty("text").GetString()!.ShouldContain("Hello, Ada");
    }

    [Fact]
    public async Task the_selection_flags_narrow_the_review()
    {
        var (exitCode, output, error) = await preview("--json", "--scenario", "greets by name");
        exitCode.ShouldBe(0, error);

        using var document = JsonDocument.Parse(output);
        document.RootElement.GetProperty("specs").EnumerateArray().Select(x => x.GetProperty("scenario").GetString())
            .ShouldBe(["greets by name"]);
    }

    [Fact]
    public async Task docs_writes_the_review_as_markdown()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bobcat-preview-docs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (exitCode, _, error) = await preview("--docs", directory);
            exitCode.ShouldBe(0, error);

            var markdown = File.ReadAllText(Path.Combine(directory, "specifications.md"));
            markdown.ShouldContain("# Specifications");
            markdown.ShouldContain("## Greeting");
            markdown.ShouldContain("#### greets two visitors in turn");
            markdown.ShouldContain("Read from the build; nothing was run.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task the_ui_finds_the_spec_projects_under_a_directory_and_serves_each_review()
    {
        // The repository's src/: several spec projects, each read from its newest build
        var source = new global::Bobcat.Console.Specs.SpecProjectSpecifications([Tool.SourceDirectory]);
        using var document = JsonDocument.Parse(await source.ReadAsync(CancellationToken.None));

        var suite = document.RootElement.GetProperty("suites").EnumerateArray()
            .Single(x => x.GetProperty("review").GetProperty("assembly").GetString() == Specs);
        suite.GetProperty("review").GetProperty("specs").GetArrayLength().ShouldBe(3);
        suite.GetProperty("assemblyPath").GetString()!.ShouldEndWith(Specs + ".dll");
        suite.GetProperty("snapshots").ValueKind.ShouldBe(JsonValueKind.Object);
        document.RootElement.GetProperty("searched").EnumerateArray().Single().GetString().ShouldBe(Tool.SourceDirectory);
    }

    [Fact]
    public void a_project_file_names_its_newest_build_and_a_dll_names_itself()
    {
        var dll = global::Bobcat.Console.Specs.SpecProjectSpecifications.AssembliesUnder(project).Single();
        dll.ShouldEndWith(Specs + ".dll");
        global::Bobcat.Console.Specs.SpecProjectSpecifications.AssembliesUnder(dll).ShouldBe([dll]);
        global::Bobcat.Console.Specs.SpecProjectSpecifications.AssembliesUnder(Path.Combine(Path.GetTempPath(), "no-such-project")).ShouldBeEmpty();
    }
}
