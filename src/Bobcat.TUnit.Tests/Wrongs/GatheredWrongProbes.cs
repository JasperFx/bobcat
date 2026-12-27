using Bobcat.TUnit;

namespace Bobcat.TUnit.Tests.Wrongs;

// Driven from Bobcat.Supervisor.Tests/TUnitGatheredWrongTests as a child process. A [Then] step whose
// SpecAssert.Check is wrong gathers the wrong rather than throwing it, so the test body returns
// normally. Bobcat's report said FAILED, but TUnit reported the test passed and the run exited 0,
// since the adapter never handed the gathered failure to TUnit. [Explicit] keeps the probe that
// fails out of an ordinary run of this project.

[BobcatFeature("Arithmetic"), BobcatScenario, Explicit]
public class WrongArithmetic
{
    [Test]
    public void two_plus_two_is_five()
    {
        TheSumIs(2, 2, 5);
    }

    [Then("{a} plus {b} is {expected}")]
    internal void TheSumIs(int a, int b, int expected) => SpecAssert.Check($"{a} plus {b}", a + b, expected);
}

[BobcatFeature("Arithmetic, right"), BobcatScenario, Explicit]
public class RightArithmetic
{
    [Test]
    public void two_plus_two_is_four()
    {
        TheSumIs(2, 2, 4);
    }

    [Then("{a} plus {b} is {expected}")]
    internal void TheSumIs(int a, int b, int expected) => SpecAssert.Check($"{a} plus {b}", a + b, expected);
}
