using System.Text;
using Bobcat.Ui.Hosting;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#899: <c>bobcat ui --theme</c> forces the page's theme by writing it into the page, where
/// <c>src/lib/theme.ts</c> reads it as <c>&lt;meta name="bobcat-theme"&gt;</c>.
/// </summary>
public class UiThemeTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html lang="en">
          <head>
            <title>Bobcat</title>
          </head>
          <body><div id="app"></div></body>
        </html>
        """;

    [Theory]
    [InlineData("light", "light")]
    [InlineData("Dark", "dark")]
    [InlineData(" system ", "system")]
    public void reads_the_three_themes_whatever_their_case(string given, string expected)
    {
        UiTheme.Parse(given).ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void no_value_forces_nothing(string? given)
    {
        UiTheme.Parse(given).ShouldBeNull();
    }

    [Fact]
    public void an_unknown_theme_is_refused_by_name()
    {
        var refusal = Should.Throw<ArgumentOutOfRangeException>(() => UiTheme.Parse("sepia"));
        refusal.Message.ShouldContain("'sepia' is not a theme; use light, dark or system.");
    }

    [Fact]
    public void the_forced_theme_is_written_into_the_head_as_the_meta_the_page_reads()
    {
        var page = Encoding.UTF8.GetString(UiTheme.WriteInto(Encoding.UTF8.GetBytes(Page), "light"));

        page.ShouldContain("""<meta name="bobcat-theme" content="light" />""");
        page.IndexOf("bobcat-theme", StringComparison.Ordinal).ShouldBeLessThan(page.IndexOf("</head>", StringComparison.Ordinal));
        page.Split("bobcat-theme").Length.ShouldBe(2, "written once");
    }

    [Fact]
    public void no_theme_leaves_the_page_exactly_as_built()
    {
        var page = Encoding.UTF8.GetBytes(Page);
        UiTheme.WriteInto(page, null).ShouldBeSameAs(page);
    }

    [Fact]
    public void a_page_without_a_head_is_left_alone()
    {
        var page = Encoding.UTF8.GetBytes("<p>no head here</p>");
        UiTheme.WriteInto(page, "dark").ShouldBe(page);
    }
}
