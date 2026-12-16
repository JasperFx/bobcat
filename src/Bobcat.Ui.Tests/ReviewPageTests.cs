using Bobcat.Ui.ResultsPages;
using Bobcat.Ui.Specifications;
using Microsoft.AspNetCore.Http.HttpResults;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#967: the specification review, served to the Specifications tab and written as one page by
/// <c>bobcat preview --html</c>. The page template exists only in a tool packed with EmbedFrontend, so these
/// use one of their own, as <see cref="ResultsPageTests"/> does.
/// </summary>
public class ReviewPageTests
{
    private const string template = "<html><body><div id=\"app\"></div>" + ReviewPage.Placeholder + "<script type=\"module\">run()</script></body></html>";

    [Fact]
    public void the_specifications_replace_the_templates_data_element()
    {
        var html = ReviewPage.Render(template, """{"suites":[{"review":{"assembly":"ShoppingCart.Specs"}}],"searched":[]}""");

        html.ShouldNotContain(ReviewPage.Placeholder);
        html.ShouldContain("""<script type="application/json" id="bobcat-review">{"suites":[{"review":{"assembly":"ShoppingCart.Specs"}}],"searched":[]}</script>""");
        html.ShouldEndWith("<script type=\"module\">run()</script></body></html>");
    }

    [Fact]
    public void a_step_that_writes_a_closing_script_tag_cannot_end_the_element()
    {
        var html = ReviewPage.Render(template, """{"suites":[{"text":"refused with </script><script>alert(1)</script>"}],"searched":[]}""");
        html.Split("</script>").Length.ShouldBe(3);
    }

    [Fact]
    public void a_template_without_its_data_element_is_refused()
        => Should.Throw<InvalidOperationException>(() => ReviewPage.Render("<html></html>", "{}"));

    [Fact]
    public async Task a_console_composed_without_spec_projects_serves_an_empty_list()
    {
        var result = await SpecificationEndpoints.Get(new NoSpecificationSource(), CancellationToken.None);

        var content = result.ShouldBeOfType<ContentHttpResult>();
        content.ContentType.ShouldBe("application/json");
        content.ResponseContent.ShouldBe("""{"suites":[],"searched":[]}""");
    }
}
