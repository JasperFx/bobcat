using Bobcat;
using Shouldly;

namespace Bobcat.Console.SampleWeb.Specs;

/// <summary>
/// A small vocabulary of this project's own, so `bobcat vocabulary` has something to list
/// (bobcat#552, driven by Bobcat.Console.Tests).
/// </summary>
public class GreetingSteps
{
    private string _visitor = "";
    private string _greeting = "";

    [Given("a visitor named {name}")]
    public void AVisitorNamed(string name) => _visitor = name;

    [When("the visitor is greeted")]
    public void TheVisitorIsGreeted() => _greeting = Greetings.For(_visitor);

    [Then("the greeting is {greeting}")]
    public void TheGreetingIs(string greeting) => _greeting.ShouldBe(greeting);

    // Called by no specification, on purpose: what `vocabulary --usage` shows as 0 calls, and BOBCAT046
    [Then("the greeting is shouted")]
    public void TheGreetingIsShouted() => _greeting.ShouldBe(_greeting.ToUpperInvariant());
}
