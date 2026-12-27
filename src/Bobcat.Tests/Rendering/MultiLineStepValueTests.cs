using Bobcat.Engine;
using Bobcat.Rendering;
using Bobcat.Review;
using Shouldly;
using Spectre.Console;

namespace Bobcat.Tests.Rendering;

/// <summary>
/// bobcat#1007: a placeholder whose value spans lines is Gherkin's doc string. It leaves the sentence and is
/// printed as an indented block under the step, as a table is, instead of breaking the step apart.
/// </summary>
public class MultiLineStepValueTests
{
    private const string ShoppingList = "milk\nbread\ncoffee";

    private static RenderedStepText render(string template, params (string Name, object? Value)[] arguments)
        => StepText.RenderWithValues(template, arguments.Select(x => new StepArgument(x.Name, x.Value)).ToList());

    [Fact]
    public void the_value_leaves_the_sentence_and_follows_it_on_its_own_lines()
    {
        var rendered = render("the following shopping list: {list}", ("list", ShoppingList));

        rendered.Text.ShouldBe("the following shopping list:\nmilk\nbread\ncoffee");

        // The block is data on its own, not a word in the sentence
        rendered.Values.ShouldBeEmpty();
    }

    [Fact]
    public void the_sentence_closes_up_around_where_the_value_was()
    {
        render("the list {list} is bought", ("list", ShoppingList)).Text.ShouldBe("the list is bought\nmilk\nbread\ncoffee");
        render("the list {list}, then the till", ("list", ShoppingList)).Text.ShouldBe("the list, then the till\nmilk\nbread\ncoffee");

        var rendered = render("{count} lists: {list}", ("count", 2), ("list", "a\r\nb"));
        rendered.Text.ShouldBe("2 lists:\na\nb");
        rendered.Values.Select(x => rendered.Text.Substring(x.Start, x.Length)).ShouldBe(["2"]);
    }

    [Fact]
    public void a_value_on_one_line_stays_in_the_sentence()
    {
        render("the following shopping list: {list}", ("list", "milk, bread")).Text.ShouldBe("the following shopping list: milk, bread");
    }

    private static ScenarioRecorder.Recording shoppingListRun()
    {
        ScenarioRecorder.Recording recording;
        using (recording = ScenarioRecorder.Begin("Shopping", "count shopping list cost", null, Guid.NewGuid()))
        {
            using (ScenarioRecorder.Step("Given", "the following shopping list: {list}", 0, [new StepArgument("list", ShoppingList)]))
            {
            }

            using (ScenarioRecorder.Step("And", "the following groceries", 1, []))
            {
            }
        }

        return recording;
    }

    [Fact]
    public void the_console_prints_the_block_indented_under_its_step()
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(writer),
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false }
        });

        new CommandLineRenderer(console).Render(SpecRender.FromRecording(shoppingListRun()));

        var lines = writer.ToString().ReplaceLineEndings("\n").Split('\n');
        var at = Array.FindIndex(lines, x => x.Contains("the following shopping list", StringComparison.Ordinal));
        at.ShouldBeGreaterThanOrEqualTo(0, writer.ToString());

        var stepLine = lines[at];
        stepLine.TrimEnd().ShouldEndWith("the following shopping list:");

        var stepIndent = stepLine.Length - stepLine.TrimStart().Length;
        foreach (var (line, item) in lines.Skip(at + 1).Take(3).Zip(new[] { "milk", "bread", "coffee" }))
        {
            line.Trim().ShouldBe(item);
            (line.Length - line.TrimStart().Length).ShouldBeGreaterThan(stepIndent, writer.ToString());
        }

        lines[at + 4].ShouldContain("the following groceries");
    }

    [Fact]
    public void markdown_writes_the_block_as_a_fence_inside_the_list_item()
    {
        var markdown = MarkdownSpecText.Render(SpecRender.FromRecording(shoppingListRun()), new MarkdownSpecOptions { IncludeHeading = false });

        markdown.ShouldContain(
            """
            - ✓ **Given** the following shopping list:

              ```
              milk
              bread
              coffee
              ```

            - ✓ **And** the following groceries
            """.ReplaceLineEndings("\n"), customMessage: markdown);
    }

    [Fact]
    public void markdown_in_the_block_is_not_read_as_markdown()
    {
        var spec = new SpecRender
        {
            Title = "a heading in disguise", FeatureTitle = "Shopping", Succeeded = true,
            Steps =
            [
                new StepRender
                {
                    StepId = "s1", Keyword = "Given", Kind = StepKind.Given, Status = ResultStatus.success,
                    StepText = "the notice:\nClosed\n======\n```\nback soon"
                }
            ]
        };

        var markdown = MarkdownSpecText.Render(spec, new MarkdownSpecOptions { IncludeHeading = false });

        // A longer fence than any run of backticks inside, so the block cannot close itself early
        markdown.ShouldContain("- ✓ **Given** the notice:\n\n  ````\n  Closed\n  ======\n  ```\n  back soon\n  ````\n", customMessage: markdown);
    }

    [Fact]
    public void the_preview_markdown_writes_the_block_as_a_fence_under_its_step()
    {
        var document = new SpecReviewDocument
        {
            Assembly = "Shopping.Specs",
            Specs =
            [
                new SpecReviewSpec
                {
                    Id = "Shopping/count shopping list cost", Feature = "Shopping", Scenario = "count shopping list cost",
                    Steps =
                    [
                        new SpecReviewStep { Keyword = "Given", Kind = "Given", Text = "the following shopping list:\nmilk\nbread\ncoffee" },
                        new SpecReviewStep { Keyword = "And", Kind = "Given", Text = "the following groceries" }
                    ]
                }
            ]
        };

        var markdown = SpecReviewText.ToMarkdown([document]).ReplaceLineEndings("\n");
        markdown.ShouldContain("- **Given** the following shopping list:\n\n  ```\n  milk\n  bread\n  coffee\n  ```\n\n- **And** the following groceries", customMessage: markdown);
    }
}
