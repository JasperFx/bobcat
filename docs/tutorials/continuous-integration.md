# Integrating Bobcat with CI

**What you will build:** a pipeline step that runs your specifications, fails the build for the right
reasons, and hands back a failure a human can act on without re-running anything locally.

## 1. Run the suite the way you already do

A Bobcat spec project is an ordinary test project on xUnit v3, TUnit, NUnit or MSTest, so it runs in
CI exactly as it does locally:

```bash
dotnet test                        # familiar, and what most pipelines already call
./MySpecs                          # the executable -- per-test output that dotnet test hides
```

Prefer the executable in CI when you care about the output. `dotnet test` absorbs per-test stdout,
which is exactly the material you want when something fails on a machine you cannot attach to.

The exit code is your test platform's. On Microsoft.Testing.Platform a run that executed no tests at
all fails rather than passing, which protects you from the worst CI outcome -- a green pipeline over a
suite that ran nothing.

## 2. Make sure the specifications are really specifications

A spec project can pass while producing no specification at all, and nothing about the run can tell
you, because a suite that records nothing looks exactly like a suite with nothing to record. Two
things guard against it, both at build time:

- **`Bobcat.Generators` must be referenced.** Without it a step helper is an ordinary method call and a
  `SpecAssert` inside one reports to nothing.
