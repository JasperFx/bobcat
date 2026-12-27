using System.Text;
using Bobcat.Rendering;
using Shouldly;
using Spectre.Console;

namespace Bobcat.Tests.Rendering;

public class ConsoleWidthTests
{
    [Fact]
    public void a_console_that_reports_no_width_still_renders()
    {
        var output = new SizedOutput(-1);

        new CommandLineRenderer(consoleOver(output)).Render(new SpecRender
        {
            Title = "timed", FeatureTitle = "No width", Succeeded = true, DurationMs = 900, StepsMs = 40
        });

        output.Writer.ToString()!.ShouldContain("Duration: 900ms (steps 40ms)");
    }

    [Theory]
    [InlineData(-1, ConsoleWidth.Default)]
    [InlineData(0, ConsoleWidth.Default)]
    [InlineData(40, 40)]
    [InlineData(200, 200)]
    public void only_an_unusable_width_is_replaced(int reported, int expected)
        => consoleOver(new SizedOutput(reported)).WithUsableWidth().Profile.Width.ShouldBe(expected);

    private static IAnsiConsole consoleOver(IAnsiConsoleOutput output) => AnsiConsole.Create(new AnsiConsoleSettings
    {
        Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = output,
        Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false }
    });

    private sealed class SizedOutput(int width) : IAnsiConsoleOutput
    {
        public TextWriter Writer { get; } = new StringWriter();
        public bool IsTerminal => false;
        public int Width => width;
        public int Height => 24;

        public void SetEncoding(Encoding encoding)
        {
        }
    }
}
