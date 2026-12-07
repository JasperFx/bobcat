# WorkerProtocolException

`Bobcat.Supervisor.WorkerProtocolException` in the `Bobcat.Supervisor` package.

A worker process answered the supervisor, but not with anything the supervisor can act on. The supervisor talks to each worker over the Microsoft.Testing.Platform JSON-RPC protocol, the same one an IDE uses. It throws this in two cases:

- **The worker returned a JSON-RPC error** in reply to a request. The message carries the error as the worker sent it.
- **The worker ran tests it wasn't asked to run**: `asked it to run N test(s) but it reported M, including [...]. The run was not filtered`. The platform ignores a test filter it doesn't recognise and runs everything, which looks just like a filter that matched everything. The supervisor refuses those results rather than fold unrelated tests into a retry.

A JSON-RPC error is treated as a worker fault, the same as a worker that crashed: the tests that didn't report are `Indeterminate`, never failed, and the fault is in the run report. An unfiltered run isn't trusted at all, so the exception stops the supervised run.

## What to do

- Make sure the test project is a Microsoft.Testing.Platform host: `UseMicrosoftTestingPlatformRunner`, with a test framework and platform version that support the server protocol. See [Step 0 -- be an MTP host](/parallel-ready-suites#step-0-be-an-mtp-host).
- For an unfiltered run, check that the test framework accepts the test-node filter the supervisor sends. Upgrading an old xUnit, TUnit or platform package usually fixes it.
- Read the worker's standard error in the run report. It often says why the worker answered the way it did.

## Related

- [Making a test suite safe to run in parallel worker processes](/parallel-ready-suites)
- [When a parallel run hangs, bloats, or is cut short](/parallel-ready-suites#when-a-parallel-run-hangs-bloats-or-is-cut-short)

<AiSkillCallout covers="Bobcat.Supervisor.WorkerProtocolException" />
