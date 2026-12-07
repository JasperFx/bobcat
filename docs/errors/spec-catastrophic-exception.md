# SpecCatastrophicException

`Bobcat.Engine.SpecCatastrophicException` in the `Bobcat` package.

Something threw this to say the environment is gone and nothing after this point can pass: the application under test won't start, the database is unreachable, the test infrastructure never became healthy. You throw it, usually from wherever you start the app or its infrastructure. Bobcat never throws it for you.

What happens next:

- **The test that meets it** fails with the real error and its stack trace.
- **Every scenario that opens afterwards in the process** fails at once without running, with a [SpecEnvironmentLostException](./spec-environment-lost-exception) that names this failure. A plain `dotnet test` run fails fast with one cause instead of hundreds of timeouts.
- **It's never retried**, even under a `Retry` trait with budget to spare.
- **Under the supervisor** the whole run is aborted. No more tests are scheduled, the report's `AbortReason` reads `catastrophic failure: <your message>`, and the exit code is **2**. The supervisor matches the exception by its type name, so a subclass of your own, or a TUnit worker (TUnit doesn't report exception types), is an ordinary error there.

Bobcat watches for this exception being thrown anywhere in the process, so it counts even if something catches it afterwards.

Its message is yours, and every halted scenario repeats it, so it carries no `See` line. `HelpLink` points here.

## What to do

- Fix the failure the message describes. That's the one cause every halted scenario names.
- Throw it only when the environment really is lost. A failure that only stops this one scenario is a [SpecCriticalException](./spec-critical-exception).
- In a fixture that runs once per test class, call `SpecEnvironment.ThrowIfLost()` first, so each later class doesn't try to start the app again. Or start the app once in an assembly or collection fixture.
- If you run TUnit under the supervisor and need the run to stop, register an `IFailurePolicy` that aborts on the message.

## Related

- [When the environment is gone, stop](/marker-steps#environment-lost)
- [A SpecCatastrophicException stops a supervised run](/parallel-ready-suites#a-speccatastrophicexception-stops-a-supervised-run)
- [Test infrastructure with Aspire](/tutorials/aspire-test-infrastructure)

<AiSkillCallout covers="Bobcat.Engine.SpecCatastrophicException" />
