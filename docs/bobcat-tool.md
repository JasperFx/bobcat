# The `bobcat` Tool

## Installing it

```bash
dotnet tool install -g Bobcat.Console     # first time
dotnet tool update -g Bobcat.Console      # after that
```

`bobcat` is a global .NET tool, and `Bobcat.Console` carries the whole free toolset in one package:
the run commands, the Event Model import, the resident runner, the [Bobcat UI](bobcat-ui.md) and
the queries over it. Most commands start, do their job and exit; `ui` is the one that stays up until
you stop it.

**It is an alternative to `dotnet test` for a spec project.** `dotnet test` still runs the project
and tells you pass or fail. `bobcat run` drives the same test host and shows you the
**specifications** it produced: the Given/When/Then tree, every step with its verdict and timing,
every table as a grid, and the reports a failure wrote. `bobcat preview` shows the specifications a
project declares **without running anything**, because the steps are known at build time.

Both below are real, over the Getting Started and Specifications with Code samples in
`src/Bobcat.Xunit.Samples`, narrowed to one feature each. `bobcat run` prints the specifications a
run produced, then the timing of where the run spent its time:

```
$ bobcat run src/Bobcat.Xunit.Samples --feature "Calculator, getting started"
Listing Bobcat.Xunit.Samples…
Running the selected specifications in Bobcat.Xunit.Samples…
Feature: Calculator, getting started
═════════════════════════════════════
  using sentences OK
  ─────────────────────────
    ✓ Given Start with 3
    ✓ When  Multiply by 2
    ✓ Then  The value should be 6 (3ms)
    ✓ And   Adding 2 to 3 should equal 5
  Succeeded with Rights: 4, Wrongs: 0, Errors: 0
  Duration: 10ms (steps 3ms)
1 specification(s) — all green
  Succeeded with Rights: 4, Wrongs: 0, Errors: 0
  Timing — 10ms measured across 1 scenario(s)
    • using sentences 10ms (100% of measured time) — steps 3ms, outside steps 7ms
    step The value should be {number} cost 3ms across 1 occurrence(s)
    step Start with {number} cost 0ms across 1 occurrence(s)
    step Multiply by {number} cost 0ms across 1 occurrence(s)
    lifecycle not measured -- fixture setup belongs to the test runner in the projected lane
All green in 0.6s · host log: /var/folders/…/bobcat-tool/Bobcat.Xunit.Samples.log
```

