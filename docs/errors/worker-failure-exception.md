# WorkerFailureException

`Bobcat.Supervisor.WorkerFailureException` in the `Bobcat.Supervisor` package.

A test failed in a worker process, and this is how that failure reaches your `IFailurePolicy`. The worker runs in another process and only reports the failure as text over the wire, so the supervisor can't hand you the original exception. It hands you this one, rebuilt from what the worker said:

- `Message` is the worker's failure message: the test's own failure text.
- `ReportedType` is the exception type name, when the worker's test framework included one. xUnit does. TUnit doesn't report exception types at all.

It isn't a problem in itself. It stands in for whatever failed.

Its message is the test's own failure text, which a failure policy may match on, so it carries no `See` line. `HelpLink` points here.

## What to do

- Fix the test failure in `Message`, the same as if the test had failed in process.
- In a failure policy, decide on `AttemptContext.Failure` or on `ReportedType` and `Message`, never on the exception's own type. A test that threw a `TimeoutException` in the worker arrives as a `WorkerFailureException`, so `attempt.Exception is TimeoutException` is never true under the supervisor.
- On TUnit, `ReportedType` is null, so match on the message.

## Related

- [Recovery hints ride along in the spec manifest](/parallel-ready-suites#recovery-hints-ride-along-in-the-spec-manifest)
- [A SpecCatastrophicException stops a supervised run](/parallel-ready-suites#a-speccatastrophicexception-stops-a-supervised-run)

<AiSkillCallout covers="Bobcat.Supervisor.WorkerFailureException" />
