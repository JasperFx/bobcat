# Supervising vitest suites — research notes

**Status: gathering information, nothing decided (opened 2026-12-11).** No issue yet. This record
collects what it would take to give a **vitest** suite what a .NET suite gets from Bobcat: a live
card on `bobcat ui` / critterstack's run board, per-test evidence for a critterstack `test-run-gate`,
and eventually the Supervisor's retries, isolation, stall handling and ledger. Decisions, when they
come, go in the Discussion log at the bottom (append-only, like `property-testing.md`).

Vitest facts below were read off **vitest 4.1.10's own type definitions** (installed in
`src/Bobcat.Ui.FrontEnd/node_modules`, `dist/chunks/reporters.d.*.d.ts` and
`@vitest/runner/dist/tasks.d-*.d.ts`), not from memory. Vitest 5 (September 2026) deltas come from
its migration guide and are marked **v5**.

## One wire, two receivers

"Publish to Bobcat or critterstack" is **one target, not two**. critterstack composes the
`Bobcat.Ui` package on 5525 (its README: "a superset of `bobcat ui`"), so anything that speaks the
monitor wire reaches whichever of them holds the port, and `BOBCAT_MONITOR_URL` already fans out to
several (bobcat#530). What a non-.NET publisher has to do:

| | |
|---|---|
| Probe | `GET /api/ping` once, tight timeout; nobody answering disables publishing for the whole run |
| Send | `POST /api/ingest` with `{"events":[…]}`, each event camelCase (`JsonSerializerDefaults.Web`) with a `"type"` discriminator (`run_started`, `test_started`, `test_finished`, `run_progress`, `test_stalled`, `run_finished`, …) |
| Correlate | `BOBCAT_RUN_TAG` → `RunStarted.Tag` (critterstack's gate evidence), `CLAUDE_CODE_SESSION_ID` → `Session`, `BOBCAT_RUN_COMMAND(_FILE)` → `Command`, `BOBCAT_RUN_ID`, `BOBCAT_RUN_OWNER` (someone else owns the bracket), `BOBCAT_MONITOR=0` |
| Shape | The **foreign-suite pair** `test_started` / `test_finished` (issue #195) is exactly the vocabulary for a suite that is not a Bobcat spec: `Uid`, `DisplayName`, `State` (the framework's own word), `DurationMs` (null when unmeasured), `Lane`, `ErrorMessage`, `StackTrace` (capped: first 40 lines / 4 KB with a `… (truncated)` line) |

Today the only way a vitest run reaches a critterstack gate is `critterstack gate exec -- npx vitest
run`, whose evidence is the exit code. A publisher under the tag `gate exec` stamps would turn that
into an *observed* run with per-test failures — the thing critterstack's `failing_tests` /
`run_status` tools read.

## What vitest offers

### The reporter lifecycle (stable 4.1 → 5)

The v5 migration guide changes no reporter hook; it removes the `vitest/reporters` entry point
(import from `vitest/node`) and adds `TestCase.logs()` and a 1-based `workerId` / `concurrencyId`
on `TestModule.diagnostic()`.

| Hook | What it would publish |
|---|---|
| `onInit(vitest)` | probe; read the run's env |
| `onTestRunStart(specifications)` | `run_started` (`TotalScenarios` is unknown here — only files are; see below) |
| `onTestModuleQueued / Collected / Start / End` | collection gives the planned test count → `run_progress.Total` |
| `onTestCaseReady(testCase)` | `test_started` |
| `onTestCaseResult(testCase)` | `test_finished` |
| `onTestCaseAnnotate`, `onTestCaseArtifactRecord` | a channel for richer data (spec steps, attachments) — see option C |
| `onHookStart / onHookEnd` | in-flight attribution for a hang in `beforeAll` etc. |
| `onTestRunEnd(modules, unhandledErrors, reason)` | `run_finished`; `reason` is `"passed" \| "interrupted" \| "failed"` |
| `onUserConsoleLog`, `onProcessTimeout` | logs; a teardown hang |

`TestCase` carries `id`, `name`, `fullName`, `module`, `parent`, `location`, `tags`, `options`,
`result()` (`pending` / `passed` / `failed` / `skipped`, with `errors`), `annotations()`,
`artifacts()` and `diagnostic()` → `{ duration, startTime, retryCount, repeatCount, flaky, slow,
heap }`.

### The programmatic Node API (`vitest/node`)

`createVitest(…)` returns a `Vitest` with `globTestSpecifications(filters)`,
`collectTests(specs)` (collect without running), `runTestSpecifications(specs)`,
`rerunTestSpecifications(specs)`, `cancelCurrentRun(reason)` and `onCancel`. A specification is
built with `project.createSpecification(moduleId, { testIds, testLines, testNamePattern,
testTagsFilter })` — **selection by test id**, which is what a supervisor needs. The CLI has no
id filter: it offers `-t` name patterns (ambiguous, and **v5** changed the joiner to `' > '`) and
`file:line`.

### Things vitest already does that the Supervisor does for .NET

| Supervisor concept | vitest's own | Notes |
|---|---|---|
| Retry, opt-in | `retry: number \| { count, delay, condition: RegExp \| (error) => boolean }` | `condition` is close to a recovery hint (`[ClearsOnRetry(typeof(…))]`), but in-process only |
| `PassOnRetry` honesty | `diagnostic().flaky`, `retryCount` | maps to `RunFinished.PassedOnRetry` without inventing anything |
| Traits | test **tags** + `--tags-filter` / `--list-tags` (4.1) | the metadata channel for `Retry=`, `Isolated=`, etc. |
| Discovery | `vitest list --json [--static-parse] [--files-only]`, or `collectTests` | static parse is fast but cannot see dynamic `test.each` |
| Sharding | `--shard i/n`, blob reporter + `--merge-reports` (**v5**: `.vitest/blob/`) | file-granular |
| Random order | `sequence.shuffle`, `sequence.seed` | |
| Hang guard | `testTimeout`, `hookTimeout`, `teardownTimeout` | a timeout, not a kill: a synchronous infinite loop still wedges the worker |
| Unit of isolation | the **test file** (module) | vitest isolates per file by default, so the file is what a test *class* is to `WorkPlan`: never split |

## Three altitudes

### A. A publishing reporter (smallest, most of the value)

An npm package — `@jasperfx/bobcat-vitest`, say — exporting a vitest `Reporter` that does what
`MonitorPublisher` does: probe, bounded queue, batch `POST /api/ingest`, drop under backpressure
except the run bracket, give up after consecutive failures, never throw into vitest. Configured as
`reporters: ['default', '@jasperfx/bobcat-vitest']`.

- **Mapping.** `Uid` = `TestCase.id`, `DisplayName` = `fullName`, `Lane` = `workerId` on **v5**
  (null on 4.x), `DurationMs` = `diagnostic().duration`, `ErrorMessage` / `StackTrace` from the first
  `TestError`, capped by the same rule as `WireStackTrace`. `run_progress` from its own counts at a
  bounded cadence, as `SupervisorRunPublisher` does since bobcat#767.
- **Stall reporting is possible in-process**: an in-flight table fed by `onTestCaseReady` /
  `onTestCaseResult` and a timer gives `test_stalled` and `run_progress.LongestRunning*` —
  report-only, the #145 rule.
- **What it cannot do**: kill a wedged worker, retry in a fresh process, run a file in isolation, or
  produce an exit code (`onTestRunEnd` gets a reason, not a code — `ExitCode` would be derived).
- **Dogfood**: `src/Bobcat.Ui.FrontEnd` is itself a vitest 4.1 suite, so the first consumer is in
  this repository.

### B. The Supervisor drives vitest as a worker

An `IWorkerClient` over a small Node host shipped *inside* the npm package (so its vitest is the
suite's own version): the host calls `createVitest` once, keeps it warm, and answers JSON-RPC on
stdio — ideally with the same Content-Length framing `JsonRpcConnection` already speaks.

| `IWorkerClient` | vitest host |
|---|---|
| `Discover` | `collectTests` over `globTestSpecifications()` → `WorkerTest(Uid = id, DisplayName = fullName)`, `TestClass` = module path, `TestMethod` = name, `Traits` from tags |
| `Run(uids)` | group ids by module → `createSpecification(module, { testIds })` → `runTestSpecifications` (`rerun…` when warm); verify every reported id was requested (the `GuardAgainstAnUnfilteredRun` rule) |
| `OnTestUpdate` | the host's own reporter forwards `onTestCaseReady` / `onTestCaseResult` as notifications |
| `ProcessId`, `SampleWorkingSet`, `Kill` | the node process — the existing process-tree kill applies unchanged |

Then lanes, fresh-process retries, isolation, `StallAction.KillAndRetry`, memory sampling, the
ledger and everything `SupervisorRunPublisher` already posts come for free, and the reporter of
option A is not loaded in the worker (`BOBCAT_RUN_OWNER` says why: the supervisor owns the bracket).
`Supervisor.PartitionKey` must key on the module, because `WorkPlan.ClassOf` reads a .NET display
name. Factory: a `VitestWorkerFactory` beside `MtpWorkerFactory`.

**Cost**: the Supervisor gains a Node prerequisite for these suites (not a package dependency), and
there are two levels of parallelism — lanes, and vitest's own pool inside each lane. The first cut
should probably pin `maxWorkers: 1` per lane and let lanes be the parallelism, so stall and memory
attribution mean what they mean for .NET.

A cheaper **B′**: one cold `npx vitest run <files> --reporter=<A>` per attempt, filtered by
`file:line`. No warm host, no RPC, but no id selection either; worth measuring before building B.

### C. vitest tests as Bobcat specifications (long-term)

`scenario_started` / `scenario_finished` with steps, identity `{describe path}/{test name}`, and
Event Model bindings. vitest gives the channel — `context.annotate(message, type, attachment)` and
`recordArtifact` with a **declaration-merged `TestArtifactRegistry`**, so a custom `bobcat:step`
artifact type is first-class — but it needs a TypeScript step vocabulary and an identity rule pinned
against `MarkerSpecNaming`. Recorded so it isn't designed out; not proposed.

## Invariants that carry over

- **A run is never slowed or failed by the monitor** — per target, as `MonitorTargets` does it.
- **Indeterminate never reaches the wire; unmeasured is never zero** (null `DurationMs` on 4.x
  lanes, null RSS without sampling).
- **Pass-on-retry is never folded into a pass**, including vitest's own in-process retries.
- **Two copies of the wire records is a decision (#65), three should not be.** The SPA's
  `monitor-events.ts` is generated by `./build.sh UiContracts`; a TypeScript *publisher* should be
  generated from the same source rather than hand-written, or `ContractRoundTripTests` gains a
  sibling that covers it.

## Open questions

1. ~~**Is `TestCase.id` stable across processes and runs?**~~ **Answered by the spike:** it is
   `<file hash>_<position path>`, identical across runs of unchanged code, renumbered for every
   later sibling when a test is inserted. Good for a uid within a run (and B's retry); cross-run
   joins key on the display name, as the ledger already does.
2. ~~**The `State` word.**~~ **Answered by the spike:** `ForeignTestOutcome.From` is
   case-sensitive, so vitest's `passed` reads as Failed. A publisher must send MTP's spellings.
3. **Version floor**: 4.1 (tags) or 5 (`workerId`, `TestCase.logs()`)? The hooks are the same.
4. **Where the npm package lives and publishes from** — this repository (MIT, beside the publisher
   it mirrors) is the natural home.
5. **Does `bobcat run` learn to find a vitest project**, or is vitest supervision Supervisor-API and
   `GateDeclaration` only?

## Spikes

- **Option A — done, `spikes/vitest-reporter/` (2026-12-12).** A reporter that publishes to both
  critterstack and `bobcat ui` at once, run over a controlled sample suite and over
  `src/Bobcat.Ui.FrontEnd`'s 489 tests with no change to that suite. `findings.md` there has the
  results, including three gaps on the receiving side: per-test retries have no field on
  `test_finished`, skipped tests fold into the agent queries' `passed` count, and `failing-tests` /
  `run-status` name a forwarded test only by its uid.
- **Option B — not started.** A C# `IWorkerClient` in front of a vitest Node host.

## Discussion log

- **2026-12-11** — Opened as a longer-term research item. Nothing decided.
- **2026-12-12** — Option A spiked (`spikes/vitest-reporter/findings.md`). It works against both
  consoles unchanged; open questions 1 and 2 answered. Still nothing decided about shipping it.
