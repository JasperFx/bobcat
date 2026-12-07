# SpecCriticalException

`Bobcat.Engine.SpecCriticalException` in the `Bobcat` package.

A step said "this scenario can't go on". The step is reported as an `error`, the rest of the scenario doesn't run, and the next scenario runs as usual.

A failure comes in one of three sizes:

| | What it means | What happens |
|---|---|---|
| a wrong (`SpecAssert`, a `[Check]` returning false, [SpecAssertionException](./spec-assertion-exception)) | the system gave the wrong answer | the scenario carries on and gathers every wrong |
| **`SpecCriticalException`**, or any other exception | this scenario can't go on | the scenario stops; the next one runs |
| [SpecCatastrophicException](./spec-catastrophic-exception) | nothing after this can pass | every scenario that opens afterwards fails without running |

You throw it from a step that the rest of the scenario depends on, such as a wait that gave up. Bobcat also throws it itself when a specification asks for something it can't do. The usual causes from Bobcat:

- A table names a row method that doesn't exist, or one of several methods with the same name (`TableRunner.MethodNamed`).
- An expected object or table names a member the type doesn't have, or describes more than one object where one was expected.
- A tolerance doesn't fit the value: `Within(...)` on a number, or `Approximately(...)` on a date.
- A set of plain values is verified against a table with more than one column.
- A collection written as a table has no element type to build its rows from.

Each message names the member, column or method involved and says what to change.

Its message is the step's own reason for stopping, so it carries no `See` line. `HelpLink` points here.

## What to do

- Read the message on the step that reported the error. When Bobcat threw it, the message says what's wrong with the specification and how to fix it.
- When your own step threw it, the scenario is doing what you asked. Fix whatever the step was waiting for.
- To report every disagreement and then stop, gather a wrong for each one first and then throw this exception. The step carries both. See [Report everything, then stop](/marker-steps#gather-then-stop).
- If nothing after this failure can pass, in this scenario or any other, throw [SpecCatastrophicException](./spec-catastrophic-exception) instead.
- In a decision table, a row whose code throws fails only that row, and the other rows still run. Throwing `SpecCriticalException` from a row aborts the whole scenario.

## Related

- [When the environment is gone, stop](/marker-steps#environment-lost)
- [A row that throws is that row's failure](/tutorials/data-intensive-specifications#a-row-that-throws-is-that-row-s-failure)

<AiSkillCallout covers="Bobcat.Engine.SpecCriticalException" />
