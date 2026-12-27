using Bobcat.Engine;
using Bobcat.Rendering;
using Bobcat.Runtime;
using Shouldly;
using Spectre.Console;

namespace Bobcat.Tests.Rendering;

/// <summary>
/// What a run says beyond its steps: text of several lines under a step (bobcat#1007), the rule a specification
/// claims (bobcat#1008), what it says about itself (bobcat#1009) and the examples table a row came from (bobcat#1010).
/// </summary>
public class ReadingARunTests
{
    private const string Document = "What does Bobcat do?\r\n====\r\nIt runs specifications.\r\n";

    private static RenderedStepText rendered(string template, params (string Name, object? Value)[] arguments)
        => StepText.RenderWithValues(template, arguments.Select(x => new StepArgument(x.Name, x.Value)).ToList());

    [Fact]
    public void text_of_several_lines_goes_under_the_sentence()
    {
        var text = rendered("a post with this body: {body}", ("body", Document)).Text;

        StepText.Sentence(text).ShouldBe("a post with this body:");
        StepText.Block(text).ShouldBe(["What does Bobcat do?", "====", "It runs specifications."]);
    }

    [Fact]
    public void in_the_middle_of_a_sentence_an_ellipsis_stands_for_it_and_the_other_values_keep_their_place()
    {
        var result = rendered("\"{body}\" is posted by {author}", ("body", Document), ("author", "Ada"));

        StepText.Sentence(result.Text).ShouldBe("\"…\" is posted by Ada");
        var span = result.Values.ShouldHaveSingleItem();
        result.Text.Substring(span.Start, span.Length).ShouldBe("Ada");
    }

    [Fact]
    public void one_line_with_a_line_break_after_it_stays_in_the_sentence()
        => rendered("the body is {body}", ("body", "milk\n")).Text.ShouldBe("the body is milk");

    [Fact]
    public void a_long_text_is_cut_and_says_how_much_is_missing()
    {
        var text = rendered("the log: {log}", ("log", string.Join("\n", Enumerable.Range(1, 130)))).Text;

        StepText.Block(text).Count.ShouldBe(101);
        StepText.Block(text)[^1].ShouldBe("…and 30 more lines");
    }

    private static SpecRender run(string step, string? rule = null)
        => new()
        {
            Title = "a post is saved", FeatureTitle = "Blog", Succeeded = true, Rule = rule, Counts = new Counts(1, 0, 0),
            Description = "Drafts are saved | too.", FeatureDescription = "Writing posts.", Examples = "Long posts",
            Steps = [new StepRender { Keyword = "Given", Kind = StepKind.Given, StepText = step, Status = ResultStatus.success }]
        };

    [Fact]
    public void markdown_fences_the_text_so_none_of_it_reads_as_markdown()
    {
        var text = rendered("a post: {body}", ("body", Document + "```")).Text;

        MarkdownSpecText.Render(run(text, "A post has a body")).ShouldBe(
            """
            # a post is saved

            **Feature:** Blog

            **Rule:** A post has a body

            Drafts are saved \| too.

            **Examples:** Long posts

            **✓ passed** · Rights: 1, Wrongs: 0, Errors: 0

            - ✓ **Given** a post:

              ````
              What does Bobcat do?
              ====
              It runs specifications.
              ```
              ````

            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void the_console_indents_the_text_under_its_step()
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(writer),

            // Without this Spectre turns ANSI back on when it sees GITHUB_ACTIONS
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false }
        });
        console.Profile.Width = 120;

        new CommandLineRenderer(console).Render(run(rendered("a post: {body}", ("body", Document)).Text));

        writer.ToString().ReplaceLineEndings("\n").ShouldContain(
            "    ✓ Given a post:\n          What does Bobcat do?\n          ====\n          It runs specifications.\n");
        writer.ToString().ShouldContain("Examples: Long posts");
    }

    [Fact]
    public void the_results_file_carries_the_rule_the_description_and_the_table_and_reads_them_back()
    {
        var json = $$"""{ "scenarios": [ {{JsonRenderer.RenderScenario(run("a post", "A post has a body"))}} ] }""";

        var read = ResultsFileReader.Read(json).Scenarios.ShouldHaveSingleItem();

        read.Rule.ShouldBe("A post has a body");
        read.Description.ShouldBe("Drafts are saved | too.");
        read.FeatureDescription.ShouldBe("Writing posts.");
        read.Examples.ShouldBe("Long posts");
    }

    [Fact]
    public void specifications_that_claim_no_rule_come_first_then_rule_by_rule()
    {
        SpecRender spec(string title, string? rule) => new() { Title = title, Rule = rule };

        SpecRender.InOrder([spec("a", "Z rule"), spec("z", null), spec("c", "A rule"), spec("b", "A rule")])
            .Select(x => x.Title).ShouldBe(["z", "b", "c", "a"]);
    }

    [Fact]
    public void a_recording_reads_its_rule_and_descriptions_from_the_generated_registration()
    {
        const string uid = "Reading a run/a post is saved for real";
        DeclaredSteps.Bind(uid, "BlogSpecs", "saved", null, null, null, null, null, "A post has a body");
        DeclaredSteps.Describe(uid, "Why it is saved.");
        DeclaredSteps.DescribeFeature("Reading a run", "How a run reads.");

        try
        {
            using var recording = ScenarioRecorder.Begin("Reading a run", "a post is saved for real", publisher: null, runId: Guid.NewGuid());
            var spec = SpecRender.FromRecording(recording);

            spec.Rule.ShouldBe("A post has a body");
            spec.Description.ShouldBe("Why it is saved.");
            spec.FeatureDescription.ShouldBe("How a run reads.");
        }
        finally
        {
            DeclaredSteps.Remove(uid);
        }
    }

    public record Stamped(DateTimeOffset At);

    [Fact]
    public void a_relative_time_against_a_date_time_offset_keeps_its_token()
    {
        var now = BobcatClock.Controllable().GetUtcNow();

        try
        {
            var right = PropertyCells.Cells(new Stamped(now), "| At |\n| NOW |").Cells.Single(x => x.Name == "At");
            right.Status.ShouldBe(ResultStatus.success);
            right.Note.ShouldBe("NOW");

            // The same instant in another zone is the same time
            PropertyCells.Cells(new Stamped(now.ToOffset(TimeSpan.FromHours(5))), "| At |\n| NOW |").Succeeded.ShouldBeTrue();

            var wrong = PropertyCells.Cells(new Stamped(now), "| At |\n| NOW - 1 hour |").Cells.Single(x => x.Name == "At");
            wrong.Status.ShouldBe(ResultStatus.failed);
            wrong.Note.ShouldBe("NOW - 1 hour");
        }
        finally
        {
            BobcatClock.Reset();
        }
    }
}
