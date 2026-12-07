# PreflightException

`Bobcat.Runtime.PreflightException` in the `Bobcat` package.

One or more environment checks failed. `PreflightResults.Assert()` throws it after a `Preflight` has run, with every failed check in one message:

```text
Environment check failures:
Postgres is reachable: Connection refused (Connection refused)
See https://bobcat.jasperfx.net/errors/preflight-exception
```

It's an `AggregateException`, so each failed check's own exception is in `InnerExceptions`, and .NET adds each one's message in parentheses. `Results` holds the full `PreflightResults`: every check that passed, and every one that failed.

A preflight runs every check, even after one fails, so one preflight reports everything that's wrong. A check fails by throwing. It mirrors JasperFx's `IStatefulResource.Check`, so one resource can satisfy both.

The supervisor runs the same checks before it launches any worker, but doesn't throw. A failed preflight aborts the run with exit code **2**, and `SupervisorResults.AbortReason` lists each failed check.

## What to do

- Read each failed check in the message, and fix the environment it names: start the database or broker, fix the connection string, wait for the container to come up.
- For the full exception of a check, look at `InnerExceptions`.
- To report the failures without throwing, call `Succeeded()` and `Preflight.Describe(results)` instead of `Assert()`.
- In CI, run under the supervisor, so a broken environment is one aborted run that says what broke, not hundreds of red tests.

## Related

- [Environment checks: run under the supervisor](/parallel-ready-suites#environment-checks-run-under-the-supervisor)

<AiSkillCallout covers="Bobcat.Runtime.PreflightException" />
