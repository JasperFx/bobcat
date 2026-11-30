using Bobcat;
using Bobcat.Xunit;
using Shouldly;
using Xunit;

namespace Bobcat.Console.SampleWeb.Specs;

[BobcatFeature("Greeting"), BobcatScenario]
public class Greeting
{
    [Fact]
    public void greets_by_name()
    {
        // Then the greeting names the visitor
        Greetings.For("Ada").ShouldBe("Hello, Ada");
    }

    [Fact]
    public void greets_a_visitor_through_step_helpers()
    {
        var steps = new GreetingSteps();

        steps.AVisitorNamed("Grace");
        steps.TheVisitorIsGreeted();
        steps.TheGreetingIs("Hello, Grace");
    }

    [Fact]
    public void greets_two_visitors_in_turn()
    {
        var steps = new GreetingSteps();

        steps.AVisitorNamed("Grace");
        steps.TheVisitorIsGreeted();
        steps.AVisitorNamed("Ada");
        steps.TheVisitorIsGreeted();
        steps.TheGreetingIs("Hello, Ada");
    }
}