`bobcat preview` prints every specification with its steps and their values, read from the build with nothing run
([Reviewing Specifications](reviewing-specifications.md), bobcat#967). Each step helper's template is filled in from
the arguments the specification passes, and a vocabulary call (WolverineFx.Bobcat's `GivenEvents`, `WhenPosted`,
`ThenEvents`, …) reads from its `[StepText]` or, without one, from its name. A table written as a constant at the
call site is drawn as a grid under the step, and a list of values too long for the sentence moves to a grid as it does
at run time:

```
$ bobcat preview src/Bobcat.Console.SampleWeb.Specs
Feature: Greeting
  ○ greets two visitors in turn Greeting.cs:29
      Given a visitor named Grace
      When  the visitor is greeted
      Given a visitor named Ada
      When  the visitor is greeted
      Then  the greeting is Hello, Ada

3 specification(s), 9 step(s): 9 read from source (100%), 0 with an expression shown as written
Read from the build; nothing was run. Values in cyan; an expression in yellow is shown as written.
```

A build from a Bobcat generator before bobcat#967 carries no review, and `preview` falls back to asking the test host, which
knows only the templates.

## What do you want to do?

| You want to | Run |
|---|---|
| Run the specs and read them as specifications, not as a test log | `bobcat run`, or a bare `bobcat` in the spec project |
| See what a project specifies, values and all, before running it or with nothing to run it against | `bobcat preview`, `--html <file>`, `--docs <dir>`, or the Specifications tab of `bobcat ui` ([Reviewing Specifications](reviewing-specifications.md)) |
| See the steps a project can be written in before writing a new one, and which are unused or slow | `bobcat vocabulary`, `bobcat vocabulary --usage` |
| Run only what was red last time, or the same selection again | `bobcat run --failed`, `bobcat run --repeat` |
| Pick specifications from a menu | `bobcat pick` |
| Rerun on every change while you work | `bobcat watch` |
| Run one slice, chapter, domain or pattern of the Event Model | `bobcat run --slice …`, `--chapter …`, `--domain …`, `--pattern …` |
| Keep a JSON record of the run, with its schema, for CI or a coding agent | `bobcat run --results <dir>`, or `bobcat run --json` to stdout |
| Turn results files into one HTML page to open from a downloaded artifact | `bobcat run --html <file>`, `bobcat results-html <dir>` |
| Put the specifications, with their last result, in the documentation | `bobcat run --docs <dir>`, `bobcat results-docs <dir>` ([Living Documentation](living-docs.md)) |
| Retry what is allowed to be retried, or split the suite across worker processes | `bobcat run --retries N`, `bobcat run --workers N` |
| Watch runs live and see the Event Model coloured by them | `bobcat ui` |
| Keep an application's Event Model live in the UI as you edit it | `bobcat watch-event-model <project>` |
| Turn an eventmodelers.ai board into C# stubs and an `EventModelDefinition` | `bobcat import-event-model <board>` |
| Ask about a run or the model from a script or an agent, as JSON | `bobcat failing-tests`, `failing-spec`, `await-run`, `slice-coverage`, … |
| Let the UI's run buttons drive a suite | `bobcat resident <host>` |

## The commands

| | |
|---|---|
| **[`run`](#run-preview-pick-watch)** | build a spec project, run it, and show its specifications rather than its log. The default command |
| **[`preview`](#run-preview-pick-watch)** | show a spec project's specifications without running them |
| **[`pick`](#run-preview-pick-watch)** | choose specifications from a menu, then run them |
| **[`watch`](#run-preview-pick-watch)** | run a spec project, and again whenever its source changes |
| **[`soak`](#soak)** | run chosen specifications many times with retries off, and report how often each one fails, how, and how sure that figure is |
| **[`flakiness`](#flakiness)** | read a test ledger file: each specification's retry history beside its latest soak |
| **[`vocabulary`](#vocabulary)** | list the step helpers a spec project can call: its own and its references', with their text, keyword, parameters and class; `--usage` adds calls, specs and p95 |
| **[`import-event-model`](#import-event-model)** | convert an eventmodelers.ai board export into **C#**: stub records and an `EventModelDefinition` per chapter (specifications per example moved to a Wolverine-side command in 1.0.0-rc.2) |
| **[`results-html`](#results-page)** | write the self-contained HTML results page from results files already written |
| **[`results-docs`](living-docs.md#results-docs)** | write living documentation — Markdown per specification, indexes, the `<bobcat-spec>` web component — from results files already written |
| **[`results-schema`](#results-file)** | print or write the JSON Schema of the results file |
| **[`resident`](#resident)** | keep a suite whose process Bobcat does not own available to a run console, running the specifications the console asks for |
| **[`ui`](bobcat-ui.md)** | serve the [Bobcat UI](bobcat-ui.md) -- the live run board and the Event Model canvas -- on 5525 and open it in the browser, until Ctrl+C |
| **[`watch-event-model`](bobcat-ui.md#getting-a-model-onto-it)** | keep an application's Event Model live in the Bobcat UI as you edit it, starting a UI if none is running |
| **[`list-runs`](agent-queries.md)**, **`run-status`**, **`failing-tests`**, **`failing-spec`**, **`flaky-ledger`**, **`await-run`**, **`export-run`** | read the runs a running Bobcat UI holds, as JSON -- see [Querying Runs from the Command Line](agent-queries.md); `export-run` also writes CTRF, JUnit or Cucumber Messages |
| **[`event-model`](agent-queries.md)**, **`slice-coverage`** | read the Event Model a running Bobcat UI holds, and what of it is untested, as JSON |

::: tip The UI came back
The run board and the Event Model canvas lived in [Stoat](https://github.com/JasperFx/stoat) from
2026-09-18 and returned to Bobcat as `bobcat ui` in October 2026
([#524](https://github.com/JasperFx/bobcat/issues/524)). Runs publish to it exactly as they always
have; see [What a Run Publishes](monitor-design.md).
:::

## `run`, `preview`, `pick`, `watch` {#run-preview-pick-watch}

```bash
bobcat                                  # run the spec project found from the current directory
bobcat run src/CritterCrush.Specs --feature Booking
bobcat preview
bobcat pick
bobcat watch --scenario "home check"
```

Each takes the spec project (a `.csproj`, or a directory holding one; found from the current
directory when omitted), builds it, and drives its test host. The host's own output goes to a file
and the terminal gets the Feature / scenario / step tree. `watch` reruns on every change to the spec
project or anything it references: Enter reruns, `p` picks, `a` goes back to everything, `q` quits.
It tells a running `bobcat ui` how each rebuild went (`POST /api/build-status`, to every console
`BOBCAT_MONITOR_URL` names), so a build that fails shows on the board with its compiler errors
instead of leaving the last green run in view.

| Flag | What it does |
|---|---|
| `--framework <tfm>` | the target framework to run; the newest the project targets by default |
| `--configuration <name>` | the build configuration; `Debug` by default |
| `--feature <text>` | only features whose title contains this, case-insensitive; repeatable (`run`, `watch`, `preview`) |
| `--scenario <text>` | only scenarios whose title contains this, case-insensitive; repeatable (`run`, `watch`, `preview`) |
| `--slice <name>` | only specifications bound to this Event Model slice; repeatable (`run`, `watch`, `preview`) |
| `--chapter <name>` | only specifications whose slice is in this chapter; repeatable (`run`, `watch`, `preview`) |
| `--domain <name>` | only specifications whose slice is in this domain; repeatable (`run`, `watch`, `preview`) |
| `--pattern <name>` | only specifications whose slice has this pattern (`Command`, `View`, `Query`, `Automation`, `Translation`); repeatable (`run`, `watch`, `preview`) |
| `--rule <text>` | only specifications claiming this Example Mapping rule, by its exact text (`run`, `watch`, `preview`; see [below](#selecting-by-coordinates)) |
| `--trait <Name=Value>` | only specifications with this trait: a framework trait or property, or `Slice`/`Chapter`/`Domain`/`Pattern`/`Rule`; repeatable (`run`, `watch`) |
| `--no-build` | use the last build as it is |
| `--results <dir>` | write the run's JSON results file, and its schema, into this directory (not `preview`) |
| `--html <file>` | also write the run as one self-contained [HTML results page](#results-page). With `preview`, the [review](reviewing-specifications.md#in-the-bobcat-ui-and-as-one-page) as one page, with nothing run |
| `--docs <dir>` | also write the run as [living documentation](living-docs.md): Markdown per specification, indexes, the `<bobcat-spec>` web component. With `preview`, the [review](reviewing-specifications.md#markdown-and-json) as `specifications.md`, with nothing run |
| `--json` | print the results file on standard output instead of the rendered tree; every other line goes to standard error (`run`, `pick`). With `preview`, the [review document](reviewing-specifications.md#markdown-and-json) |
| `--tree` | draw specifications that start from the same Given as [branches under it](reviewing-specifications.md#tree) (`preview`) |
| `--verbose` | write every scenario's reports, passing ones too, on every surface: console, results file, wire (not `preview`) |
| `--failed` | run only the specifications that failed or errored last time (`run`; see below) |
| `--repeat` | run the last run's selection again, with its flags (`run`; see below) |
| `--retries <N>` | supervised: retry a failed specification up to N times, if it has a `Retry` trait or a recovery hint (`run`; see below) |
| `--workers <N>` | supervised: run on N worker processes, partitioned by test class (`run`) |
| `--stall <duration>` | supervised: name a specification in flight longer than this, `90s`/`5m`/`1h`; 5 minutes by default (`run`) |
| `--stall-action <action>` | supervised: what a stall does, `report` (default), `kill-and-retry` or `abort` (`run`) |
| `--order <order>` | supervised: `declared` (default) or `random`, which shuffles the test classes and deals them over the lanes, never the tests inside a class (`run`; see below) |
| `--seed <N>` | supervised: the seed a random order is reproduced from; needs `--order random` (`run`) |
| `--shard <i/n>` | supervised: run leg `i` of `n` when the suite is split across machines; the legs are disjoint and together run everything (`run`; see below) |
| `--counts <file>` | supervised: fail when the suite finds fewer tests, or skips more, than this file says; `--record-counts` writes it (`run`; see [below](#counts)) |
| `--ledger <file>` | supervised: a test ledger whose durations balance the lanes and the `--shard` legs; read, never written (`run`) |
| `--distribution <how>` | supervised: `eager` (default) deals each worker its classes up front; `lazy` has each worker pull the next class from a longest-first queue when it is idle (`run`; see below) |

**No short flag means two things.** `-f` would have been `--framework`, `--feature` and `--failed`;
`-r` `--repeat`, `--retries` and `--results`; `-s` `--stall`, `--stall-action`, `--scenario` and
`--slice`; `-c` `--configuration` and `--chapter`; `-d` `--domain` and `--docs`. Every flag that collided is long-only, and a short
alias exists only where it is unique within its command: `-w` (`--workers`), `-d` (`--domain`), `-p`
(`--pattern`), `-t` (`--trait`), `-n` (`--no-build`), `-j` (`--json`), `-v` (`--verbose`), `-h`
(`--html`). A test in the repository fails on a new collision.

### Rerunning what failed: `--failed` and `--repeat` {#failed-repeat}

```bash
bobcat run                       # 3 of 40 red
bobcat run --failed              # only those 3, by identity
bobcat run --failed              # after a fix: whatever is still red
bobcat run --repeat              # the last run's selection and flags again
```

**Every `bobcat run` writes `obj/bobcat/last-run.json`** in the spec project, with or without
`--results`: the failed identities, the selection it ran (identities, empty for everything), its
framework, configuration, `--results`, `--html`, `--docs`, `--json`, `--verbose` and supervision flags, the host's exit code, a timestamp
and the `seed` of a `--order random` run (null otherwise). `obj/` is git-ignored and
`dotnet clean` removes it.

- **`--failed`** runs the specifications whose scenario did not succeed — failed or errored — by
  their `{Feature}/{Scenario}` identity, with the flags given now. The rerun is itself the last run,
  so repeating `--failed` narrows to what is still red.
- **`--repeat`** replays the last run's selection, framework, configuration, `--results`, `--html`,
  `--docs`, `--json` and `--verbose`. A `--framework`/`--results`/`--html`/`--docs` given beside it wins; `--json`/`--verbose` add to the
  recorded ones. It always builds unless `--no-build` is given now.
- **A specification renamed or deleted since is refused by name**, and nothing runs: a rerun that
  quietly dropped it would read as green. Start over with a plain `bobcat run`.
- **A broken `AnyHistory` rule replays its seed** <Badge type="tip" text="1.7.0" />: both flags start each
  rule that broke from the seed it broke on, so the same history is checked first. An explicit
  `BOBCAT_HISTORY_SEED` still wins. See [Replaying a failure](any-history.md#replaying-a-failure).
- **Nothing failed last time:** `--failed` says so and exits 0. **No last run**, or a last run whose
  host died before writing results (so nothing is known about what failed): refused, exit 1.
- Neither combines with `--feature`/`--scenario` or the coordinate flags (`--slice`, `--chapter`,
  `--domain`, `--pattern`, `--trait`), nor with each other. A run selected by coordinates is
  repeated as the identities it resolved to.

### Supervised runs: `--retries`, `--workers`, `--stall`, `--order`, `--shard`, `--distribution` {#supervised}

```bash
bobcat run --retries 2                        # retry what is allowed to be retried, twice at most
bobcat run --workers 4                        # four worker processes, one test class per lane
bobcat run --stall 2m --stall-action kill-and-retry
bobcat run --failed --retries 2 --results artifacts/bobcat
bobcat run --order random                     # the classes in a shuffled order; prints the seed
bobcat run --order random --seed 1234567      # that order again
bobcat run --shard 2/4 --ledger artifacts/ledger/ledger.json   # leg 2 of a suite split four ways
bobcat run --workers 4 --distribution lazy    # each worker pulls the next class when it is idle
```

**Any of `--retries`, `--workers`, `--stall`, `--stall-action`, `--order`, `--seed`, `--shard`,
`--ledger`, `--distribution` or `--counts` makes the run supervised** (bobcat#546): the same test host, driven as worker processes by Bobcat's supervisor,
the thing a hand-written `Supervisor` host does in C#. Without any of them `bobcat run` is exactly
the plain run. `--results`, `--verbose` and every selection flag work on both.

- **`--retries N` is a ceiling, not a switch.** A specification is retried only when it carries a
  `Retry` trait (`[Trait("Retry", "2")]`) or a recovery hint (`[ClearsOnRetry(typeof(TimeoutException))]`)
  that matches the failure. Without either, a failure is reported once, `--retries` or not:
  retrying every failure would make flaky indistinguishable from broken. A `SpecCatastrophicException`
  is never retried and aborts the run. A `Retry` trait's retry runs alone in a fresh process;
  `[Trait("RetryWarm", "true")]` retries in the same process instead.
- **A pass on retry exits 0 and is reported apart**: the report after the specifications lists
  "Passed on retry (not clean passes)" and the quarantine candidates. Each pass on retry says what
  its failed attempt failed with (`first failed with System.TimeoutException: … (attempt 1)`), which
  is the evidence for keeping it on retries or treating it as a bug. `--failed` does not count it:
  the last verdict for a specification is the one that counts.
- **`--workers N`** runs N lanes, each a worker process, partitioned by test class, never by test:
  a class's fixtures and static state stay in one process. Classes that share a database still
  collide; give each lane its own database before raising it, using [the lane number](#lane).
- **There is no default per-specification timeout**; that is the test framework's job. A supervised
  run instead **names** a specification that has been in flight for 5 minutes (`--stall` changes
  that) in a "Stalled" section of the report, and does nothing else unless `--stall-action` says
  `kill-and-retry` (kill the worker, run the stalled specification once more alone, resume the rest)
  or `abort` (stop the run).
- **The tool exits 0 when everything passed, on retry included**, and non-zero otherwise. The last
  line tells a failure ("Specifications failed") from a run that was aborted or whose worker died
  ("never established"); `obj/bobcat/last-run.json` records the supervisor's exit code (1 failed,
  2 aborted or unknown).
- Each worker renders its own specifications, so a specification retried in a fresh process is shown
  once per attempt; the report says which attempt counted. The supervisor's own log is named on the
  last line.
- **`--order random` shuffles the test classes, never the tests inside one** (bobcat#578). It is
  for finding coupling *between* classes — a `static int` schema counter, a table one class leaves
  behind for the next — which a declared order hides because the same classes always share a
  process in the same sequence. The classes are sorted, shuffled with the seed and dealt
  round-robin over the lanes, and each lane runs them one class at a time in that order, so with
  one worker the order is still the seed's. The run prints `Order: random, seed N` at the top and
  in the report, every worker's results file carries `run.order` and `run.seed`, and
  `obj/bobcat/last-run.json` records the seed, so `--repeat` — or `--order random --seed N` on any
  machine — runs the same order. A random run is slower than the declared one: nothing balances the
  lanes, and that is the point. `--seed` without `--order random` is refused; the seed is the same
  sequence on every machine and every .NET version, by Bobcat's own generator.
- **`--shard i/n` runs one leg of a suite split across machines** (bobcat#576). Each CI job in a
  matrix runs `--shard 1/4` … `--shard 4/4`; the test classes are balanced over the four legs the
  way `--workers` balances lanes (longest first, from the ledger's durations, by test count when
  there are none), so the legs never run a class twice and never drop one. Each leg computes its own
  share without talking to the others, so **every leg must see the same tests and the same ledger**:
  give them the same selection flags and the same `--ledger` file (one downloaded artifact, not each
  job's own). With different ledgers two legs can disagree, and a class can run twice or not at all.
  The report says what the leg took, `Shard 2/4: 17 of 68 class(es) (230 of 912 test(s)), estimated
  3m10s of 12m40s (Known durations matched 910/912 test(s))`, or "legs balanced by test count" with
  no estimate. A leg with more legs than classes has nothing to run and passes. Inside a leg the
  ordinary lanes apply, so `--workers` and `--order random` combine with it: the shard is taken
  first, then the leg's classes are ordered. A shard is not a lane: lanes share one machine's run,
  legs are separate runs. Each leg's results files carry `run.shard`; point `bobcat results-html` at
  all the legs' `--results` directories to see the whole suite on one page.
  `--shard` is refused with `--failed` (that leg's failures already ran on one leg; run `--failed`
  alone there) and with `--repeat` (which replays the shard it recorded). A malformed or out-of-range
  value is refused by name: `--shard '0/4': the leg must be between 1 and 4; legs are numbered from 1.`
- **`--ledger <file>` balances on recorded durations.** It reads a `TestLedger` file (the CI
  artifact [Parallel-ready suites](parallel-ready-suites.md#durations-from-the-last-run-the-ledger-as-a-ci-artifact)
  describes) and never writes it. A missing file is a first run: `No ledger at … yet: balanced by
  test count.` An unreadable one stops the run, because a leg that quietly balanced by count while the
  others used the ledger would split the suite differently.
- **`--distribution lazy` hands out the test classes as the workers become free** (bobcat#577).
  The default, `eager`, deals every worker its share of the classes before anything runs, balanced
  longest first on the ledger's durations (or on test counts without one), and gives each worker its
  share as one request. When the estimates are wrong, which is every first run and any ledger from a
  faster machine, one worker finishes late while the others sit idle. Under `lazy` the classes wait
  in one queue, longest first, and each worker pulls the next as soon as it is free, one request per
  class into its one long-lived process, so the workers finish close together without a ledger. A
  class is never split either way, and each worker is still one process for the whole run.
  The price: **which classes share a process now depends on timing**, so two lazy runs of the same
  suite can put different classes side by side. That surfaces coupling between classes, but not
  reproducibly. A coupling a lazy run finds is reproduced with `--order random --seed N`, not by
  running lazy again. What stays fixed: results are recorded in the order classes left the queue, not
  the order they finished, so the report does not depend on which worker won a race; a retry in the
  same process goes back to the worker that ran that class; and a worker killed over a stall takes
  only its own class with it, then the lane starts a fresh worker and keeps pulling. The run prints
  `Distribution: lazy (…)` at the top and in the report, whose lane section says the lanes were
  pulled rather than planned; each worker's results file carries `run.distribution: "lazy"`, and
  `--repeat` runs lazy again. With `--order random` the queue is shuffled by the seed instead of
  longest first; with `--shard` the queue is the leg's classes. A lazy run writes one results file
  per class, as a random order does. An unknown value is refused:
  `--distribution 'x' is not one of eager, lazy.`
- **`--json` is refused** for a supervised run: it writes one results file per worker request, so
  there is no single file to print. Use `--results <dir>`.
- `--repeat` replays the supervision flags with the rest, the seed, the shard, the ledger and the distribution included.

### The lane number: `BOBCAT_LANE` <Badge type="tip" text="1.6.0" /> {#lane}

Each worker a supervised run starts is told its lane: the `BOBCAT_LANE` environment variable holds its
number, from 0 to N-1 for `--workers N`, and `Bobcat.Runtime.WorkerLane.Current` reads it, or gives null
when nothing supervised the process. So a suite can give each lane its own database, schema or port:

<<< ../src/Bobcat.Xunit.Samples/Specs/LaneSpecs.cs#database-per-lane{cs}

A discovery, isolated or recycled worker is lane 0, because it never runs while the lanes do, so a suite
needs as many databases as workers asked for. `bobcat soak --workers N` sets it the same way. A host of
your own sets it too, under its `EnvironmentFor`, which wins if it sets `BOBCAT_LANE` itself.

### A suite that quietly stopped testing: `--counts` <Badge type="tip" text="1.6.0" /> {#counts}

A green run says the tests it ran passed. A stale filter, a fixture that gave up or a class nobody compiles
any more takes tests away and leaves the build green. `--counts` compares the run with numbers you keep in
the repository:

```bash
bobcat run --counts test-counts.json --record-counts   # write the numbers, once, and commit the file
bobcat run --counts test-counts.json                   # every build after that
```

```
COUNTS FAILED: Shop.Specs.net10.0 discovered 912 → 852 (60 fewer), against the record at /src/test-counts.json. If that was intended, record the new counts and commit the file.
```

- **It fails when fewer tests are discovered, or more are skipped, than recorded**, or when no test ran at
  all. The tool then exits non-zero, though every test passed. There is no tolerance: a test you delete on
  purpose is recorded in the same commit, where a reviewer sees the number move.
- **More tests, or fewer skipped, pass**, and the line says to record them. Until you do, that many can be
  lost again unnoticed.
- **A record that is missing, unreadable or has nothing for this suite is a failure**, found before anything is
  built, so a mistyped path can't read as a pass.
- **It is about the whole suite**, so it is refused with `--failed` and with every selection flag
  (`--feature`, `--trait`, ...).
- **One file holds any number of suites**, each under `{project}.{framework}`. It is the shape a gate's
  own [count record](local-gates.md#suites-that-stopped-testing) has, but a gate's belongs to one machine
  and moves by itself, so don't point both at one file.
- **Record where you check.** A suite that skips tests when a service or a tool is missing skips a different
  number on a laptop than in CI. When they differ, let CI's own output give you the numbers and edit the file.
- **With `--shard`**, every leg checks the discovered count of the whole suite, since a leg's own share moves
  whenever the legs are balanced again. Skipped tests are only seen by the leg that skipped them, so a rise there can
  go unseen. A leg can't record.
- A run that was aborted is not checked, and one with unknown results is not recorded: its own exit code
  says what happened. A run with failing tests can still be recorded.
- `--repeat` checks against the same file again; it never records on its own.

In a supervisor host of your own it is [`CountCheck`](tutorials/continuous-integration.md#count-check-host).

### The results file {#results-file}

A run asked for one writes **one JSON file per run** holding every scenario it finished: the
specification identity (`{Feature}/{Scenario}`), the verdict, every step with its status, timing,
logs and cells (`expected` / `actual` / `note`, or `value` for an input), the `helper` it ran
(the id [`bobcat vocabulary`](#vocabulary) lists it under), set-verification grids,
the [`rule`](marker-steps.md#rule) it claims, its [`description`](marker-steps.md#description) and the name of the
`examples` table a row came from, the reports the visibility rule lets through, and the suite's timing block. It is the artifact a CI
job archives and an agent reads when no console was running; TRX knows nothing about steps or cells.

```bash
bobcat run --results artifacts/bobcat                 # the tree as usual, plus the file
bobcat run --json | jq '.scenarios[] | select(.succeeded | not) | .id'
BOBCAT_RESULTS=artifacts/bobcat dotnet test           # the same file from plain dotnet test
```

- **`BOBCAT_RESULTS=<dir>`** is the switch; the flags only set it for the host they launch, so any
  runner (xUnit, TUnit, NUnit, MSTest) writes the file under plain `dotnet test`. Unset writes
  nothing.
- The file is `<suite>-<runId>.json`. A second file for the same run id (supervised workers share
  `BOBCAT_RUN_ID`) is `-2`, `-3`, never an overwrite. A warm process writes one per run request.
- Scenarios are ordered by feature, then title, so two runs of one suite diff cleanly. A skipped
  test is not in the file: it asserted nothing.
- **It has a JSON Schema** — `bobcat-results-1.0.schema.json`, generated from the records the file
  is written from, shipped in the `Bobcat` package under `schemas/`, and written beside every
  results file. The file's `$schema` names it, so an archived artifact validates offline.
  `bobcat results-schema` prints it (`--out <dir>` writes it). `schemaVersion` moves only for a
  breaking change; new optional fields keep it. `bobcat results-schema --baseline
  <bobcat-results-<version>.schema.json>` compares this tool's schema with an older one and fails on
  a breaking change (a removed property, a changed type, a newly required property) unless the
  schema version moved.
- A passing scenario's reports are in the file only with `--verbose` / `BOBCAT_VERBOSE_REPORTS=1`,
  the same rule as the console and the wire.
- Writing it never fails a run: a directory that cannot be written is one line on standard error.

### The HTML results page {#results-page}

One run as **one HTML file**, for CI to archive and for someone to open later from disk or a
downloaded artifact. There is no server behind it and
it fetches nothing: the page's script, its styles and the run's results are all inside the file.
It is an archive, not a console; watching a run live is [`bobcat ui`](bobcat-ui.md)'s job.

![The HTML results page of a Bobcat.Xunit.Samples run: the run's header and counts, the failing-only filter, and the scenarios by feature, a failed one open on its steps](/images/bobcat-ui-results-page.png)

```bash
bobcat run --html artifacts/bobcat/results.html                 # the run, as a page
bobcat run --results artifacts/bobcat --html artifacts/bobcat/results.html   # with its attachments
BOBCAT_RESULTS=artifacts/bobcat dotnet test                      # plain dotnet test, then:
bobcat results-html artifacts/bobcat                             # artifacts/bobcat/results.html
```

- **Opt-in only.** Nothing writes a page by default. `--html <file>` asks `bobcat run` (and `pick`,
  `watch`) for one; **`bobcat results-html <files or directories> [--out <file>]`** writes one from
  results files already written — a plain `dotnet test` with `BOBCAT_RESULTS`, a supervised run's
  one file per worker, a CI artifact downloaded later. Every results file it is given goes on one
  page, counted together — so a supervised run's retried specification is there once per attempt.
  With no `--out` the page is `results.html` in the first directory given.
- **It renders a scenario exactly as `bobcat ui` does**: the same Vue components, built into the
  tool, show the narrative, each step's cells and grids, missing and extra rows, steps the run
  never reached, exceptions, logs and reports. Failing scenarios start open; a filter narrows to
  the failing ones or by name. A failing Acceptance specification is shown as not yet passing,
  never as a failure.
- **The page is built from the results file**, so what the file leaves out the page cannot show: a
  passing scenario's reports need `--verbose`, and an exception carries its type and message but
  no stack.
- **Attachments stay files.** A screenshot is drawn inline under the step that took it, from the
  results directory, through a link relative to the page — keep the page and the results
  directory together when you archive them. `bobcat run --html` without `--results` writes its
  results to a temporary directory it deletes, so that page names the attachments and links none.
- **Writing it never fails a run**: the specifications decide the exit code. A tool built from
  source without `-p:EmbedFrontend=true` has no page to write and says so; the packed tool always
  has it.
- **One specification at a time:** `results.html?spec=<identity>` (URL-encoded `{Feature}/{Scenario}`,
  or `#spec=`) renders only that specification, open, without the header or the filter bar — the
  form a documentation page embeds in an iframe. See [Living Documentation](living-docs.md), which
  also covers the Markdown pages (`bobcat run --docs`, `bobcat results-docs`) and the `<bobcat-spec>`
  web component written from the same results files.

### Selecting by Event Model coordinates {#selecting-by-coordinates}

```bash
bobcat run --slice "Deposit funds"
bobcat run --chapter "Money in" --pattern Command
bobcat watch --slice "Deposit funds" --slice "Withdraw funds"
bobcat run --trait Category=Slow
```

The spec-driven loop works slice by slice, so a run can be narrowed to a slice, a chapter, a domain
or a pattern (bobcat#573). **A repeated flag ORs and different flags AND**, so `--slice A --slice B
--pattern View` means "slice A or B, and a View". There is no expression language and no NOT.
`--feature` and `--scenario` narrow further on top. Several values may also follow one flag
(`--slice A B`), and the two forms mix.

The coordinates come from the suite's [spec manifest](spec-identities.md#what-a-suite-says-it-specifies).
Each entry carries the slice the generator folded the specification into, and that slice's chapter,
domain and pattern. These are the values the Event Model descriptor gets: the slice from
`[BobcatSpec]`/`[BobcatSlice]` (or the feature title for a spec with vocabulary roles and no
binding, or its command's name when the feature's unbound specs make different acts), the chapter and
domain the slice's first specification declared, and the pattern as declared or **as derived**. A spec
whose act sends a command is `Command` even though nothing says so (`Automation` when what it receives is an
event another spec emits or arranges); one whose act names no command is `Command` when the act is an HTTP
write and has no pattern otherwise. A spec on no slice (BOBCAT041) has no coordinates. The selection becomes a method filter, the same as `--feature`.

Values match **whole, ignoring case**, and never as a substring: `--slice Deposit` does not also run
"Deposit refund". A value no specification has is **refused by name**, and the message lists the
values that exist:

```
Refused: No specification is bound to the slice 'Withdraw funds'. The slices with specifications are: AccountSummary, Deposit funds.
```

The run never goes ahead with nothing selected, because a filter that matches nothing runs nothing
and reads as green. A combination that each value exists for but no specification satisfies is
refused the same way ("each of those exists, but never together").

**It is *not* that the slice is misspelled when** the spec binds its slice through a named constant
(`SliceName = MySlices.Deposit`). The generator reads only a literal or `typeof(...)` there, the same
as for the Event Model, so such a spec has no coordinates. Write the literal, or bind by type.

`--trait Name=Value` matches the traits the test declares (xUnit `[Trait]`, TUnit and NUnit
`[Property]`, NUnit `[Category]`, MSTest `[TestProperty]`/`[TestCategory]`, on the method, class or
assembly) and the coordinates under the names `Slice`, `Chapter`, `Domain`, `Pattern` and `Rule`. So
`--trait Slice=X` means what `dotnet test --filter-trait "Slice=X"` means.

**`--rule` selects by the Example Mapping rule a specification claims** (bobcat#575), with
[`Rule = "…"`](marker-steps.md#rule) or its class's default:

```bash
bobcat run --rule "An appointment is confirmed at most once"
bobcat run --slice ConfirmAppointment --rule "An appointment is confirmed at most once" "A cancelled appointment cannot be confirmed"
```

Unlike the other coordinates, a rule is the specification's own claim, not its slice's, and it matches the way the
model matches it: **trimmed, then exact, case included** (JasperFx's `RuleDescriptor.SameText`). A rule is a sentence
the model and the specs agree on by its text, so a `--rule` that differs from every claim only in case is a
different rule, and it is refused by name with the rules that are claimed:

```
Refused: No specification claims the rule "an appointment is confirmed at most once". The rules specifications claim are: "An appointment is confirmed at most once".
```

Quote the rule, since it has spaces. Several rules go after one flag or in a repeated one, as for every coordinate.

### The same coordinates as platform traits

The runner adapters project the same values onto the tests (the four coordinates, and `Rule` for a
specification that claims one), so a plain `dotnet test`, IDE
grouping, TRX and the supervisor's discovery see them with no Bobcat tool involved. They read the
same generated binding the manifest is written from, so the two cannot disagree. A coordinate that
is null (no chapter, a pattern nothing can tell) is left off rather than projected as an empty value.

| Framework | Projected as | Filter |
|---|---|---|
| xUnit v3 | traits from `[BobcatSpec]` (an `ITraitAttribute`) | `dotnet test --filter-trait "Slice=Deposit funds"` |
| TUnit | properties, added at discovery by `[BobcatScenario]` | `--treenode-filter "/*/*/*/*[Slice=Deposit funds]"` |
| NUnit | properties, from `[BobcatScenario]` (`IApplyToTest`) | `--filter "Slice~Deposit"` |
| MSTest | not projected | none yet: `bobcat run --slice` refuses NUnit and MSTest suites too |

- **xUnit: only `[BobcatSpec]` carries them**, not `[Fact]` + `[BobcatScenario]`. xUnit asks a trait
  attribute for its traits without saying which method it is on, so the attribute finds its method
  by the source location the compiler stamped on it.
- **NUnit: on a class-level `[BobcatScenario]`, the fixture gets only the coordinates every bound
  test in the class shares.** NUnit applies a fixture's attributes before it builds the fixture's
  tests, so there is no test to stamp yet. NUnit's filters match a test through its fixture, so
  "one class, one slice" selects as expected. For each test's own coordinates in a mixed class,
  put `[BobcatScenario]` on the methods.
- **MSTest: not projected.** `Bobcat.MSTest` references no MSTest assembly, and its hooks run when
  a test runs, which is too late for a discovery-time filter. `bobcat run`'s coordinate flags don't
  cover it either: running an NUnit or MSTest suite by identity is refused until a filter spelling
  has been verified against a real host.

## `soak` {#soak}

How often does this specification fail? One red run in CI can't say, and neither can one green rerun.
`bobcat soak` runs the specifications you choose many times, **with retries off**, and reports a rate.

```bash
bobcat soak --failed                                 # what the last `bobcat run` left red, 100 times each
bobcat soak --scenario "confirms the order" --times 200
bobcat soak --feature Shipping --fresh               # a new process for every repetition
bobcat soak --feature Shipping --workers 4           # repetitions shared between four processes
bobcat soak --failed --for 10m --stop-after 5        # ten minutes at most; five failures is enough
bobcat soak --slice ShipOrder --json                 # the report as JSON on standard output
```

Below, a specification that fails only on its first run, from this repository's own test worker:

```
$ bobcat soak src/Bobcat.Supervisor.ProjectedWorker --scenario "flaky until" --times 50
Soak: 1 test(s), 50 repetition(s) asked for, serial in one process, retries off, 3.5s

  Bobcat.Supervisor.ProjectedWorker.Fussy.flaky_until_second_attempt
    1 of 50 runs failed (2%, 95% range 0.4% to 10.5%)
    x1 System.InvalidOperationException : flaky: attempt 1
      repetition 1
    median 1ms, p95 2ms, slowest 140ms (repetition 1)

One line each, to paste beside a Retry trait or to justify removing one:
  Bobcat.Supervisor.ProjectedWorker.Fussy.flaky_until_second_attempt
    // Soaked 2026-12-26 at 4e699a9d: 1 of 50 runs failed (2%, 95% range 0.4% to 10.5%), serial in one process; System.InvalidOperationException x1
```

### Choosing what to soak

The selection flags are `bobcat run`'s: `--feature`, `--scenario`, `--slice`, `--chapter`, `--domain`,
`--pattern`, `--rule`, `--trait`, or `--failed` for what the last run left red. One of them is
required, because a bare `bobcat soak` would be the whole suite a hundred times over. A soak doesn't
write `last-run.json`, so `--failed` still means the last `bobcat run` afterwards.

### Serial, fresh or parallel {#soak-modes}

Each **repetition** runs every selected specification once.

| | What it finds |
|---|---|
| serial, the default | races and timeouts, and a specification that its own leftovers break: a static, a table nobody truncates, a port still held |
| `--fresh` | the same without leftovers in memory, because each repetition gets a new process. Slower: every repetition pays for the start. Fails serially but not here? State in the process is the cause |
| `--workers N` | failures under load. The repetitions are shared, not multiplied: `--times 100 --workers 4` is still 100 runs of each specification |
| `--interleaved` <Badge type="tip" text="1.6.0" /> | a specification that another one breaks. [Below](#soak-interleaved) |

::: warning A failure only a parallel soak finds may be the soak's own doing
With `--workers`, a specification runs **against copies of itself**, which an ordinary run never
does. If the workers share a database, a queue or a port, the copies can collide. Give each worker
its own first, or treat a parallel-only failure as unproven until a serial soak shows it too.
Each worker is told its lane in `BOBCAT_LANE` <Badge type="tip" text="1.6.0" />, so a suite can name
a database per lane from it ([the lane number](#lane)), or a [host of your own](#soak-from-code) can.
:::

A specification with an `Isolated` trait is always soaked by itself, one at a time and in a fresh
process, after the others.

### Interleaved: among the rest of the suite <Badge type="tip" text="1.6.0" /> {#soak-interleaved}

A specification that passes on its own and fails in a full run is usually being broken by another one
that ran before it in the same process. `--interleaved` runs each repetition alongside 20 of the suite's other
specifications. A fresh sample is drawn every time and shuffled together with the selected specifications,
all in one process. `--neighbours K` takes K instead of 20 (and turns the mode on by itself).

```bash
bobcat soak --scenario "ships the order" --times 200 --interleaved
bobcat soak --scenario "ships the order" --times 200 --neighbours 50 --seed 1234   # replay a soak's draw
```

- **Only the selected specifications count.** The neighbours' verdicts are not reported, and a failing
  neighbour changes no rate.
- **A failure names the neighbour that failed just before it**, the nearest one in that repetition, with
  how many of the failures it preceded: `3 of 4 just after a neighbour failed: Billing.refund_a_paid_order`.
  That is a lead, not a proof. Soak the two together to check it.
- **The seed is printed** (`Interleaved: 20 of 140 other test(s) in every repetition, not counted; seed 1234
  (--seed 1234 replays it)`), and `--seed` draws the same neighbours for every repetition again, as long
  as the suite and the selection are the same. The JSON report carries `neighbours`, `neighbourPool` and
  `seed`, and each failure's `failedNeighbours`.
- The neighbours come from everything the test project has besides the selection. A specification
  marked `Isolated` is never a neighbour, and one selected for the soak still runs alone.
- It combines with `--workers` and `--fresh`. In the ledger its mode is `interleaved`.

### Reading the range {#soak-range}

The rate is what happened; the **95% range** is what it says about the true rate. It matters most when
nothing failed:

| No failures in | The true failure rate could still be up to |
|---|---|
| 20 runs | 16.1% |
| 100 runs | 3.7% |
| 200 runs | 1.9% |
| 500 runs | 0.8% |

So twenty green reruns are not evidence of a fix for something that fails one time in fifty. To check
a fix, soak long enough that the top of the range is below the rate you measured before it.

**Before adding a `Retry` trait, 100 serial runs plus 100 parallel ones is a reasonable amount of
evidence.** Paste the line the report ends with above the trait, so the next reader knows what the
retry is covering and can check whether it still is.

Failures are grouped by exception type and message, with numbers, Guids and double-quoted text ignored, so a
timeout naming a different order each time is one cause. The repetition numbers are worth a look:
failures that begin at repetition 40 and never stop are something building up in the process, not
flakiness.

### What isn't counted

- **A worker that dies** gives no verdict: reported as `no verdict`, left out of the rate, and the
  soak carries on in a new process.
- **A skipped specification** didn't run.
- **A lost environment** (`SpecCatastrophicException`) stops the soak. Every later run would fail too,
  and a broker that is down would read as a specification that fails 90% of the time.
- **A hang is a failure.** After `--stall` (5 minutes unless you say otherwise) the worker is killed and
  the run is counted under `Stalled`. Raise it for a specification that really takes longer.

### Options

| Flag | |
|---|---|
| `--times N` | runs of each specification; 100 by default |
| `--fresh` | a new process for every repetition |
| `--workers N` | share the repetitions between N processes; 1 by default |
| `--for 10m` | start no further repetition after this long. What is running finishes, every specification gets at least one run, and the report says the budget ran out |
| `--stop-after K` | stop repeating a specification once it has failed K times. Stopping on a failure makes the measured rate read a little high |
| `--stall 5m` | how long a specification may be in flight before it counts as hung |
| `--json` | the report as JSON on standard output, everything else on standard error |
| `--out <file>` | also write the JSON report to a file |
| `--ledger <file>` <Badge type="tip" text="1.6.0" /> | record each specification's soak in this [test ledger](#soak-ledger), creating the file if it is missing |
| `--interleaved` <Badge type="tip" text="1.6.0" /> | run each repetition among 20 of the suite's other specifications, which aren't counted ([interleaved](#soak-interleaved)) |
| `--neighbours K` <Badge type="tip" text="1.6.0" /> | K neighbours instead of 20; turns on `--interleaved` |
| `--seed N` <Badge type="tip" text="1.6.0" /> | the seed the neighbours are drawn from, to replay a soak's; only with `--interleaved` or `--neighbours` |

**Exit 0 means every run passed**, so a soak can be a gate step ("stable over 500 runs"). It is non-zero
when anything failed, and also when the soak can't say: it was aborted or interrupted, a worker died,
or nothing ran. A soak cut short by `--for` still exits 0 if nothing failed, so read how many runs it
managed. The JSON's `exitCode` separates the two: 1 failed, 2 not established. Ctrl+C reports the
repetitions finished so far.

A soak doesn't publish to `bobcat ui`, writes no [results files](#results-file), and leaves
`last-run.json` alone, so `--failed` means the same thing before and after it.

### Soak records in the ledger <Badge type="tip" text="1.6.0" /> {#soak-ledger}

`--ledger <file>` writes what the soak found to a [test ledger](tutorials/reliable-integration-testing.md),
one record per specification:

- the specification, under the same key its supervised runs use;
- the mode: `serial`, `parallel` (with the number of workers), `fresh`, `interleaved`, or `isolated` for one
  marked `Isolated`;
- how many runs reached a verdict, how many failed, and the 95% range;
- the failures grouped by cause (exception type and folded message, with a count);
- when it started, and the commit.

```bash
bobcat soak --feature Shipping --times 200 --workers 4 --ledger artifacts/ledger/ledger.json
```

A soak record is a kind of its own. It never becomes one of a specification's runs, so it feeds none of
the durations that balance the lanes and the `--shard` legs, the duration trends or the recovery hints
the ledger proposes. Hundreds of deliberate repetitions would push the real runs out of the history.
The ledger keeps each specification's newest five soaks, and merges them the way it merges runs. A ledger
with no soak records is written exactly as before. A Bobcat older than 1.6.0 can still read the file,
but it drops the soak records when it writes the file back.

Without `--ledger` a soak writes nothing to any ledger. It was that way in 1.5 too.

### Capturing evidence between failures <Badge type="tip" text="1.7.0" /> {#soak-captures}

A soak tells you a specification fails 3 times in 100. What the store, the queue or the file system looked like
at that moment is gone by the next repetition. A **soak capture** writes it down: it runs after a failed attempt
and before that specification's next one.

Register one in the spec suite, where the store lives. Anything that runs before the failure will do: a static
constructor, an assembly fixture, a module initializer. Outside a soak it does nothing.

<<< ../src/Bobcat.Xunit.Samples/Specs/SoakCaptureSpecs.cs#soak-capture{cs}

```csharp
SoakCaptures.Register(new OrderBoardCapture());
// or as a delegate
SoakCaptures.Register((context, cancellation) =>
{
    context.AddText("failure.txt", context.Failure ?? "");
    return Task.CompletedTask;
});
```

The capture is handed a `SoakCaptureContext`: the test (`Test`, `Identity`), the failure, and three ways to
write: `AddText`, `AddBytes` and `AddFile` (a copy of a file written elsewhere). Bobcat knows nothing about
what they hold, so a capture can read any store.

Where the captures go:

- with `--ledger`, beside the ledger: `<ledger>.captures/<soak id>/<test>/<repetition>-suite/`;
- with `--captures <dir>`, under that directory instead;
- otherwise under the project's `obj/bobcat/soak-captures/`.

Each capture's directory holds its files and a `capture.json` saying what it wrote, what it left out and why it
stopped early, if it did. The ledger's soak record links each one by repetition, relative to the ledger, so a
ledger and its captures can be kept as one CI artifact. The text report says how many failed attempts were
captured and where; the JSON report lists them under each test's `captures`.

A capture never changes the soak:

- one that throws, or runs past its timeout (`SoakCaptures.Timeout`, 30 seconds), is recorded on that attempt
  with the reason. The soak goes on, and the test's verdict is the test's;
- its output is capped (`SoakCaptures.Limits`: 1 MiB a file, 4 MiB and 20 files a capture). A file over a cap
  is listed as omitted, never truncated;
- at most 10 failed attempts of one specification are captured; the rest are counted as not captured;
- with no capture registered, nothing is written and the ledger is byte for byte what it was.

From code, `Soak` takes a capture of its own on `Capture`, which runs in the soak's process after each failed
attempt, beside any the suite registered. It needs a `CaptureDirectory`, which is also what lets the suite's
captures run. `CaptureTimeout`, `CaptureLimits` and `MaxCapturesPerTest` bound it.

### Soaks in `bobcat ui` <Badge type="tip" text="1.7.0" /> {#soak-ui}

Every soak also goes to each console `BOBCAT_MONITOR_URL` names, the same consoles a run publishes to, as one
record per specification (`POST /api/soaks`). It is never a run: no run card, and nothing in the run board's
histories, durations or counts. The [**Flakiness** tab](bobcat-ui.md#the-flakiness-tab) shows each specification's
newest soak beside the runs that retried it. A console that is not running costs the soak nothing, and
`BOBCAT_MONITOR=0` sends nothing.

### `flakiness` <Badge type="tip" text="1.6.0" /> {#flakiness}

`bobcat flakiness <ledger>` reads a ledger file. For each specification that was retried, failed or
soaked, it shows the runs the ledger keeps, how many of them passed only on a retry, how many failed,
the last failure class, and the latest soak beside them:

```text
┌─────────────────┬──────┬─────────────────┬────────┬─────────────────────────┬──────────────────────────────────────────────────────────────┐
│ Test            │ Runs │ Passed on retry │ Failed │ Last failure            │ Latest soak                                                  │
├─────────────────┼──────┼─────────────────┼────────┼─────────────────────────┼──────────────────────────────────────────────────────────────┤
│ Shipping.flaky  │ 5    │ 2               │ 0      │ System.TimeoutException │ 3 of 200 failed (0.5%–4.3%), parallel ×4, 2026-12-28, abc1234 │
│ Billing.retried │ 5    │ 1               │ 0      │ System.IO.IOException   │ never soaked                                                 │
└─────────────────┴──────┴─────────────────┴────────┴─────────────────────────┴──────────────────────────────────────────────────────────────┘
```

`--json` prints the same as JSON on standard output, with each soak's causes. A specification retried on
CI whose soak found it stable may be failing because of something else in the suite; run it again with
`--workers`. One whose soak failed as often as its retries suggest needs a fix, or its `Retry` trait
needs a reason written next to it.

### From code {#soak-from-code}

`Soak`, in `Bobcat.Supervisor`, is the same thing for a supervisor host of your own. It takes the
`MtpWorkerFactory` you already have, so [a database per lane](parallel-ready-suites.md) works as it does
there, and `Filter` chooses tests in a suite that has no Bobcat specifications:

<<< ../src/Bobcat.Supervisor.Tests/SoakTests.cs#soak-host{cs}

## `vocabulary` {#vocabulary}

`bobcat preview` shows a project's specifications. `bobcat vocabulary` shows what they are written in:
every step helper the project can call, with its step text, its keyword, its parameters and the class
it lives on. Read it before writing a new step, so that the step you need is one you find rather than
one you write a second time.

```bash
bobcat vocabulary                                   # the spec project found from the current directory
bobcat vocabulary src/CritterCrush.Specs --class BookingSteps
bobcat vocabulary --keyword Then --json
bobcat vocabulary --usage
```

It builds the project and asks its test host for the catalogue; nothing runs. This is
`src/Bobcat.Xunit.Samples`, narrowed to two of its classes:

```
$ bobcat vocabulary --class AccountSteps SampleScenario

Bobcat.Xunit.Samples.Grammars.AccountSteps this project

  Keyword   Step                                     Call
───────────────────────────────────────────────────────────────────────────────────────────────
  Given     an account with a balance of {balance}   AnAccountWithABalanceOf(decimal balance)
  When      {amount} is withdrawn                    IsWithdrawn(decimal amount)
  Then      the balance is {balance}                 TheBalanceIs(decimal balance)
  Then      the transactions are                     TheTransactionsAre(StepTable expected)
  Then      the withdrawal is {outcome}              TheWithdrawalIs(string outcome)
  Then      withdrawals are decided as               WithdrawalsAreDecidedAs(StepTable table)


Bobcat.Xunit.Samples.Scenarios.SampleScenario this project

  Keyword   Step             Call                                                        Event Model
───────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────
  Given     context          GivenContext<TContext>(Guid id, params object[] events)     Context(TContext), ArrangedEvent(events)
  Given     events           GivenEvents<TAggregate>(Guid id, params object[] events)    Aggregate(TAggregate), ArrangedEvent(events)
  Given     read model       GivenReadModel<T>(T document)                               ArrangedReadModel(T)
  When      acting           WhenActing(string description, Func<SampleApp, Task> act)   act
  When      posted           WhenPosted(object command, string route)                    Command(command), trigger: Http
  When      received         WhenReceived(object command)                                Command(command), trigger: MessageHandler
  Then      events           ThenEvents(params Type[] events)                            Event(events)
  Then      message sent     ThenMessageSent<T>()                                        Message(T)
  Then      stream started   ThenStreamStarted<TAggregate>()                             Aggregate(TAggregate)

15 helpers in Bobcat.Xunit.Samples: 15 of its own, 0 from the vocabularies it references.
```

**What is listed.** A method is a step helper when it carries a step attribute (`[Given]`, `[When]`,
`[Then]`, `[Check]`, `[Step]`, or an attribute of your own deriving from one), when it declares
something to the Event Model (`[EventModelRole]`, `[EventModelTrigger]`, `[EventModelAct]`,
`[EventModelOutcome]`), or when it is a `Given…`/`When…`/`Then…` method of WolverineFx.Bobcat's
scenario and spec classes or of a class deriving from them, which is what `bobcat preview` shows as a
step too. The project's own helpers come first, then those of every assembly it references, each class
headed by where it comes from: `this project`, or the assembly's name.

**The two kinds of step text.** A helper with a step attribute shows the attribute's template,
placeholders and all (`an account with a balance of {balance}`); a placeholder is the parameter of
that name. A scenario vocabulary method writes its sentence from its arguments when it runs, so there
is no template to show: its text is its name after the keyword, as words (`GivenEvents` is `events`),
and the Event Model column says what it declares. `--json` tells the two apart as `"kind": "step"`
and `"kind": "vocabulary"`.

| Flag | What it does |
|---|---|
| `--keyword <words>` | only helpers with one of these keywords, case-insensitive: `--keyword Given When` |
| `--class <fragments>` | only helpers whose class name contains one of these, case-insensitive: `--class OrderSteps CustomerSteps` |
| `--usage` | add each helper's calls, the specifications that call it, and its p95 step duration |
| `--results <dir>` | with `--usage`: read step durations from the results files in this directory rather than from the project's last run |
| `--json` | print the vocabulary as JSON on standard output; every other line goes to standard error |
| `--framework <tfm>`, `--configuration <name>`, `--no-build` | as for `run` |

The two filters narrow together, and a filter that matches nothing is refused with the list of
classes and exit 1, as a `--feature` that matches nothing is.

### `--usage`: calls, specs and p95 {#vocabulary-usage}

```
$ bobcat vocabulary --usage --class AccountSteps SentenceGrammar

Bobcat.Xunit.Samples.Grammars.AccountSteps this project

  Keyword   Step                                     Call                                       Calls   Specs    p95
──────────────────────────────────────────────────────────────────────────────────────────────────────────────────────
  Given     an account with a balance of {balance}   AnAccountWithABalanceOf(decimal balance)       5       5   <1ms
  When      {amount} is withdrawn                    IsWithdrawn(decimal amount)                    6       5   <1ms
  Then      the balance is {balance}                 TheBalanceIs(decimal balance)                  2       2   <1ms
  Then      the transactions are                     TheTransactionsAre(StepTable expected)         2       2    2ms
  Then      the withdrawal is {outcome}              TheWithdrawalIs(string outcome)                3       3   <1ms
  Then      withdrawals are decided as               WithdrawalsAreDecidedAs(StepTable table)       2       2    4ms


Bobcat.Xunit.Samples.Grammars.SentenceGrammar this project

  Keyword   Step                                                 Call                                          Calls   Specs   p95
────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────
            Divide by {operand}                                  DivideBy(int operand)                             0       0
            Multiply by {multiplier} then add {delta}            MultiplyThenAdd(int multiplier, int delta)        3       3
            Start with the number {number}                       StartWithTheNumber(int number = 5)                3       3
            Subtract {operand}                                   Subtract(int operand)                             2       2
            The number should now be {number}                    TheValueShouldBe(int number)                      3       3
            The sum of {number1} and {number2} should be {sum}   TheSumOf(int number1, int number2, int sum)       2       2
            This line always throws exceptions                   ThisLineAlwaysThrowsExceptions()                  1       1
            This line is always false                            ThisLineIsAlwaysFalse()                           1       1
            This line is always true                             ThisLineIsAlwaysTrue()                            2       2
            {x} + {y} should be {sum}                            XplusYShouldBe(int x, int y, int sum)             2       2

16 helpers in Bobcat.Xunit.Samples: 16 of its own, 0 from the vocabularies it references.
p95 is each helper's step duration, from …/src/Bobcat.Xunit.Samples/obj/bobcat/helper-timings.json (11/30/2026 4:06
AM). A helper with none was not timed: nothing has run it, a vocabulary method wrote its own step, or only another helper calls it.
```

That listing was taken after `bobcat run --feature Withdraw`, which ran `AccountSteps` and none of
`SentenceGrammar`: the second class has its counts and no p95.

- **Calls** is how many call sites in the project call the helper. **Specs** is how many test methods
  call it directly. Both are counted by the compiler when the project builds, so they need no run. A
  helper only another helper calls has calls and no specs, and a call made from another assembly is
  not seen.
- **p95** is the 95th percentile of the helper's step durations. `bobcat run` records them, per
  project, in `obj/bobcat/helper-timings.json`: each helper keeps the durations from the most recent
  run that executed it, so a run narrowed to one feature does not erase what a full run measured.
  `--results <dir>` reads them from results files instead, such as a CI artifact; a step there names
  its helper as `helper`.
- **A helper with no recorded timing shows no p95**, never a zero. That is a helper nothing has run
  yet, one that only another helper calls (the step it records sits inside the other's, and has no
  call site of its own in a specification), and a scenario vocabulary method, which writes its own
  step. `<1ms` is a measured figure.

A helper of the project's own that nothing references at all is also reported at build time, as
[BOBCAT046](diagnostics.md#bobcat046).

### `--json` {#vocabulary-json}

One document on standard output. Each helper has its `id` (its full signature, which is what a results
file's step names as `helper`), `keyword`, `text`, `class`, `method`, `kind`, `signature`, `returns`,
`parameters` (`name`, `type`, and `modifier` or `optional` where they apply), `typeParameters`,
`roles` (each `role` and the parameter it is read `from`), `act`, `trigger`, `outcome`, `source`
(`project` or `reference`) and `assembly`. A member that does not apply is absent. With `--usage` each
helper also has `usage`, and the document says where the durations came from:

```
$ bobcat vocabulary --json --usage --class AccountSteps --keyword Given
{
  "suite": "Bobcat.Xunit.Samples",
  "helpers": [
    {
      "id": "Bobcat.Xunit.Samples.Grammars.AccountSteps.AnAccountWithABalanceOf(decimal)",
      "keyword": "Given",
      "text": "an account with a balance of {balance}",
      "class": "Bobcat.Xunit.Samples.Grammars.AccountSteps",
      "method": "AnAccountWithABalanceOf",
      "kind": "step",
      "signature": "AnAccountWithABalanceOf(decimal balance)",
      "parameters": [
        {
          "name": "balance",
          "type": "decimal"
        }
      ],
      "source": "project",
      "assembly": "Bobcat.Xunit.Samples",
      "usage": {
        "calls": 5,
        "specs": 5,
        "p95Ms": 0,
        "samples": 6
      }
    }
  ],
  "timing": {
    "source": "…/src/Bobcat.Xunit.Samples/obj/bobcat/helper-timings.json",
    "recorded": "2026-11-30T10:06:38.169095+00:00"
  }
}
```

`p95Ms` and `samples` are absent for a helper no run timed, and `timing` is absent when there are no
recorded durations at all.

The project needs the `Bobcat` and `Bobcat.Generators` packages of Bobcat 1.2.3 or later, the release that
added the command, and at least one test method: the catalogue is read by the generator when the project builds, and a
vocabulary library with no tests of its own carries none.

## `import-event-model` {#import-event-model}

```bash
bobcat import-event-model board.yaml --model K9Crush
```

::: warning Moved to critterstack
`import-event-model` is now `critterstack import-event-model` (`dotnet tool install -g critterstack`), with the same
flags and the same `--json` callout codes. This command still runs as it did and then prints the critterstack command
line for the same import on standard error. It is removed in the next release.
:::

Reads an [eventmodelers.ai](https://eventmodelers.ai) board export (or a
[dcb.events Playground model](#dcb-playground), or [ESDM documents](#esdm)), segments it into slices, and
writes the design out as **C#**:

```
chapter 'TheSwiper': Command slice 'SwipeOnDog' triggered by 'Discovery Feed'.
chapter 'TheSwiper': Automation slice 'DetectMutualMatch' triggered by 'Dog Liked'.
chapter 'TheSwiper': View slice 'MatchList'.
chapter 'TheSwiper': View slice 'MatchList' consumes 3 event(s): DogLiked, DogPassed, MutualMatchDetected.
3 slice(s) from 1 chapter(s).
⚠ inferred aggregate Dog for DogLiked, DogPassed: 'Dog' is the subject 2 of its 2 events share.
⚠ inferred aggregate MutualMatch for MutualMatchDetected: named for the subject of MutualMatchDetected, its only event.
⚠ slice 'SwipeOnDog': inferred that it decides against Dog — its examples give Dog events before it appends; 'Dog' is the subject 2 of its 2 events share.
⚠ slice 'DetectMutualMatch': inferred that it decides against MutualMatch — its examples give MutualMatch events before it appends; named for the subject of MutualMatchDetected, its only event.
Wrote 5 stub file(s) under …/K9Crush/Features.
Wrote 1 event model definition(s): Features/TheSwiper/TheSwiperModel.cs. Register them with AddEventModel<T>() (or let Wolverine discover them). The segmentation above is a set of guesses, so correct one with an edit rather than a re-import.
Model 'K9Crush': 3 slice(s), 2 bound specification(s).
```

That is the import of [`k9crush.yaml`](https://github.com/JasperFx/bobcat/blob/main/src/Bobcat.EventModel.Tests/Fixtures/Import/boards/k9crush.yaml),
one of the boards whose import `ImportFixtureTests` keeps. The C# on this page is what those imports wrote.

Pass `--out` the application project's directory; everything lands under it.

**Each file's first line names the command that wrote it**: `` // Imported from … by `bobcat import-event-model`. ``
A tool that runs the import through `Bobcat.EventModel` names itself with `EventModelImportOptions.CommandName`
(bobcat#894), so a file critterstack wrote says `critterstack import-event-model`. A re-import recognises the
definitions it wrote whichever command the header names.

### The stubs: one file per slice, a folder per chapter

Each slice gets `Features/{Chapter}/{Slice}.cs`, in the namespace `{Namespace}.{Chapter}`. The chapter
is the board's where the export states one: an EM Spec slice's `chapter`, or the timeline a board
backup's slice sits on. An emlang slice, which states none, is its own chapter. A slice's pattern is
likewise the board's where it says (`sliceType`: `STATE_CHANGE`, `STATE_VIEW`, `AUTOMATION`,
`TRANSLATION`) and inferred from the steps only where it does not (emlang, or `UNDEFINED`). The file
holds what the slice produces: its command (or the read model of a view), the events it emits and
the messages it publishes. That is also the file `wolverine scaffold` adds the handler to, so a
command and its handler live side by side. A type no slice produces, such as an aggregate or an
event consumed from elsewhere, gets a file of its own under the chapter of the first slice that
names it. `Features/TheSwiper/SwipeOnDog.cs`:

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/k9crush/Features/TheSwiper/SwipeOnDog.cs{cs}

**A stub has only what the board names, plus an `Id` where it names no identity.** How much a board
names depends on the export. eventmodelers.ai's own emlang export carries neither field types nor
tests, by design: it is export-only, it emits no Given/When/Then and no field types, and it does not
round-trip. The `props` and `tests:` Bobcat reads follow the community
[Emlang Project](https://github.com/emlang-project/spec) grammar (MIT, with a published JSON Schema),
which does carry both. The lossless input from the platform is its EM Spec JSON (`config.json`, a
`slice.json`, or a board backup): typed fields, `idAttribute`, each element's `aggregate`, the
slice's `chapter` and its `sliceType`, and the specifications. Whatever the input, an element the board gives no
fields and no example values stays field-less; where the board declares typed fields, the stub is typed from them
(see [Typed stubs](#typed-stubs) below). A command, an aggregate or a read model gets `Guid Id` when the model marks no
identity for it, because that is Wolverine's own convention: a specification can address
the stream through it, and a handler's `[WriteAggregate]` resolves it with nothing declared.

**A command that starts a stream gets no `Id`** (bobcat#453). Its handler mints the new stream's id,
a sequential Guid (`Guid.CreateVersion7()`), so an `Id` on the command would be a member nothing
reads. An example that gives the command an id keeps it. A stream keyed by a **string**, a natural
key such as an email, is the exception: nothing can mint one, so the command carries `string Id` and
the new stream takes it.

**A swimlane is not a stream.** In `Admin / Volunteer approved`, `Admin` is who acts, not where the
event is stored.

**Which screen triggers a command** (bobcat#896). A command is triggered (`TriggerKind.Human`) by the screen
right before it. A command with no screen right before it takes the last screen in its lane (the actor before
the `/`) earlier in the chapter, and the import calls that guess out as `trigger-inherited`: in the report, in
`--json`, and as a comment above the slice's declaration. Of two screens in a row, the first is carried on to the
lane's later commands. Two kinds of screen are not carried on:

- a screen named for the command it triggers, which is that command's own form;
- a screen an event follows, which shows an earlier command's outcome. When the lane has an earlier screen, the next
  command is triggered by that one instead; when it has none, by the outcome screen.

A command that an event triggers is still an automation, and a screen in one lane never triggers another lane's
command.

### A dcb.events Playground model {#dcb-playground}

The import also reads a [dcb.events Playground](https://dcb.events/) model (`model/v10` JSON, the file the
Playground exports and the one its `#model=` links carry), the one published notation that carries the
Dynamic Consistency Boundary primitives (bobcat#849, jasperfx#1297). The file says what it is
(`dcbModelVersion`, or a `$schema` of `https://dcb.events/schemas/model/v10.json`), so no flag is needed.
There is nothing to segment: a Playground model has no screens, chapters or step order, and no aggregate to
infer, because a command decides by tag.

| In the Playground | In the import |
|---|---|
| `tag type CourseId = string` | the model's tag catalogue: `model.Tag("courseId", typeof(string))`, named as JasperFx names a tag type |
| `event StudentSubscribed { tag courseId: CourseId, … }` | `.Emits<StudentSubscribed>().TaggedBy("courseId")`, and the field knows its tag |
| `command SubscribeStudent(…) { require CourseStatus(courseId) == Existent else reject "Course is not active" … }` | a Command slice, `.Reads<CourseStatus>().By("courseId", "CourseId").Of<CourseDefined, CourseArchived>()` for every projection the command reads, in its boundary or in a condition, and `.Refuses("Course is not active")` per rejection. Each condition is a dcb.events *rule*, known by its message, so it is also `.Rule("Course is not active")` (bobcat#575) |
| an entity in the boundary (`entity Bike`) | a decider model read by the entity's identity tag: `.Decides<Bike>().ByTag("bikeId", "BikeId").Of<BikeAdded, BikeRented>()` |
| the events a read selects: a projection's handlers, or the handlers of every projection an entity binds | `.Of<…>()` straight after the read's tag (JasperFx 3.30, jasperfx#1445), so the derived boundary selects exactly those events under the tag. It is `.Of("RoomAdded", …)` when the import did not write a stub for every event, or there are more than six. A derived projection handles no events of its own, so its read has none (bobcat#976) |
| `untagged projection` read by a command | `.UntaggedProjection<TotalCourses>()`: informational, outside the boundary |
| `projection CourseCapacity (tag courseId: CourseId): integer { on CourseDefined … }` | a View slice folding the handlers' events, whose read model has one member per tag and a `Value` |
| a command's `feature` | the slice's chapter, so a model that groups its commands gets a definition per feature |
| `scenarios { given … when … then E \| nothing \| rejected "…" }` | the scenario model: given events with their tag values, the command as the act, and an emitted event, a `NothingEmitted` outcome, or a `Refusal` naming the rejection. A rejected scenario is an example of the rule that refused it: its body's `Rule` is the message |
| a projection scenario (`given … then 5`) | a scenario on the View slice asserting what the projection folds to |

The slices carry no `.Against` and no `.StartsStream`: the **consistency boundary is derived** by JasperFx from
the reads (`EventModelDescriptor.BoundaryQueryFor`), never declared by the import, which is the dcb.events
rule too. `DcbPlaygroundReaderTests` imports the Playground's own fixtures this way, plus a model written for
the tests to cover the shapes they do not use (see the vendored fixtures' README for their provenance).

### An ESDM model, read-only {#esdm}

[ESDM](https://www.esdm.io/) (the native web's event-sourced domain model, `.esdm.yaml`, schemas
`schema.esdm.io/core/v1` and `given-when-then/v1`) is read the same way (bobcat#850): a file of
`---`-separated documents, or a **directory**, since an ESDM model is usually one kind per file — every
`*.esdm.yaml` under it is read as one model. A document says what it is (`apiVersion: schema.esdm.io/…`),
so no flag is needed. There is no writer: Bobcat reads ESDM and writes C#.

| In ESDM | In the import |
|---|---|
| `command` scoped to an aggregate | a Command slice `.Against<Aggregate>()`, in the bounded context's chapter and the domain's domain; its `data` properties typed from their JSON Schema (`format: uuid` → `Guid`, `date` → `DateOnly`, `date-time` → `DateTimeOffset`, an array → `List<T>`, an object → a nested record; `required` decides optional); the member named like the aggregate's `identifiedBy` field is the identity |
| `command` scoped to a `dynamic-consistency-boundary` | a DCB Command slice reading the boundary by each of its `identifiedBy` tags: `.Reads<MemberLoans>().By("memberId", "MemberId")`, the member being the `command-payload` field |
| `dynamic-consistency-boundary` | a View slice over the events it `consults`, read by its identifiers — so JasperFx derives the command's boundary from the read; `criteria` become notes |
| aggregate and DCB `invariants`, a command's `constraints` | `.Refuses("<rule>")` on the commands they govern. A command's `constraints` are also its Example Mapping rules, `.Rule("<rule>")` (bobcat#575); an invariant is the unit's, so it becomes a slice's `.Rule` only where a scenario of that slice names it |
| `read-model` | a View slice over its `projections` events; a tabular schema's row is the document |
| `query` | a Query slice reading the read model |
| `policy`, `event-handler`, `process-manager` | an Automation slice on the events it handles (or starts and reacts to), `.Publishes` the commands it emits, an outbound external system per `external-call` side effect; timers and delivery guarantees become notes |
| `actors` on a command or query | the trigger: `Human`, or `External` for a `system` actor |
| `feature` scenarios | the scenario model, scoped as the feature is: Given events (bare or fully referenced), When a command (with its `actor`), an event, a `timer` or a `query`, Then events, emitted commands, set timers, a read model's `result`, or a `rejection` whose `invariant` becomes a `Refusal` naming that invariant's rule, and the example's claimed `Rule` |
| `domain`, `subdomain`, `bounded-context`, `context-mapping`, `entity`, `value-object`, `domain-service`, `external-system`, `actor` | counted in the report, lowered to nothing: the Event Model has no element for them |

ESDM names the aggregate a command decides against but never whether the command **starts** its stream, so every
aggregate-scoped command carries a `stream-start-unknown` callout and `--starts-stream Command=Aggregate` settles it,
as it does for a board. The repository's own guide model is the vendored fixture (`EsdmReaderTests`).

### Typed stubs from the field model {#typed-stubs}

An EM Spec export declares each field's type, cardinality and flags, and the import writes exactly that
(bobcat#851). This is the import of
[`typed.json`](https://github.com/JasperFx/bobcat/blob/main/src/Bobcat.EventModel.Tests/Fixtures/Import/boards/typed.json),
a board whose command carries every kind of field the platform can declare:

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/typed/Features/Scheduling/BookAppointment.cs{cs}

| On the board | In the stub |
|---|---|
| `type`: `String`, `Boolean`, `Int`, `Long`, `Double`, `Decimal`, `Number`, `Date`, `DateTime`, `UUID` | `string`, `bool`, `int`, `long`, `double`, `decimal`, `decimal`, `DateOnly`, `DateTimeOffset`, `Guid` |
| `cardinality: List` | `List<T>` |
| `optional: true` | a nullable member (`string?`, `decimal?`), and `#nullable enable` at the top of the file so the consumer's project need not have nullable reference types on |
| `generated: true`, `pii: true` | `[Generated]`, `[Pii]` from JasperFx, which the Event Model's field shapes read back |
| `type: Custom` with `subfields` | a nested positional record named for the field (`Window`), or for the field's `schema` when the board names one, written right after the type that owns it. A `Custom` field with no subfields stays a `string` |
| one `idAttribute` | the element's identity, so no `Id` is invented |
| several `idAttribute`s on one element | a compound identity: the members stay as declared, with or without `--strong-typed-ids`. The aggregate gets no strong-typed id, and the import says so with a `compound-identity` callout (see below) |
| `mapping: patientEmail` | a declared mapping on the model's field shape, resolved to the element that declares a field of that name — the slice's consumed events first, then its command, then any element the model knows; unresolved, it is left off |
| `description` on a slice, an element | a `<summary>` doc comment on the stub, and `.Describe(…)` on the slice's declaration, so a canvas shows the prose |

A declared field wins over an example's value for it, whichever slice comes first on the board: an example in an
earlier slice that gives a `Decimal` the value `250` doesn't make the member an `int`. Only a field no element
declares is typed from its examples.

The same fields go onto the chapter's `EventModelDefinition` through `model.Shape<T>()` (JasperFx 3.17's
fluent verbs for jasperfx#1299), so the **Declared** rung carries them before the code does:

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/typed/Features/Scheduling/SchedulingModel.cs#shapes{cs}

Once a type has members, what the code says wins field by field; a field declared here that the code lacks is a
`SourceDisagreement` hotspot on the model's `Fields` role, and a field the code has that the declaration lacks is
not. That is the decision of record from 2026-11-27: the disagreement rule applies as soon as the type exists,
an imported stub record included, so every declared field on an *empty* stub would be a disagreement until the
stub is typed. Typing the stubs from the board is what closes that gap.

### What an example becomes: the scenario model

Every board example is lowered to one record, `Bobcat.EventModel.Scenarios.ScenarioModel` (bobcat#846),
whichever reader produced it, and the import binds it to the slice the example landed on
(`CuratedScenario.Model`: the slice, its chapter and pattern). Wolverine's `write-specs` reads that record
rather than guessing from element kinds, so it can write `WhenPosted` for an HTTP act and a row table for a
list read model instead of hard-coding `WhenReceived`.

- **Givens**: prior events, each with its values, the stream the model puts it on and its DCB tags; the
  read models the command decides against (an EM Spec `context`, an emlang `v:` in a `given`); and, when
  the source says, the clock, the tenant and the actor (a slice with exactly one actor).
- **The act**, one of: a message received (a command), a message published, an HTTP request (verb, route,
  body and route values, from a command's `apiEndpoint`), a read model queried with parameters (an inline
  `QUERY`), time advancing, a foreign event entering a translation, or the scheduled messages executing. An
  example that only asserts how events project has no act.
- **Outcomes**: events emitted (values, stream, tags, and the members a comparison leaves out because the
  model marks them `generated`); a read model as a single document, a partial one, the rows of a list, or
  none; a refusal with its reason, its kind (validation, refused, problem details, not found) and the values
  the reason mentions; messages caused or scheduled; and, for a DCB slice, the boundary query expected and
  the events that would or would not conflict.
- **Status**: a board's `Blocked` slice makes its examples pending specifications and an `Informational`
  one informational, so a scaffolded skeleton is skipped rather than red.

Three decisions of record: a list read model's rows are the **exact set, in any order**; an empty list
(`expectEmptyList`) is "no items", not "nothing asserted"; and a source with its own match mode (prooph
board's `match`) is honoured when present.

**What an eventmodelers.ai export leaves empty** {#empty-examples} is ambiguous, because the export writes
`"example": ""` for every field nobody filled in. The import reads it like this, and says so:

- **An empty example is the value `""`** when the field is a `String` and another field of the same step has a value:
  "a ride with no address is refused" keeps `["address"] = ""`. An `empty-example-value` callout names the field, in
  case nobody filled it in. An empty example of any other type is never a value and is left out.
- **A step whose every example is empty was not filled in**, so none of its values is kept. One line of the report
  lists those steps.
- **An empty `then` after a command means the act succeeds and emits nothing** (`NothingEmitted`), with a
  `nothing-emitted-assumed` callout, since an unfinished example looks the same. `expectError` still makes it a
  refusal. An example with no `then` at all claims nothing, and `example-without-outcome` says so.

**The example rides the definition as the specification's body** (bobcat#861, JasperFx 3.18). Each link the
import writes carries the example itself -- `LinksToSpecification("RegisterUser/registers", new SpecificationBody
{ … })` over JasperFx's `SpecificationActDescriptor` and `SpecificationOutcomeDescriptor` factories -- and the
`--url` push carries the same body on each `SpecificationDescriptor`, so a console draws a declared slice's
given/when/then under it before any spec file exists. The mapping is one to one: each act and outcome above is the
JasperFx kind of the same name, the body's one `Subject` stands in for the message, HTTP body, read model or event,
the status, rule, note, clock, tenant and actor go by name, and the values stay the board's text. Types are named
as the stubs are (`UserRegistered`, not `User Registered`); reasons, rules and values are never renamed. A body
with values writes dictionaries, so the definition gains `using System.Collections.Generic;` -- a re-import adds the
using to an older definition when a new slice needs it. Once specifications exist, the join (`EventModelSpecifications.Link`,
below) puts their bodies on the Specified rung, which wins the slice's whole link list: a spec's own body replaces
the board's for the same identity, and an example the board has that no spec answers is reported as a disagreement
over the links, exactly as a body-less `LinksToSpecification` was before. In `bobcat ui`, where a run's spec half
and an import's push both arrive as declared halves, the two lists union by identity and the first half pushed
keeps its body for an identity both carry.

**What the EM Spec export adds over emlang.** A step is resolved to its element by `linkedId`/`id`, following
a linked copy to its origin, before its title is read. A command's `apiEndpoint` makes the act an HTTP
request. `generated` fields are left out of the event comparison and `tag` fields tag the event. A slice's
`status`, `description` (carried into the slice's notes) and `actors` are read, and a scenario's `contextNote`
is carried as a comment. `Custom` fields with `subfields` still sketch as text; typing them is bobcat#851.

### Aggregates: declared, or inferred and called out

A command that does not only start a stream needs a DCB decider or one or more single-stream
aggregates, so the import gives every command one (bobcat#444). A stream the model declares (an
eventmodelers.ai element's `aggregate`) is used as it is; the platform writes `"default"` where nobody
filled the field in, and that is read as no declaration, never as an aggregate named Default. Everything
else is **inferred from the examples**:

- **Lineage groups events into streams.** An example that gives an event and expects another says
  the second is appended where the first was. When an example gives events of several subjects
  (`Home check requested` and `Volunteer approved`), what it expects joins only the givens whose
  name shares a subject with it, so one decision drawing on two streams never folds them into one.
- **A stream is named for its subject**: the longest run of words most of its events open with.
  `AppointmentConfirmed`, `AppointmentCancelled` and `HomeCheckAppointmentProposed` are an
  `Appointment`. A stream no example links to anything joins one whose name its subject ends with
  (`FosterHandoverAppointment` is an `Appointment`), and the report says that was by name only.
- **A slice starts a stream** when it appends to it and no example gives it an earlier event there:
  `.StartsStream<VolunteerApplication>()`. Otherwise it decides against it:
  `.Against<VolunteerApplication>()`.
- **A decision drawing on several streams** decides against each, its command carries an
  `{Aggregate}Id` per stream, and it is flagged: choose several `[WriteAggregate] IEventStream<T>`
  parameters or a DCB decider (bobcat#443).
- **A command left with no aggregate is reported as missing**, with a TODO on the slice. It is
  never quietly made aggregate-less.

Every inferred aggregate is called out, in the report and as a comment on the slice in the
definition, so a wrong guess is a one-line edit there. From the import of
[`shelter.yaml`](https://github.com/JasperFx/bobcat/blob/main/src/Bobcat.EventModel.Tests/Fixtures/Import/boards/shelter.yaml),
where `Appointment` is also the chapter's default aggregate (below), so the slice needs no `.Against<Appointment>()`:

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/shelter/Features/Booking/BookingModel.cs#confirm-appointment{cs}

**Every guess is marked on the model, too** (bobcat#870, JasperFx 3.19): the import writes `.Inferred()` straight
after each hint it inferred, `.StartsStream<Appointment>().Inferred()` and `.Against<HomeCheck>().Inferred()`, and
`model.ForAggregate<Appointment>().Inferred()` when every command taking the chapter default was a guess. When some
were and some weren't, the default is written unmarked and each guess says its own `.Against<T>().Inferred()`, so
a stated aggregate never carries a guess's marker. The compiled model then knows which hints are guesses after the
import's report is gone: each is on `slice.InferredHints` and is an `InferredHint` hotspot on the canvas until you
**delete the `.Inferred()`**, which is how a guess becomes a decision. The comment above the slice stays, because it
says *why* the import guessed, and the marker does not. A hint the board states, or one you give on the command line
below, is a decision and gets no marker. `--url` pushes the same markers.

Or say it outright on the import, which always wins over the inference. Several at once go after
one flag:

```bash
bobcat import-event-model board.yaml --aggregate ConfirmAppointment=Booking AcceptHomeCheckAssignment=HomeCheck
```

`--starts-stream Slice=Type` says that a slice **starts** a stream (bobcat#454). The slice's
`--aggregate` overrides are then the aggregates it decides against besides, and what its examples
give first is never joined to the stream it starts.

`--aggregate` alone means the slice decides against (appends to) that aggregate's stream, even when no example
gives it an earlier event there (bobcat#889). When the examples alone would have made it start that stream, the
import says so with a `stream-start-overridden` callout whose `override` is the `--starts-stream` flag.

**Import part of a board with `--chapter`.** `--chapter Volunteering Booking`
imports only those chapters. The rest of the board is still read, as evidence. When the only events
an example gives before a command acts come from a chapter you left out, nothing imported shows the
stream existing first, so the command may well start it. The import asks:

```
⚠ slice 'RequestHomeCheck' starts the HomeCheck stream? It is inferred to decide against HomeCheck, but the only HomeCheck events its examples give first, ApplicationReviewed, come from chapter 'ShelterReviewsApplication', which was not imported. If it starts the stream, import with --starts-stream RequestHomeCheck=HomeCheck.
```

The same question is asked, without a chapter name, when no slice on the board emits the event.

A command or view an imported chapter repeats from a chapter left out belongs to the chapter that names it first on
the board, as it does in a whole import (bobcat#890). It is not imported, nor are the events that follow it there and
the examples that act with it; a `slice-from-unimported-chapter` callout names the slice, the chapter that declares it
(`chapters`) and those events and examples.

**`--json` for tooling** (bobcat#454). With `--json`, the files are written as usual but stdout carries
nothing but JSON: every callout, the text report, and every file, marked `write`, `merge` or `kept`. Each
callout has a stable `code`, the aggregates it is about, the evidence it was drawn from, and the flag
that settles it:

```json
{
  "slice": "RequestHomeCheck",
  "code": "stream-start-from-unimported-chapter",
  "aggregates": [
    "HomeCheck"
  ],
  "message": "\u26A0 starts the HomeCheck stream? It is inferred to decide against HomeCheck, but the only HomeCheck events its examples give first, ApplicationReviewed, come from chapter \u0027ShelterReviewsApplication\u0027, which was not imported. If it starts the stream, import with --starts-stream RequestHomeCheck=HomeCheck.",
  "evidence": {
    "events": [
      "ApplicationReviewed"
    ],
    "examples": [
      "requested"
    ],
    "chapters": [
      "ShelterReviewsApplication"
    ]
  },
  "override": "--starts-stream RequestHomeCheck=HomeCheck"
}
```

Non-ASCII characters such as `⚠` and `—` arrive escaped (`\u26A0`), as any JSON parser reads them.

| Code | Means | Settled by |
|---|---|---|
| `inferred-stream-start` | No example gives the slice an earlier event on the stream, so it starts it | `--starts-stream Slice=Type` |
| `inferred-against` | Its examples give the aggregate's events first, so it decides against it | `--aggregate Slice=Type` |
| `stream-start-from-unimported-chapter` | Decides against an aggregate only on evidence nothing imported emits; it may start the stream | `--starts-stream Slice=Type` |
| `stream-start-unknown` | No example says whether it starts the stream, so it is assumed to append | `--starts-stream Slice=Type` |
| `several-streams` | Draws on several streams: several `[WriteAggregate]` streams or a DCB decider | a design decision, no flag |
| `missing-aggregate` | No aggregate could be declared or inferred | `--aggregate Slice=Type` |
| `strong-typed-id-name-taken` | `--strong-typed-ids` was asked for and the board already names a type `{Aggregate}Id`, so that aggregate keeps a primitive identity | rename the board's element |
| `compound-identity` | `--strong-typed-ids` was asked for and the board marks several `idAttribute`s on one aggregate's element. An event store keys a stream by one `Guid` or `string`, so the members stay as declared and the aggregate gets no `{Aggregate}Id`. `type` names the aggregate and the message names the members | choose the stream key (one member, or a key derived from them) and declare it: an `{Aggregate}Id` over it and `IdentifiedBy<{Aggregate}Id>()` |
| `command-without-event` | The command slice emits no event and raises no exception, so nothing on the board says what it does. The Emlang Project's lint rule of the same name | the board |
| `view-without-event` | No event precedes the view's read model in any chapter, so the view consumes nothing. The same lint rule | the board |
| `stream-start-overridden` | `--aggregate` says the slice decides against a stream its examples alone would have it start. The slice appends | `--starts-stream Slice=Type`, if it starts the stream |
| `empty-example-value` | An example gives a text field an empty value beside others with one, so it was kept as `""`. An export writes a field nobody filled in the same way ([how it is read](#empty-examples)) | the board: a value, or no example for that field |
| `nothing-emitted-assumed` | An example acts and its `then` is empty, read as "the act succeeds and emits nothing" | nothing, if that is what it means; otherwise finish the example on the board |
| `example-without-outcome` | An example acts and states no outcome the import can read, so its specification asserts nothing | the board |
| `slice-from-unimported-chapter` | `--chapter` left out the chapter that first names a command or view an imported chapter repeats, so it was not imported here. `chapters` names that chapter | import that chapter |
| `orphan-event` | An event step no command precedes in its chapter (it comes first, or after a screen with no command between), that no example produces and no view consumes; not attached. `slice` is empty and `chapters` names the chapter | the board |
| `event-attached-from-example` | An event step no command precedes was attached to the slice whose example acts with its command and expects the event | the board |
| `orphan-exception` | An exception step with no command before it in its chapter; not attached. `slice` is empty and `chapters` names the chapter | the board |
| `trigger-without-command` | A screen that triggers no command: no command comes after it in its chapter, or another screen followed it and no later command in its lane took it. `slice` is empty and `chapters` names the chapter | the board |
| `trigger-inherited` | A command with no screen right before it is triggered by the last screen in its lane earlier in the chapter. `slice` names the command's slice and `chapters` the chapter | nothing, if the command is made from that screen; otherwise its `.TriggeredBy(…)` |
| `merged-slice-declaration` | A re-import declared a new slice at the end of its chapter's definition | nothing; review it |
| `merged-aggregate-declaration` | A slice merged in names an aggregate no definition declared, so it was declared beside it | nothing; review it |
| `merged-type` | A re-import added a type the board names to an existing stub file | nothing; review it |
| `merged-field` | The board gives an existing type a field it lacks, and the type is still the stub the import wrote (a positional record, or a class of settable properties), so the member was appended. `type` and `field` name it | nothing; review it |
| `merged-shape` | A `model.Shape<T>()` statement declaring a type's fields was added at the end of a definition's `Configure`, because no definition declared them. `type` names it | nothing; review it |
| `field-differs-from-board` | The board types a field differently from the code, or names a field a type that has grown behaviour lacks. Nothing was changed. `type` and `field` name it | the `fix`, if the board is right |
| `field-removed-on-board` | A stub declares a field the board does not give its type, because the board removed it or you added it by hand. Nothing was removed. Only a type that is still a stub is compared this way | the `fix`, if the board is right; nothing, if you added the field |
| `type-differs-from-board` | No longer raised since 1.2: the difference is said per field, as `field-differs-from-board`, and a missing field is appended while the type is still a stub (`merged-field`). The code stays, because codes are never removed | — |
| `merged-slice-roles` | The board gives an existing slice roles (`Emits`, `Publishes`, `On`, `Reads`, `Produces`, `Projects`), rules, questions or examples (`LinksToSpecification`) no declaration of it says, so a statement reopening the slice by name was added at the end of the definition's `Configure`. `roles` lists them | nothing; review it |
| `slice-differs-from-board` | The board gives an existing slice roles no declaration says, and they could not be added: the slice is declared in a file other than its chapter's definition | the `fix`: the calls to add, and where |
| `slice-aggregate-differs` | The board's aggregate for an existing slice (the stream it starts, what it decides against) isn't what its declaration says. Nothing was changed | the `fix`, if the board is right; the `override` flags, when the board's aggregate is inferred and the code is right |
| `slice-trigger-differs` | The board's trigger for an existing slice (its label or kind) isn't what its declaration says. Nothing was changed | the `fix`, if the board is right |
| `slice-pattern-differs` | The board's pattern for an existing slice isn't what its declaration says. Nothing was changed | the `fix`, if the board is right |
| `slice-role-removed-on-board` | A declaration says a role the board doesn't give the slice. Nothing was removed | the `fix`, if the board is right; nothing, if you added the role by hand |
| `slice-removed-on-board` | A definition declares a slice the board doesn't have, in a chapter it does have. Nothing was removed | the `fix`, if the board is right; nothing, if you declared the slice by hand |
| `chapter-not-on-board` | A definition declares slices of a chapter this board file doesn't have at all: the chapter is in another board file, or the board dropped it. Once per chapter, with no `fix`. `chapters` names it | nothing, when each chapter has [its own board file](#reimport-chapter-files) |
| `type-declared-elsewhere` | A type the board names was left out of a new stub file because another file already declares it. `type` names it and `file` the file that declares it; files that name it get a `using` for that file's namespace | nothing |
| `slice-declared-elsewhere` | A slice was left out of a new definition because another definition already declares it. `file` names that definition | nothing |
| `merge-skipped-unparseable` | An existing file does not parse, so nothing was merged into it | fix the file and import again |
| `merge-skipped-no-insertion-point` | The namespace, definition class, `Configure` method or feature class to insert into is not in the file | add it by hand |
| `merge-skipped-ambiguous` | More than one place could take the addition, so none was chosen | add it by hand |

Callouts about the project rather than a slice have an empty `slice`, a `file` naming what they are
about, and a `fix` holding the exact line, package or command. The merge callouts carry a `file`, a
`type` when they are about one type, a `field` when they are about one of its members, `roles` (each as
`Emits(AppointmentNoShowRecorded)`) when they are about a slice's roles, and a `fix` when there is an edit to
make by hand.

The messages may be reworded; a code never is, and codes are only ever added (the same contract as
`wolverine scaffold --json`).

The callouts about a spec project (`spec-project-*`, `app-*`, `global-json-missing-test-runner`,
`central-package-versions`, `merged-spec`, `merged-using`) belong to the specification writer, which moved
to the Wolverine repository in 1.0.0-rc.2; this command no longer raises them.

Each chapter gets one `EventModelDefinition`, beside its stubs in `Features/{Chapter}/{Chapter}Model.cs`,
declaring that chapter's slices through the JasperFx.Events fluent API. The chapter is said once at the
top, and so is the aggregate most of the chapter's commands decide against. The shelter board's
`Features/Booking/BookingModel.cs`, where the two automations start the `Appointment` stream (a slice that
starts a stream ignores the default) and the two commands decide against it:

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/shelter/Features/Booking/BookingModel.cs#booking-model{cs}

A chapter whose commands have no clear majority aggregate gets no default, and every command says its
own. The definitions set no `Name`, so every chapter joins the application's model. Pass
`--single-definition` for one `<Model>.cs` holding every slice, each with its own `.InChapter(…)`.

Register each with `services.AddEventModel<BookingModel>()` and it joins the model on the
**Declared** rung, where a claim the code derives always wins and any difference between the two
shows up as a `SourceDisagreement` hotspot. That gap is the design-first to-do list.

#### `--strong-typed-ids`: an identity type per aggregate

Without it an identity the model does not type is a `Guid`, which is what every Critter Stack store
defaults a stream id to. With it each aggregate gets one, in `Identities.cs` in the root namespace. From
the import of [`shop.yaml`](https://github.com/JasperFx/bobcat/blob/main/src/Bobcat.EventModel.Tests/Fixtures/Import/boards/shop.yaml)
with `--strong-typed-ids`:

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/shop/Identities.cs{cs}

Everything that addresses that stream then takes it — the aggregate's `Id`, the command's `Id` or
`{Aggregate}Id`, the identity member of each of its events (including one the board marks, such as an
`Email` keying a customer) and the read model projected from it, and the definition declares it, which is a **Declared** claim the store's own projection later agrees
with (jasperfx#1004):

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/shop/Features/Ordering/OrderingModel.cs#identified-by{cs}

Five things worth knowing:

- **The name is the requirement.** Marten treats a type as a strong-typed identity only when its name
  ends in `Id` (case sensitive), so `{Aggregate}Id` is not a style choice. The struct wraps what the
  stream's id would otherwise have been — a `Guid`, or a `string` for a natural key.
- **A command addressed by its `{Aggregate}Id` is marked so.** A command with no `Id` whose board fields include the
  `{Aggregate}Id` of a stream it decides against has that member written `.Identity()` on its `model.Shape<T>()`
  (in the `shop.yaml` import, `PlaceOrder`'s and `CancelOrder`'s `OrderId`; wolverine#6075).
- **A read model projected from the stream is keyed by the same type.** A single-stream projection's
  document id must *be* the stream's identity type, so `OrderSummary(OrderId Id)` is correctness, not
  tidiness.
- **An aggregate whose `{Aggregate}Id` the board already uses as an element keeps a primitive id**, and
  the import says so (`strong-typed-id-name-taken`): two types of one name in one namespace is output
  that does not build.
- **A compound identity keeps its members as declared** (bobcat#898). When the board marks several
  `idAttribute`s on an aggregate's element, such as `PatientId` and `VisitNumber` on an `Encounter`, no
  `EncounterId` is written: a stream is keyed by one `Guid` or `string`, so a type made of both members would
  compile and then fail as a stream id at run time. The import reports `compound-identity` instead, and which
  key identifies the stream is yours to choose and declare.

Write your Bobcat specs against the stubs straight away. They are red until the behaviour exists,
and that is the point.

**Specifications from the board moved to the Wolverine repository in Bobcat 1.0.0-rc.2** (bobcat#744). The
`--specs` option wrote one WolverineFx.Bobcat specification per example on the board, and the spec project
around them, and checked the application's Wolverine setup -- so it belongs next to `wolverine scaffold`, and
lives there now as a Wolverine-side command. `--specs`, `--specs-out`, `--specs-namespace`, `--store`,
`--app-project`, `--bobcat-version` and `--wolverine-version` are gone from this command. The stubs and the
`EventModelDefinition` it writes are unchanged, and a spec written by hand or by the Wolverine command binds to
them the same way.

A spec class bound with `[BobcatSlice(SliceType = typeof(ReviewVolunteerApplication))]` (or
`SliceName = "…"` where no type bears the slice's name) lets the IDE navigate from the spec to its
slice. Bobcat.Generators also writes a manifest of every `[BobcatFeature]` test as a JasperFx
`SpecificationBindingDescriptor`: its `{Feature}/{Scenario}` identity, and the command its last
`When…(Specify<T>()…)` or `When…(new T(…))` sends, or the slice `[BobcatSlice]` or `[BobcatSpec(typeof(…))]`
names. The manifest is marked with JasperFx's `[assembly: SpecificationManifest(…)]`, so it can be read
without referencing Bobcat: `JasperFx.Events.EventModeling.SpecificationManifest.In(assembly)`, or `.Load(path)`
for an assembly on disk (Bobcat's own `SpecificationBindings.In` was removed in 1.0.0-rc.2). JasperFx's
`EventModelSpecifications.Link` joins those onto an assembled Event Model by command type (and domain,
for a command several modules handle), so an `EventModelDefinition` needs no `LinksToSpecification`.

Since Bobcat 1.3 (bobcat#861, on JasperFx 3.18) each binding also carries the specification's **body** -- what
the test gives, does and expects, read off the same `[EventModelRole]` / `[EventModelTrigger]` /
`[EventModelAct]` vocabulary calls that put the spec on the model -- and the generated Event Model source
carries it on each `SpecificationDescriptor`, so a console draws the real spec's steps beside its verdict. A
step's values are the compile-time constants its arguments carry (`new Deposit(id, 10m)` is `{ Amount: 10 }`,
`Specify<Deposit>().With(x => x.Amount, 10m)` the same); a variable or a `Guid.NewGuid()` is left out rather than
guessed. Two attributes on the scenario vocabulary say what no role can: `[EventModelAct(ActKind.TimeAdvances,
From = nameof(duration))]` names the kind of an act that sends no command (time advancing, the scheduled messages
executing, a message published, a foreign event arriving), and `[EventModelOutcome(OutcomeKind.Refusal,
nameof(reason), Mentioning = nameof(mentioning))]` marks a `Then` step as a refusal (and its kind), nothing
emitted, a consistency boundary, an event that would or would not conflict with it, or a message scheduled
rather than sent. Without them the body still carries the given events, the context, a command or HTTP or read
act, the emitted events, the read models and the caused messages; an act stating nothing of its kind
(`WhenActing`) leaves the body's act unsaid, and a pending spec's body says `Pending`. WolverineFx.Bobcat's
vocabulary declares them in its own release.

Wolverine's `describe-event-model` (and the `event-model` export) runs that join: pass `--specs` the
built spec assembly, once per spec project, and the model it describes carries each slice's
specifications. A command several slices could own shows up as an `UnresolvedSpecification` hotspot.

```bash
dotnet run -- describe-event-model --specs ../Shelter.Specs/bin/Debug/net10.0/Shelter.Specs.dll
```

The links in the definition are the identities those specs report: the slice name, then the
method name read back as a sentence. That's why the example `ALikeIsRecorded` is linked as
`SwipeOnDog/a like is recorded`. A projected test's scenario title *is* its method name, so linking
the board's own spelling would bind to a scenario no run ever reports, and every slice would stay
unproven with all of its specs green. An example that the board attaches to no slice is linked under a
feature named for its chapter, and the report flags that it binds to nothing.

### A board in the domain's language {#domain-language}

<!-- Jeremy to review -->

The domain experts drew the board in their own words, but the code is written in English. If the code already
carries those words as [Event Model labels](https://shared-libs.jasperfx.net/event-modeling/declaring#labels-in-the-domain-language)
(`[EventModelLabel("Schaden gemeldet")] public record ClaimReported(...)`), the import lands each card on the type that
carries its title instead of inventing a `SchadenGemeldet` stub (bobcat#935):

```csharp
[EventModelLabel("Schaden gemeldet")]
public record ClaimReported(Guid ClaimId, [property: EventModelLabel("Schadennummer")] string ClaimNumber, ClaimStatus Status);

public enum ClaimStatus { [EventModelLabel("Offen")] Open, [EventModelLabel("Abgeschlossen")] Closed }
```

Before it infers a single name, the import reads every `[EventModelLabel]` in the C# already under `--out`, on types,
properties, fields, positional record parameters and enum members, and resolves the board's titles through JasperFx's
`EventModelLabelLookup`. That holds for every format it reads: an emlang board, an eventmodelers.ai export, a
dcb.events Playground model and ESDM documents.

| On the board | Becomes |
|---|---|
| A command, event or read model card titled with a type's label, or spelled like its name | That type: its slice, its role in the definition and its examples all use the code's name, and no stub is written for it |
| An aggregate (an event's stream, an ESDM scope) | The type labelled with it |
| A field of a type the code declares | The member labelled with the field's title |
| An example value of a field whose type is a labelled enum | The enum member labelled with it |

Matching ignores case, spacing and punctuation, so the dcb.events identifier `KursDefiniert` finds the label
`Kurs definiert`. An attribute of your own named `EventModelLabel` counts too, as long as the import can tell which
argument is the label: one named `label`, a `Label = "..."` property, or its only string argument.

A title the code doesn't label is imported exactly as before, with its name inferred from the title. When the code
carries labels, the import says so, under the lookup's own callout codes:

| Code | When |
|---|---|
| `title-matches-no-label` | The code carries labels, and none of them, nor any type or member name, is this title. The name was inferred. If the type exists under another name, label it and import again |
| `title-label-ambiguous` | Two types, or two members of one type, carry the title as their label. The import doesn't guess: the name was inferred. Give each its own label |

Code without a single label changes nothing: the import reads and writes exactly what it did before labels existed.
A tool that runs the import through `Bobcat.EventModel` and holds an assembled model can add that model's labels with
`EventModelImportOptions.Labels` (`ImportLabels.Scan(directory).With(model)`).

<!-- Jeremy to review -->

### Nothing regenerates these files

**The segmentation is a set of reported guesses** -- which is why it writes files rather than acting
on what it inferred. A wrong guess is a one-line edit in the generated C#, not a re-import, and
since the command never rewrites a file it has already written, your edits cannot be clobbered.

### Re-running the import

Without `--force`, a re-import is **additive**. A file that doesn't exist is written. A file that
does exist gets what the board has and the file lacks, and nothing in it is changed or removed:

| File | What is added | What is never touched |
|---|---|---|
| The chapter's `EventModelDefinition` | a declaration for each slice no definition in `--out` declares, at the end of `Configure`, written to agree with the file's own `InChapter` / `InDomain` / `ForAggregate`; a `model.Aggregate<T>()` for an aggregate such a slice names that nothing declares; a statement reopening an existing slice by name with the roles and examples the board now gives it (see below); a `model.Shape<T>()` for each type whose fields no definition declares (`merged-shape`) | every existing declaration, even where the board now says something else (the `slice-*` callouts say what) |
| A slice's stub file (`Features/{Chapter}/{Slice}.cs`) | each type the board names that no file in `--out` declares, at the end of the file's namespace, plus any `using` it needs; each field the board now gives a type that is still the stub the import wrote, appended to its parameter list or its properties (`merged-field`) | every existing member, even where the board types it differently (`field-differs-from-board`), and every type that has grown behaviour of its own |

- **The whole directory is checked, not just the file.** A type or slice you moved to
  another file is found there and never declared twice. A type a new stub file would declare is
  left out of it when another file already declares it, with a `type-declared-elsewhere` callout (a slice left out of a
  new definition the same way is `slice-declared-elsewhere`). When that declaration is in another namespace, such as
  another chapter's, each file the import writes or merges that names the type gets a `using` for it (bobcat#888).
- **Roslyn finds the insertion point; the edit is a text insertion.** Every byte you wrote stays
  where it was, whatever your formatting. A file that doesn't parse, a missing class or namespace,
  or more than one candidate is skipped with a `merge-skipped-*` callout. Nothing is forced.
- **A type is compared field by field, and only while it is still a stub does the import touch it.** A positional
  record with no body, or a class of nothing but settable properties, is still the stub the import wrote: a field
  the board gives it is appended (`merged-field`), a field it has that the board does not is noted
  (`field-removed-on-board`, which cannot tell a board removal from a member you added, so it says to leave what
  you added), and a field typed differently is noted (`field-differs-from-board`). A type that has grown behaviour
  is yours: a board field it lacks is a `field-differs-from-board` note with the member to add, and nothing else
  about it is said.
- **A statement it adds names a shadowed type `global::`-qualified**, as a first import does (bobcat#964): a
  slice added to the chapter `Checkout`'s definition says `.Against<global::Shop.Cart.Cart>()` when the
  project has a chapter `Cart`. The type and namespace are read from what `--out` declares; a type of one name
  declared in two namespaces is left as written. Only the inserted statements are qualified, so the lines
  already in the file never change.
- **It is idempotent.** Run it twice and the second run changes nothing.
- Each merge prints a line, e.g. `Added 1 slice declaration (SubmitHomeCheckReport) to
  Features/VolunteeringAndHomeChecks/VolunteeringAndHomeChecksModel.cs.` or `Added 1 role
  (RecordAppointmentNoShow: Emits(AppointmentNoShowRecorded)) to Features/Booking/BookingModel.cs.`, and `--json` lists the file with
  `"mode": "merge"`.
- **`--force` still overwrites**, as before.

#### A new role on an existing slice

When the board gives a slice the definition already declares a new event, message, consumed event,
read, read model or projection, the stub file gains the type and the definition gains a statement at
the end of `Configure` that **reopens the slice by name** with just the missing roles. Here
[`noshow-v1.yaml`](https://github.com/JasperFx/bobcat/blob/main/src/Bobcat.EventModel.Tests/Fixtures/Import/boards/noshow-v1.yaml)
was imported, then `noshow-v2.yaml`, which gives `RecordAppointmentNoShow` a second event:

<<< ../src/Bobcat.EventModel.Tests/Fixtures/Import/generated/noshow/Features/Booking/BookingModel.cs{cs}

The declaration itself is never edited. JasperFx folds every statement naming a slice into one slice
and unions their roles, in one definition or across several, so the model and `wolverine scaffold` see
`RecordAppointmentNoShow` emitting both events, and `scaffold` writes the `Apply` for the new one.

- **Several new roles for one slice are one statement**, a call per line.
- **A role is already there if any statement says it**, the declaration, an earlier reopening statement,
  or one you moved to another definition, so a re-run adds nothing. Fold it into the declaration and
  delete the reopening statement if you prefer; the next import won't add it back.
- **A declaration that names its own chapter or domain** (`.InChapter("Elsewhere")`) is reopened in that
  chapter, or the two statements would disagree.
- `merged-slice-roles` says what was added. A slice declared in another file than its chapter's
  definition is not reopened; `slice-differs-from-board` gives the calls to add there.

#### A guess the board now answers differently {#reimport-inferred}

A hint still marked `.Inferred()` is the import's own guess, so a re-import keeps it in step with the board
(bobcat#870): when the board's answer for that slice has changed, the marked `.StartsStream` / `.Against` calls are
replaced with the board's (marked again where the board's are guesses too), the `.OnStream` lanes that named the old
aggregate move with them, and the `// ⚠` comments above the slice are replaced with the board's current ones. No
callout is raised for it; the summary line says `the board's aggregate on N still-inferred slice(s)`. A slice that
takes a marked chapter default gets the board's answer as its own marked hint; the default stays, since other slices
take it.

**A hint whose marker you deleted is a decision**, and a re-import treats it as one: it is never marked again and
never rewritten, and `slice-aggregate-differs` reports it only when it no longer matches what the board says. The
markers are read in every order JasperFx takes them, `.Against<T>().Inferred()`,
`model.ForAggregate<T>().IdentifiedBy<TId>().Inferred()`, `model.ForAggregate<T>().Inferred().IdentifiedBy<TId>()`,
or a separate `model.Inferred();` after the default.

#### A new example on an existing slice {#reimport-examples}

An example the board adds to a slice that is already declared is added as a role is: its `.LinksToSpecification("…")`,
with the example's given, when and then, goes on a statement reopening the slice at the end of `Configure`, and
`merged-slice-roles` names it. Examples are matched by identity (`Slice/title`), so one that is already linked is
never rewritten, even if the board changed what it says, and one renamed on the board is added under its new name
beside the old link. A link the board doesn't have is never reported as removed: you may have written it.

#### Rules and questions {#reimport-rules}

A board that states [Example Mapping rules](marker-steps.md#rule) (dcb.events and ESDM, above) gets them as
`.Rule("…")` on the slice; an example that illustrates one carries the rule in its body, so the canvas groups the
board's examples under the rules before any specification exists. A re-import adds a rule the board newly states
the way it adds a role: `.Rule("…")` on the statement reopening the slice, reported by `merged-slice-roles`. A rule
written in code is never reported as `slice-role-removed-on-board`, since most boards cannot state one. emlang and
the EM Spec JSON have no rules, and no format the import reads has questions; `.Question("…")` is written where one
does.

#### What a re-import reports and never changes

Comparing the board's declaration with the file's, declared to declared, a re-import reports, and never
applies:

| Code | When |
|---|---|
| `slice-aggregate-differs` | the board's aggregate for a slice isn't the declaration's. A board that claims no aggregate is no disagreement, and neither is a declared DCB decider |
| `slice-trigger-differs` | the board states a trigger label or kind the declaration doesn't say. A trigger you added where the board states none is not reported |
| `slice-pattern-differs` | the board's pattern isn't the declaration's |
| `slice-role-removed-on-board` | a declaration says a role the board doesn't give the slice |
| `chapter-not-on-board` | a definition declares slices of a chapter this board file doesn't have at all (any definition in `--out` carrying the import's header comment is compared); see [below](#reimport-chapter-files) |
| `slice-removed-on-board` | a definition declares a slice the board doesn't have, in a chapter it still has. With `--chapter`, the whole board counts, so a slice the board moved to a chapter left out isn't reported |

Each one's `fix` is the edit to make by hand, e.g. `Delete .Emits<ReminderScheduled>() from the
declaration of slice ConfirmAppointment in BookingModel.cs.` The board can't tell a removal from
something you added yourself, so a role or slice you declared by hand is reported too; leave it.

#### A board file for each chapter {#reimport-chapter-files}

A model kept as one board file per chapter is imported one file at a time into the same `--out`. Each import reports
the other files' chapters once, as `chapter-not-on-board`, and advises no edit: from one file, a chapter kept in
another file and a chapter the board dropped look the same. If the board did drop it, remove its definition and
stubs yourself.

#### Why it is additive

A re-import is additive because the board keeps moving after the first import, and the generated
files are where the corrections live: an import that rewrote them would throw away every edit that
made the guesses right.

Three details the generated code is careful about, all of which failed loudly the first time:

- **The definition class never shares its namespace's name.** The model name supplies both by
  default, and `namespace K9Crush { class K9Crush }` compiles -- then resolves every reference to a
  sibling stub against the *class* first, so `K9Crush.SwipeOnDog` stops meaning what it says. An
  `EventModel` suffix is added only where that collision is real.
- **A generic verb is only used where it names the slice the board named.** `Command<SwipeOnDog>()`
  names the slice after the type, and the slice name is the merge key -- so where the board called
  the slice something else, it opens by name and states its pattern and command separately.
  Otherwise one slice would silently become two.
- **A type a chapter's namespace would shadow is written `global::`-qualified** (bobcat#964). C# looks a
  bare name up in the enclosing namespaces before any `using`, so with a chapter `Cart` (the namespace
  `Shop.Cart`, holding the aggregate `Cart`), the chapter `Checkout`'s `.Against<Cart>()` would find the
  namespace and fail with CS0118; it is written `.Against<global::Shop.Cart.Cart>()` instead. A board whose
  chapter shares its command's name (`AddItem`) hits the same in the root definition `--single-definition`
  writes. Code in the type's own namespace -- the chapter `Cart`'s own definition -- finds the type first and
  keeps the bare name, and a board where nothing collides is written exactly as before, with no `global::`
  anywhere.

Roles whose type has no stub -- a handler, for instance, which is behaviour rather than data -- are
declared by **name**: `.HandledBy("SwipeEndpoint")`. That means the same thing to the merge, which
compares a declared type by `Name`, and it keeps the output building.

::: tip The curated `.emodel.yaml` format is retired
This command used to read and validate a curated event-model file, and an import used to write one
for you to review. **YAML is no longer an authoring syntax** (jasperfx#955): the only YAML Bobcat
reads is the Event Modeling platform's own, on import. Hand a curated file to this command and it
says so, and points at `EventModelDefinition`.
:::

### Options

| Flag | What it does |
|---|---|
| `-m, --model <name>` | Model name; defaults to the file name. It is the **merge key**, so it must match what the code-derived sources call the model (`opts.ServiceName` / `[assembly: EventModelName]`) or the import floats off as a second diagram |
| `-n, --namespace <ns>` | Namespace for the generated stubs and definition; defaults to the model name |
| `-o, --out <dir>` | **Directory** the generated C# is written to, normally the application project's; defaults beside the input. Created if it does not exist |
| `--single-definition` | one `EventModelDefinition` for the whole model instead of one per chapter |
| `--strong-typed-ids` | give each aggregate an identity type — `OrderId` in `Identities.cs` — and write every member and `IdentifiedBy` that addresses its stream with it |
| `--aggregate Slice=Type …` | the aggregate a slice decides against, over the inference |
| `--starts-stream Slice=Type …` | the aggregate whose stream a slice starts, over the inference |
| `--chapter A B …` | import only these chapters (a board chapter, or an emlang slice); the rest of the board is still read as evidence |
| `--json` | stdout carries only JSON: callouts, report and files |
| `--force` | overwrite generated stubs and definitions that exist, instead of [merging into them](#re-running-the-import) |
| `-u, --url <base>` | Push the assembled model to a [Bobcat UI](bobcat-ui.md) at this base URL |

#### `--url` takes the **base**, not the endpoint

It appends `/api/event-model` itself:

```bash
bobcat import-event-model board.yaml --url http://localhost:5525
```

```
Pushed to http://localhost:5525/api/event-model — open http://localhost:5525/event-model
```

Passing the endpoint gives you `…/api/event-model/api/event-model`, which fails somewhere less
obvious. An unreachable console is reported plainly:

```
Could not reach http://localhost:5999/api/event-model: Connection refused (localhost:5999)
```

The push also says where the model came from: `root`, `repository` and `branch` query parameters
naming the git checkout of the `--out` directory (#532). A console uses them to tell a model pushed
from this checkout apart from a stale one pushed from another; one that predates them ignores them.

## `resident`

```bash
bobcat resident ./artifacts/MySpecs                                  # the test host executable
bobcat resident src/MySpecs/bin/Debug/net10.0                        # or its build output folder
bobcat resident src/MySpecs/MySpecs.csproj --configuration Release   # or the project, as it is built
```

A [resident runner](resident-runner.md) for a spec suite, whose `Main` belongs to its test framework.
It asks the host what it specifies, registers those identities with the console, and runs a command
by driving that host narrowed to the specifications the command named -- a fresh process per
command (`cold`), or one host held open between commands (`warm`), as the console chooses.

**What it is pointed at** is the spec project's test host: the executable itself, the build output
folder holding it, the `.csproj`, or the directory holding that `.csproj`. A folder's executables are
the ones with a `.runtimeconfig.json` beside them, and a spec project that references the application
it tests has two ([bobcat#797](https://github.com/JasperFx/bobcat/issues/797)). With several, the one
the folder's own project builds wins (its `AssemblyName`, read through MSBuild), then the only one
whose `.deps.json` carries a test framework or Bobcat; a folder still ambiguous after both is refused,
naming the candidates. A project is resolved to the host
MSBuild says it builds, for `--framework` (the newest it targets by default) and `--configuration`
(`Debug` by default) -- **nothing is built**: a runner is relaunched by whatever rebuilt the suite,
and a project whose build is not there is refused with the path it looked at.

| Flag | What it does |
|---|---|
| `--framework <tfm>` | with a `.csproj`: the target framework whose build to run; the newest the project targets by default |
| `--configuration <name>` | with a `.csproj`: the build configuration whose build to run; `Debug` by default |
| `-u, --url <base>` | the console to register with; defaults to `BOBCAT_MONITOR_URL`, then to the port every publisher probes. It travels down to the child run, so a runner pointed at a second console does not publish to the default one. **Several, comma- or semicolon-separated:** the runner reads its commands from the first and a commanded run publishes to all of them ([bobcat#530](https://github.com/JasperFx/bobcat/issues/530)) |
| `-i, --id <id>` | a stable runner id. Defaults to `BOBCAT_RUNNER_ID`, then to a fresh GUID |
| `--list` | print what the host specifies and exit, registering with nothing |
| `--supervised` | a parent relaunches this runner: exit `75` on a `restart` instead of restarting in place. Also `BOBCAT_SUPERVISED=1`. No short form |

```
$ bobcat resident ./src/Bobcat.Xunit.Samples/bin/Debug/net10.0/Bobcat.Xunit.Samples --list
Bobcat.Xunit.Samples (projected/xunit), 90 specification(s):
  Acceptance specifications/a wrong is gathered before the behaviour is finished
  Acceptance specifications/an acceptance spec that passes is ready to promote
  Acceptance specifications/the behaviour throws because it does not exist yet
  Actions/custom logging from a step
  …
```

**It ships here because the console at the other end references nothing else in this repository**, and so
cannot be handed a class to host. A wiring mistake is refused at launch rather than at the first
button press -- a host that is not built, a suite that lists no specifications (usually a spec project
with no runner adapter referenced), or a framework whose filter spelling Bobcat will not guess at.
A runner that registered and then refused every command would look broken rather than unsupported.

**A `restart` restarts it, whoever launched it** ([bobcat#796](https://github.com/JasperFx/bobcat/issues/796)).
Run on its own, as above, it reloads the suite (picking up a rebuilt host's specifications) and
registers again under the same runner id, in the same process. A parent that relaunches runners
itself, such as `stoat runner` or a container supervisor, passes `--supervised` (or sets
`BOBCAT_SUPERVISED=1`), and the runner then exits **75** after a `restart` and **0** on an orderly stop,
so that parent can tell "relaunch me" from "I'm done".

## Commands

```bash
bobcat help                        # list the commands
bobcat help import-event-model     # usage for one
```

The tool registers its commands explicitly rather than scanning, so nothing an assembly happens to
carry can join this surface. A bare `bobcat` is `bobcat run`: it runs the spec project found from the
current directory, and fails fast when there is none.

**A usage mistake is one line on standard error and exit 1** -- an unknown flag, a value where none
is expected, a flag given a value of the wrong type, a missing argument, a project or path that is
not there -- naming the command and pointing at its help, never a stack trace or a page of usage:

```
$ bobcat run --fetaure Booking
bobcat run: Unknown argument or flag for value --fetaure. See 'bobcat help run'.

$ bobcat run --repeat 5
bobcat run: There is no project or directory at '5', and it is not a bobcat command ('bobcat help' lists them). See 'bobcat help run'.
```

Standard output stays empty, so a `--json` pipe never gets an error message in place of its file.
A mistyped command arrives as `run`'s project argument, because a bare `bobcat x` is `bobcat run x`;
the line says so and points at `bobcat help` for the commands.

`generate-ui-contracts` is for Bobcat contributors only: it regenerates the UI's TypeScript copies of
the wire contracts (`./build.sh UiContracts` runs it).

## Where this fits

The tool is the front door to the Event Modeling workflow: get a model in as C#, review the
segmentation, then write specs against the stubs and build slice by slice. Skeleton generation for
declared-only slices is Wolverine's `scaffold` command (JasperFx/wolverine#4832), not this tool  -- 
Bobcat's own scaffolder was retired with issue #406. See
[Event Modeling and Spec Driven Development](tutorials/event-modeling.md) for the whole path, and
[Spec Identities](spec-identities.md) for the gate that keeps the model and the code honest.
