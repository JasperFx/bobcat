# SpecEnvironmentLostException

`Bobcat.Engine.SpecEnvironmentLostException` in the `Bobcat` package.

This scenario didn't run, because an earlier failure in the same process said the environment was gone. That earlier failure was a [SpecCatastrophicException](./spec-catastrophic-exception), and it's the one to fix. This exception only names it:

```text
Bobcat.Engine.SpecEnvironmentLostException : Environment lost: the app did not start: connection refused (this scenario did not run)
See https://bobcat.jasperfx.net/errors/spec-environment-lost-exception
```

- `Environment lost: <message>` means the catastrophic failure was thrown in setup: a fixture, `IAsyncLifetime`, `[OneTimeSetUp]`, `[ClassInitialize]`, `[Before(Class)]` or host startup.
- `Environment lost in <Feature>/<Scenario>: <message>` means it was thrown inside that scenario.
- `Loss` carries the same facts: the scenario, the exception type and the message.

It's a `SpecCatastrophicException` itself, so it's never retried, and the supervisor aborts the run on it too. It has no inner exception on purpose. Hundreds of halted tests would otherwise print the same startup stack trace hundreds of times. The first test that met the original failure has that stack trace.

## What to do

- Find the first failed test in the run, or the fixture that failed. Its error is the real cause. Fix that.
- Don't chase the halted tests one by one. None of them ran.
- A scenario that was already running in parallel when the environment was lost keeps its own result, so you may see a few ordinary failures beside the halted ones.

## Related

- [An environment that's gone](/marker-steps#an-environment-that-s-gone)
- [SpecCatastrophicException](./spec-catastrophic-exception)

<AiSkillCallout covers="Bobcat.Engine.SpecEnvironmentLostException" />