- **BOBCAT028** warns about a `[BobcatFeature]` class that binds an Event Model slice while nothing
  opens a recording, so its specifications would reach the model as none at all. Treat it as an error
  in CI: `<WarningsAsErrors>$(WarningsAsErrors);BOBCAT028</WarningsAsErrors>`
  ([BOBCAT028](../diagnostics.md#bobcat028)).

## 3. Filter deliberately

Filter with your framework's own options -- `--filter-class`, `--filter-method` and
`--filter-trait` on xUnit v3's Microsoft.Testing.Platform runner, given straight to the executable or
to `dotnet test` in its MTP mode (`dotnet test --project MySpecs --filter-class "*Wallet*"`). A
Bobcat identity, `{Feature}/{Scenario}`, is translated to the framework's filter for you by the
[resident runner](../resident-runner.md), and `BOBCAT_LIST_SPECS` writes what the suite specifies;
see [Spec Identities](../spec-identities.md#listing-and-running-by-identity).

To run a corner of the Event Model -- one slice, a chapter, every `View` -- the runner adapters put
the specification's coordinates on each test as traits, so the platform filters by them directly:

```bash
dotnet test --filter-trait "Slice=Deposit funds"     # xUnit v3
bobcat run --chapter "Money in" --pattern Command    # xUnit v3 or TUnit, through the tool
```

A coordinate no specification has is refused by name, so a filter cannot quietly select nothing
([Selecting by Event Model coordinates](../bobcat-tool.md#selecting-by-coordinates)).

## 4. Get a readable failure

A failed specification fails its test with every gathered disagreement in the message, so the CI log
says which step was wrong and what the system actually did:

```
failed Bobcat.Xunit.Samples.Specs.CalculatorSpecs.asserting_values (0ms)
  Xunit.MicrosoftTestingPlatform.XunitException: Bobcat.Engine.SpecAssertionException : 1 specification step failed:
    And For X=4 and Y=4, the Sum should be 6 and the Product should be 8 => Sum: expected '6', got '8'
```

A CI job's output is captured, so the rendered specification isn't printed by default. Set
`BOBCAT_SPEC_CONSOLE=1` to print every specification at the end of the run anyway, or -- better in
CI -- `BOBCAT_SPEC_CONSOLE_FILE` to write it to a file you archive, which depends on no output stream
and stays out of the test platform's own log -- see
[Reading the specification the run produced](../marker-steps.md#reading-the-specification-the-run-produced).

To keep the whole run -- every scenario's steps, cells and tables -- set `BOBCAT_RESULTS` to a
directory and archive it. Each run writes one JSON results file there, with its JSON Schema beside
it ([The results file](../bobcat-tool.md#results-file)):

```yaml
- run: dotnet test
  env:
    BOBCAT_RESULTS: artifacts/bobcat
- uses: actions/upload-artifact@v4
  if: always()
  with:
    name: bobcat-results
    path: artifacts/bobcat
```

For a person rather than a parser, add the [HTML results page](../bobcat-tool.md#results-page): one
self-contained file, rendered the way `bobcat ui` renders a run, that opens from the downloaded
artifact with no server. Write it from the results files before the upload:

```yaml
- run: dotnet test
  env:
    BOBCAT_RESULTS: artifacts/bobcat
- run: bobcat results-html artifacts/bobcat     # artifacts/bobcat/results.html
  if: always()
- uses: actions/upload-artifact@v4
  if: always()
  with:
    name: bobcat-results
    path: artifacts/bobcat
```

(`bobcat run --results artifacts/bobcat --html artifacts/bobcat/results.html` does both in one step.)

The same results files feed the documentation: `bobcat results-docs artifacts/bobcat --out docs/specs`
writes one Markdown page per specification with its last result, for the site to include or the
repository to commit ([Living Documentation](../living-docs.md)).

Anything a step attached with `SpecAttachment` -- a screenshot, a response body -- lands under the
same directory when its scenario fails, and the HTML page shows it under its step
([Failure evidence](../marker-steps.md#attachments)).

## 5. Publish the run

A run can announce itself over a documented wire -- every scenario's start, verdict and timing --
which is how a build becomes something you can watch rather than something you read afterwards. The
receiving console is the [Bobcat UI](../bobcat-ui.md), `bobcat ui`; a run publishes to it when one
answers and skips publishing when none does, so a CI job with no UI running pays nothing for it.

A CI job can also be its own console: start `bobcat ui --no-browser`, run the suite, then ask it
`bobcat failing-tests` or `bobcat export-run` before the job ends. That loop is written up, for a
coding agent, in [Agent Friendly Integration Tests](agent-friendly-tests.md#ask-a-running-console-instead).

Set `BOBCAT_RUN_TAG` in the pipeline, to the commit or the job id, so the evidence a run produces can
be attributed back to what asked for it. Bobcat stamps the tag on the run and never interprets it; a
coordination tool that launches a run sets its own.

The full vocabulary -- the events, the transport, the `BOBCAT_MONITOR*` variables and how to silence
the whole thing -- is in [What a Run Publishes](../monitor-design.md).

## 6. Decide about flakiness before it decides for you

The supervisor's retry budget lets a test pass on a second attempt and still exit 0, reported
separately so the pass-on-retry is visible rather than laundered. From the tool it is one flag, and
it only ever retries a specification carrying a `Retry` trait or a recovery hint that matches the
failure ([Supervised runs](../bobcat-tool.md#supervised)):

```bash
bobcat run --retries 1 --results artifacts/bobcat     # at most two attempts
```

In a supervisor host of your own it is `supervisor.RetryBudget = new RetryBudget { MaxAttemptsPerTest = 2 };`.

Use the budget to keep a pipeline moving, not to make a problem invisible -- the number you then watch
is the pass-on-retry count, not the pass count.

When flakiness is the actual problem rather than a nuisance, that is a bigger subject with its own
tutorial: [Reliable Integration Testing](reliable-integration-testing.md).

### In a supervisor host of your own: the job summary, annotations and an empty run

`Bobcat.Supervisor` ships the reporting every adopter used to write by hand (bobcat#700):

<<< ../../src/Bobcat.Supervisor.Tests/GitHubActionsTests.cs#ci-supervisor-host{cs}

- **Collect every project, then write once.** A Markdown table is only a table while its rows are
  contiguous, so `GitHubSummary.Add` each project's results and call `Write()` at the end; the static
  `GitHubSummary.Write(results, project)` is the one-project form. `ToMarkdown()` gives you the text.
- **Neither can fail a run.** `Write()` returns the path it appended to, or null when there is no
  `$GITHUB_STEP_SUMMARY` or the file cannot be written.
- **GitHub shows ten annotations of each kind per step**, so `GitHubAnnotations` names the first ten
  failures and counts the rest in one more `::error`. Messages are escaped, so a multi-line error stays
  one annotation. `GitHubAnnotations.For(results, project)` returns the lines without writing them.
- `FailWhenNoTests` is off by default, because an empty run is sometimes intended. Its abort reason
  says how many tests were discovered and how many the selection kept.
- `FailOnCollapsed` is off by default too. Its `RUN FAILED` line names each collapsed theory and the
  fix, and lists every row; see [theory data the framework cannot serialize](../parallel-ready-suites.md#theory-data-the-framework-cannot-serialize).

### Fail when a suite stops testing {#count-check-host}

`FailWhenNoTests` catches a suite that ran nothing. One that lost half its tests is still green, so keep the
counts in the repository and check them on every build. From the tool:

```bash
bobcat run --counts test-counts.json                   # add --record-counts to write the file
```

In a host of your own, give `CountCheck` the results of a run of the whole suite:

<<< ../../src/Bobcat.Supervisor.Tests/CountCheckTests.cs#count-check-host{cs}

What counts as a failure, how it works with `--shard` and why the file is committed are in
[A suite that quietly stopped testing](../bobcat-tool.md#counts). A [local gate](../local-gates.md#suites-that-stopped-testing)
has the same check built in, with its record kept per machine.

## 7. Segment a heavy pipeline

A large suite in one job hits timeouts that have nothing to do with your diff -- a loaded runner looks
exactly like a broken change. Segment the work into several jobs by class or trait before reaching for
more parallel lanes inside one job, and give each segment its own infrastructure.

If the suite is large enough that segmenting is not enough, the supervisor splits it across worker
processes (`bobcat run --workers 4`) -- again, [Reliable Integration Testing](reliable-integration-testing.md).

## Where to go next

- Making a large suite fast and trustworthy -- [Reliable Integration Testing](reliable-integration-testing.md)
- Failures an agent can act on -- [Agent Friendly Integration Tests](agent-friendly-tests.md)
