using System.Reflection;
using Bobcat.Review;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// What a review shows beside the steps: a constant table (bobcat#1006), text of several lines (bobcat#1007), what a
/// feature and a specification say about themselves (bobcat#1009), and named examples tables (bobcat#1010).
/// </summary>
public class SpecReviewReadingTests
{
    private const string Runners =
        """
        using System;

        namespace Xunit
        {
            public class FactAttribute : Attribute { }
            public class TheoryAttribute : FactAttribute { }
        }

        namespace Bobcat.Xunit
        {
            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
            public sealed class BobcatExamplesAttribute : Attribute
            {
                public BobcatExamplesAttribute(string table) { }
                public BobcatExamplesAttribute(string name, string table) { }
                public string? Label { get; set; }
            }

            public class BobcatSpecAttribute : global::Xunit.FactAttribute { public string? Rule { get; set; } }
            public class BobcatTheoryAttribute : global::Xunit.TheoryAttribute { }
        }

        """;

    private static GeneratorHarness.RunOutcome run(string body)
        => GeneratorHarness.Run(Runners + "namespace Specs\n{\nusing Bobcat;\nusing Bobcat.Xunit;\n" + body.Replace("'''", "\"\"\"") + "\n}");

    private static SpecReviewSpec only(string body)
    {
        var outcome = run(body);
        var source = outcome.GeneratedSource("SpecReview");
        var start = source.IndexOf("@\"", StringComparison.Ordinal) + 2;
        var json = source[start..source.LastIndexOf("\")]", StringComparison.Ordinal)].Replace("\"\"", "\"");
        return SpecReviews.Parse(json).ShouldNotBeNull().Specs.ShouldHaveSingleItem();
    }

    [Fact]
    public void a_constant_table_is_in_the_review()
    {
        var spec = only(
            """
            [BobcatFeature("Shopping")]
            public class ShoppingSpecs
            {
                [BobcatSpec]
                public void change() => TheGroceries('''
                    | name | price |
                    | milk | 9     |
                    ''');

                [Given("the following groceries")]
                internal void TheGroceries(StepTable groceries) { }
            }
            """);

        spec.Steps.ShouldHaveSingleItem().Table.ShouldBe("| name | price |\n| milk | 9     |");
    }

    [Fact]
    public void text_of_several_lines_goes_under_the_step_as_it_does_at_run_time()
    {
        var spec = only(
            """
            [BobcatFeature("Shopping")]
            public class ShoppingSpecs
            {
                [BobcatSpec]
                public void list() => TheList('''
                    milk
                    bread
                    ''', "Ada");

                [Given("the shopping list of {who}: {list}")]
                internal void TheList(string list, string who) { }
            }
            """);

        var step = spec.Steps.ShouldHaveSingleItem();
        step.Text.ShouldBe("the shopping list of Ada:\nmilk\nbread");
        step.Text.ShouldBe(StepText.Render("the shopping list of {who}: {list}",
            [new StepArgument("list", "milk\nbread"), new StepArgument("who", "Ada")]));
        step.Values.ShouldHaveSingleItem().ShouldBe([21, 3]);
    }

    [Fact]
    public void a_feature_and_a_specification_say_what_their_doc_comments_say()
    {
        const string body =
            """
            /// <summary>
            /// Suggests questions while one is typed, in order to avoid
            /// posting a <c>duplicate</c>. See <see cref="Board.Ask(string)"/>.
            /// </summary>
            /// <remarks>Not this.</remarks>
            [BobcatFeature("Suggestions")]
            public class SuggestionSpecs
            {
                /// <summary>Case &amp; accents are ignored.</summary>
                [BobcatSpec]
                public void a_word_in_common() => Asked();

                [Given("a question")]
                internal void Asked() { }
            }
            """;

        var spec = only(body);
        spec.FeatureDescription.ShouldBe("Suggests questions while one is typed, in order to avoid posting a duplicate. See Ask.");
        spec.Description.ShouldBe("Case & accents are ignored.");

        var registration = run(body).GeneratedSource("DeclaredSteps");
        registration.ShouldContain("DeclaredSteps.DescribeFeature(\"Suggestions\", \"Suggests questions while one is typed");
        registration.ShouldContain("DeclaredSteps.Describe(\"Suggestions/a word in common\", \"Case & accents are ignored.\");");
    }

    [Theory]
    [InlineData("/// <summary>Left < open</summary>")]
    [InlineData("/// <remarks>No summary</remarks>")]
    [InlineData("/// <summary> </summary>")]
    [InlineData("// an ordinary comment")]
    public void a_comment_with_nothing_to_say_is_left_out(string comment)
    {
        var spec = only(comment +
                        """

                        [BobcatFeature("Shopping")]
                        public class ShoppingSpecs
                        {
                            [BobcatSpec]
                            public void list() => TheList();

                            [Given("a list")]
                            internal void TheList() { }
                        }
                        """);

        spec.FeatureDescription.ShouldBeNull();
    }

    private static string sums(string first, string second) =>
        $$"""
        [BobcatFeature("Sums")]
        public class SumSpecs
        {
            [BobcatTheory]
            {{first}}
            {{second}}
            public void adds(int a) => Is(a);

            [Then("it is {a}")]
            internal void Is(int a) { }
        }
        """;

    [Fact]
    public void a_named_table_heads_its_examples_and_is_no_part_of_their_identity()
    {
        var body = sums("[BobcatExamples(\"Single digits\", \"| a |\\n| 1 |\")]", "[BobcatExamples(\"Double digits\", \"| a |\\n| 10 |\\n| 20 |\")]");
        var spec = only(body);

        spec.ExamplesByTable().Select(x => $"{x.Table}: {string.Join(" ", x.Examples)}")
            .ShouldBe(["Single digits: (a: 1)", "Double digits: (a: 10) (a: 20)"]);
        run(body).GeneratedSource("DeclaredSteps").ShouldContain("\"Sums/adds (a: 10)\"");
    }

    [Fact]
    public void a_column_of_a_named_table_is_still_checked()
        => run(sums("[BobcatExamples(\"Single digits\", \"| b |\\n| 1 |\")]", "")).WithId("BOBCAT032").ShouldNotBeEmpty();

    [Fact]
    public void one_label_on_a_table_of_two_rows_is_two_specifications_with_one_identity()
    {
        run(sums("[BobcatExamples(\"| a |\\n| 10 |\\n| 20 |\", Label = \"double digits\")]", ""))
            .WithId("BOBCAT036").Select(x => x.GetMessage()).ShouldAllBe(x => x.Contains("Sums/adds [double digits]"));
        run(sums("[BobcatExamples(\"| a |\\n| 10 |\\n| 20 |\", Label = \"double digits\")]", "")).WithId("BOBCAT036").ShouldNotBeEmpty();

        // One row is what a label is for, and it is listed under the identity it runs as
        var single = run(sums("[BobcatExamples(\"| a |\\n| 10 |\", Label = \"ten\")]", ""));
        single.WithId("BOBCAT036").ShouldBeEmpty();
        single.GeneratedSource("DeclaredSteps").ShouldContain("\"Sums/adds [ten]\"");
    }
}
