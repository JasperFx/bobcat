# SpecAssertionException

`Bobcat.Engine.SpecAssertionException` in the `Bobcat` package.

A specification found the system giving the wrong answer. This is an ordinary red specification, not a problem with Bobcat.

Bobcat throws it in two places:

- **At the end of a scenario**, when the adapter's after-test hook hands the gathered wrongs to the test framework. `SpecAssert.Check`, `SpecAssert.Fact`, a `[Check]` returning false or a failed cell don't end the test. They're gathered on their steps, and this exception carries all of them at once:

  ```text
  SpecAssertionException : 1 specification step failed:
    And For X=4 and Y=4, the Sum should be 6 and the Product should be 8 => Sum: expected '6', got '8'
  ```

- **From a step**, when your own helper throws it. It marks the step `failed` at the assertion level and the scenario carries on, the same as a `[Check]` returning false. Any other exception escaping a step aborts the scenario. That's what lets a typed assertion helper like `ThenEvents(...)` report a wrong without ending the test.

Its message is the failure text itself, so it carries no `See` line. `HelpLink` points here.

## What to do

- Read the step and the cell the message names. `expected` is what the specification says, and `got` is what the system did.
- Fix the system, or fix the specification if it's the expectation that's wrong.
- **"reported with no step open"** means a `SpecAssert` ran inside a helper that wasn't intercepted, so there was no step to put it on. The project never opted into Bobcat's interceptors, or never referenced the generator. The wrong still fails the scenario. Wire up the generator to get it on its step. See [BOBCAT037](/diagnostics#bobcat037).
- To report a wrong from your own helper without returning a `bool`, throw this exception rather than an assertion library's. Anything else aborts the scenario.

## Related

- [Checks that gather instead of throwing](/marker-steps#checks-that-gather-instead-of-throwing)
- [SpecCriticalException](./spec-critical-exception), for "this scenario can't go on"

<AiSkillCallout covers="Bobcat.Engine.SpecAssertionException" />
