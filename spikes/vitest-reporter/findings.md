# Spike: a vitest reporter on the Bobcat monitor wire — findings

Option A of `design/vitest-supervision.md`, run 2026-12-12 against vitest **4.1.10** on Node 22.

## What is here

| | |
|---|---|
| `bobcat-reporter.ts` | The reporter (~420 lines). Mirrors `MonitorPublisher` (probe `/api/ping`, a queue per target, batches of 200, capacity 2000, drop under backpressure except the run bracket, give up after 3 failures, 2s flush ceiling) and `SupervisorRunPublisher` (`run_progress` at most once a second and at once when the failed count moves, `test_stalled` once per attempt). Reads `BOBCAT_MONITOR`, `BOBCAT_MONITOR_URL` (a list), `BOBCAT_RUN_ID`, `BOBCAT_RUN_OWNER`, `BOBCAT_RUN_TAG`, `BOBCAT_RUN_COMMAND(_FILE)`, `CLAUDE_CODE_SESSION_ID`, plus `BOBCAT_STALL_MS` / the `stallMs` option |
| `sample/` | Controlled cases: pass, assertion failure, thrown error, skip, todo, `test.each`, a test that passes on vitest's own retry, a 3s test against a 1.5s stall threshold |
| `recording-server.mjs` | A stand-in console that writes every ingested event to a JSONL file |
| `sample-run.jsonl` | One captured run of `sample/` (session id blanked) — the exact wire |

```bash
npm install --legacy-peer-deps
node recording-server.mjs 5599 events.jsonl &
BOBCAT_MONITOR_URL=http://localhost:5599 npx vitest run
# or straight at the consoles, against any vitest suite, with no change to it:
BOBCAT_MONITOR_URL="http://localhost:5525;http://localhost:5612" BOBCAT_RUN_TAG=x npx vitest run \
  --reporter=default --reporter=/abs/path/to/bobcat-reporter.ts
```

`npm install` without `--legacy-peer-deps` dies in npm's arborist (`Cannot read properties of null
(reading 'edgesOut')`, in `#loadPeerSet`) — vitest's many optional peers. Not ours, but a package
would need to say so or avoid it.

## It works end to end

- **Sample suite → recording server**: the full bracket, `test_started` / `test_finished` per test,
  `run_progress`, one `test_stalled` for the slow test at ~1.8s, `run_finished` with `passed 4,
  failed 2, passedOnRetry 1, skipped 2, exitCode 1`.
- **Both consoles at once** (`BOBCAT_MONITOR_URL` with critterstack on 5525 and a `bobcat ui` 1.2.7
  on 5612): both received the sample run and **`src/Bobcat.Ui.FrontEnd`'s own suite (489 tests)**,
  every test finished, no dropped events. critterstack resolved the repository slug
  (`JasperFx/bobcat`) from the reported checkout, and its `run_status` shows the stall and the
  progress heartbeat; `failing_tests` gives each failure's message.
- **No change to the suite under test**: the frontend ran with `--reporter=<path to a .ts file>`
  outside its root; vitest transforms it.
- The frontend's 22 failures are **not the reporter's**: they reproduce with `BOBCAT_MONITOR=0`. Its
  `node_modules` has `@jasperfx/event-model-vue` 0.16.0 where `package.json` declares 0.22.0.

## Answers to the design record's open questions

**1. Test id stability.** `TestCase.id` is `<hash of the file>_<position path>` (`1239287159_0_5_1`
is the second row of the sixth child of the first `describe`). Identical across runs of unchanged
code; **inserting one test renumbers every later sibling**, and moving the file changes the hash.
So: fine as a uid within a run (and for a supervisor's retry, option B, where the code cannot change
mid-run), wrong as a key across runs or across a watch-mode edit. Anything cross-run keys on the
display name — which the ledger already does since #730.

**2. The `State` word.** The receiver compares it case-sensitively: `ForeignTestOutcome.From` maps
`"Passed" or "Skipped"` to a pass and **everything else to Failed**. vitest's own `passed` would
paint every test red. The reporter sends MTP's spellings (`Passed` / `Failed` / `Skipped`; a test
still pending at its result is `Cancelled`). "The framework's own word, verbatim" is really "MTP's
words" — worth saying so on the record, or making the fold case-insensitive.

## What the spike found that the design record did not expect

1. **`onTestCaseReady` is not live for fast tests.** vitest batches task updates from the worker, so
   ready and result for a quick test arrive in the same batch, a millisecond apart, and the start
   time is the main process's receipt rather than the test's. Slow tests — the ones in-flight
   tracking exists for — do get a real early `test_started` (the 3s test's arrived ~2.9s before its
   result). `diagnostic().startTime` holds the true start if a `test_started` ever needs it.
2. **vitest's in-process retry is invisible per test.** `onTestCaseResult` fires once, after the
   retries, with `retryCount` and `flaky`. The run-level `passedOnRetry` is right, but the
   per-test pair has nowhere to say "passed on retry": critterstack's `counts` and `run_status`
   call the retried test a `CleanPass` and fold the two skipped tests into `passed` (7 passed, 0 on
   retry, where `run_finished` says 4 + 1 + 2 skipped). Synthesizing a failed attempt plus a
   `retry_scheduled` would invent timings vitest never reported; an additive `Attempts` (or
   `Retried`) on `TestFinished` is the honest fix, and the same gap would hit any foreign framework
   that retries in-process.
3. **The agent queries name a forwarded failure only by its uid.** `failing-tests` and
   `run-status` (`src/Bobcat.Ui/Agent/AgentQueries.cs`) carry `uid` with no `displayName`, so an
   agent is told `1239287159_0_1` failed. The display name is on the scenario already. This is not
   vitest-specific: a supervised xUnit uid is a hash too. **Fixed after the spike:** both queries
   now carry `displayName` for a forwarded test (null for a Bobcat scenario), pinned by
   `AgentQueriesTests.a_forwarded_test_is_named_by_its_display_name_not_only_its_uid`.
4. **`totalScenarios` is unknowable at `run_started`.** Only files are known; the count arrives as
   modules are collected, so the reporter grows `run_progress.total` instead. A cold
   `vitest list --json` first would cost a second collection.
5. **No lane on 4.x.** `Lane` stays null; v5's `TestModule.diagnostic().workerId` would supply one.

## Not covered

- `critterstack gate exec`: it needs a plan node, and the run correlated by `BOBCAT_RUN_TAG` exactly
  as `gate exec` would stamp it, so the evidence path is the same; not exercised.
- Watch mode (one run per `onTestRunStart`, so each rerun is a new run card — by design, untested).
- Vitest 5, browser mode, multi-project workspaces, a console that is slow rather than absent.
- Option B (the Supervisor driving a vitest Node host) — the next spike.
