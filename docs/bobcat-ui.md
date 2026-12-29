# The Bobcat UI

```bash
bobcat ui
```

**`bobcat ui` serves the run board and the Event Model canvas on port 5525 and opens them in your
browser**, until you press Ctrl+C. The run board shows every Bobcat run on the box, live. The canvas
draws your Event Model and colours each slice from the runs of the specifications bound to it.

It is part of the free `bobcat` tool, under the same MIT license as the rest of Bobcat. Visualizing
the model and the specs that prove it is the part of spec driven development that has to be in
everybody's hands, so it is.

![The run board: a gate row, then a row per suite with its five-run history, the samples' attached runner and its Run all, and the runner in the status strip across the top](/images/bobcat-ui-run-board.png)

## Installing and updating

The UI ships inside the `bobcat` global tool. There is nothing else to install:

```bash
dotnet tool install -g Bobcat.Console     # first time
dotnet tool update -g Bobcat.Console      # after that
```

## Launching it

```bash
bobcat ui                      # serve on 5525 and open the browser
bobcat ui --port 5600          # somewhere else
bobcat ui --no-browser         # serve, but leave the browser alone
bobcat ui --theme light        # every browser gets the light theme, whatever it remembers
bobcat ui --specs src/ShoppingCart.Specs   # the Specifications tab reads this spec project
```

```
Bobcat UI on http://localhost:5525 — the run board at http://localhost:5525/, the Event Model at http://localhost:5525/event-model
Ctrl+C to stop.
```

| Flag | What it does |
|---|---|
| `-p, --port <port>` | the port to listen on; `5525` by default, the address every Bobcat publisher probes |
| `-n, --no-browser` | do not open a browser |
| `--theme <light\|dark\|system>` | force the page's theme in every browser, over the pick a browser remembers (see [Light and dark](#light-and-dark)) |
| `--specs <project>` | a spec project (a `.csproj`, its directory, or a built `.dll`) the [Specifications tab](#the-specifications-tab) reads; repeatable. Without it, the spec projects under the current directory |
| `-i, --idle-shutdown` | stop by itself after a stretch with nothing connected and nothing publishing -- two hours by default, `BOBCAT_MONITOR_IDLE_MINUTES` to change it. For a UI nobody is watching |

**It is off unless you start it.** Nothing about a test run depends on it: see the next section.

**It stands aside for a console that is already there.** When something already answers as a console
on the port (another `bobcat ui`, or an application [hosting the console](#hosting-the-console-in-another-application)),
`bobcat ui` says so in one line and exits 0:

```
A console is already listening on http://localhost:5525 (bobcat 1.2.2), so this one is standing aside: runs and the Event Model published there are at http://localhost:5525/. It may be another `bobcat ui` or critterstack, which serves every `bobcat ui` route. For a second console, pass --port <port> and name it in BOBCAT_MONITOR_URL.
```

::: tip Pick a port other than 5525 only on purpose
A publisher looks for the UI at `http://localhost:5525` unless `BOBCAT_MONITOR_URL` says otherwise,
so a UI on another port sees only the runs that were told where it is.
:::

## Light and dark

<!-- JEREMY: new section for bobcat#899 — please review the wording, then remove this marker. -->

The UI has a light theme and a dark one. **Light**, **Dark** and **System** sit at the right of the
header; the choice is remembered by the browser, and until you pick one the UI follows the operating
system's light or dark setting.

For a projector, a screen recording or a screenshot, force it from outside instead:

| To force | Do this | Applies to |
|---|---|---|
| one browser tab | add `?theme=light` (or `dark`, `system`) to any page's address, e.g. `http://localhost:5525/runs?theme=light` | that tab, across reloads, until a pick in the header changes it |
| every browser | start the UI with `bobcat ui --theme light` | every page this UI serves, over what each browser remembers |

The order is: the address's `?theme=`, then a pick made in that tab, then `bobcat ui --theme`, then
the browser's remembered pick, then the operating system. A forced theme therefore wins over a
remembered one, while a pick in the header is always the last word for the tab it was made in.

`bobcat ui --theme` only applies to a UI it starts. When one is already listening, the command
[stands aside](#launching-it) and prints the `?theme=` address to use on that one instead.

The [HTML results page](living-docs.md) has the same switch and reads `?theme=` too. The
`<bobcat-spec>` element follows the page it sits on; see
[living documentation](living-docs.md#light-and-dark).

## How a test run finds it

A Bobcat run -- `dotnet test` on a spec project, `bobcat run`, the supervisor, a resident runner --
**probes `GET /api/ping` once at startup with a tight timeout.** If something answers, the run
publishes its progress there as it goes. If nothing answers, the run publishes nothing for its whole
life and is otherwise unaffected.

That is the one rule the whole design hangs on: **a test run is never slowed or failed by the UI.**
Starting `bobcat ui` halfway through a run does not attach that run; the next one will appear.

| Variable | What it does |
|---|---|
| `BOBCAT_MONITOR_URL` | where a run looks for the UI; `http://localhost:5525` by default |
| `BOBCAT_MONITOR=0` | do not publish at all, not even the probe |
| `BOBCAT_MONITOR=1` | a console is expected: the probe waits up to 5s for it instead of 250ms (a resident runner sets this on every child) |
| `BOBCAT_RUN_TAG` | an opaque label stamped on the run -- a ticket, a build number -- and shown with it |

**A test suite that runs sample specs should not publish to your console**
([bobcat#907](https://github.com/JasperFx/bobcat/issues/907)). A suite that builds a sample Event
Model, or runs a sample spec project in a scratch folder, would otherwise push that model to whatever
answers on 5525, where it sits beside your real ones. Set `BOBCAT_MONITOR=0` for such a suite (a
module initializer in the test project does it for the process and every child it launches), and give
a test that wants a run published a console of its own through `BOBCAT_MONITOR_URL`. Every test suite
in the Bobcat repository does this. As a backstop, the UI forgets an Event Model half pushed from a
checkout under the system temp folder after an hour (see
[Where it keeps things](#where-it-keeps-things)).

The full publisher vocabulary is in [What a Run Publishes](monitor-design.md).

## The run board

The home page, at `/runs`. **A row per suite**, where a suite is the repository plus the suite name,
so two worktrees of one repository are one suite and the branch stays a property of each run. A
row shows the suite's latest result, a **five-run history strip** (oldest at the left, newest at the
right -- each segment a link to its run, its tooltip giving the verdict, age, branch, the passed,
failed and skipped counts, when it started and how long it took) and, when
a [resident runner](#run-buttons) is attached for the suite, the runner's state and its `▶ Run all ·
cold` button. Suites with a live run sort first, then the rest by their most recent run; a runner
whose suite has not run yet still has a row, so there is something to press before anything has run.

When the latest run was of only part of the suite, the row says so and keeps the last run of all of it in
view: `1 passed · only 1 of 117 ran · last full run: 41 failed`, never a plain green. A run a Run button
started is judged on the specifications it asked for. Any other run says nothing about its filter, so it
counts as partial when it ran under half as many tests as the largest run kept, for suites of ten or more.

The page states what the UI keeps (`keeps 5 runs per suite · 14 days of archive`, read from
`GET /api/retention`, so it says what *this* UI is configured with).

**A gate is one row** ([bobcat#915](https://github.com/JasperFx/bobcat/issues/915)). A gate publishes each
unit as its own run, tagged `{RunTagPrefix}/{project}.{framework}` (or the progress id in place of the prefix
when none is set), so a push gate of 18 suites used to be 18 unrelated rows. The runs that share such a prefix
are now gathered into one row above the suites, marked `gate`. It shows the prefix, the units done and failed
out of the units seen so far (`12 of 18 units done · 2 failed`), the worst verdict (a failure already in wins
while other units still run), and the time from the first unit's start to the last one's finish. Expanding it
lists the unit runs as cards, each under its unit name. The grouping reads only the run tags, so it works the
same in a plain `bobcat ui` as in a console another application hosts. A tag that doesn't end in
`.{framework}` (a ticket, or a `{plan}/{node}` with no framework) stays with its suite. If the same prefix is
run again, a unit that comes round a second time starts a new gate row. A gate's total is the units that have
published so far, because a unit that hasn't started yet hasn't told the UI it exists.

![A gate row opened: three units tagged push-gate, each a run card under its unit name, and the gate's worst verdict and time on its row](/images/bobcat-ui-gate.png)

A repository with a resolved `owner/name` is a chip that filters the board to it; a checkout with no
git remote shows its **folder name**, with the whole path in its tooltip.

**A run that ran no tests never reads green** ([bobcat#906](https://github.com/JasperFx/bobcat/issues/906)).
A run that finished with nothing passed, failed, retried or indeterminate -- in practice a test filter
that matched nothing, which exits 0 -- reads **amber, `no tests ran`**, on its row, its history
segment (an amber outline), its card and its own page, which says the run proves nothing. Skipped
tests are not tests that ran (`no tests ran (4 skipped)`). With a non-zero exit code it reads red.

**Expanding a row** shows the suite's retained runs as cards, newest first -- the first five, the
rest on request -- each with its branch and mode, its counts, its age, how long it took, **who ran
it** (the agent session that started it, `by 7f3c2a10`, or the label and link the hosting
application supplies -- see [Hosting the console](#hosting-the-console-in-another-application)), its
exports and its Eject. `Eject all (N)…` is a quiet control beside the repository filter, and it asks
before it ejects anything; the archives stay on disk. **A live run shows its overall progress under the row** whether or not the
row is expanded: tests done of the planned total (the run's own total; failing that the supervisor's,
the specs a command selected, or the runner's registered count), passed and failed so far, acceptance
specifications not yet passing (counted apart from the failures, as the run's tiles count them), elapsed time, an estimate from the suite's previous runs' durations (the median, less
what has elapsed; a suite with no history is extrapolated from its own pace), and **Go to running**.
The bar is green while everything passes, red at the first failure, and amber while the only trouble
so far is a retry. With no planned total, or once the run has finished more tests than the total said,
the bar shows how many are done and no total (bobcat#893): a suite's earlier run is not a total, since a
run does not say which filter it ran under.

![A live run: the suite sorts to the top with its progress bar, green while everything passes, and the status strip carries the same mini bar on every page](/images/bobcat-ui-live-run.png)

**Run all is offered only where it can run** ([bobcat#798](https://github.com/JasperFx/bobcat/issues/798)).
A runner that is *rebuilding* still takes the command, which the UI holds until the runner is back.
A runner that is not connected, has exited or failed to build cannot, so its row says how to start
one instead: `start a runner: bobcat resident <test host>`. Until the board's first summary arrives,
the page shows a loading placeholder rather than a partial board or a premature "No runs yet".

![A runner that went away: the strip says not connected, and its suite's row says how to start one instead of offering Run all](/images/bobcat-ui-start-a-runner.png)

**A status strip on every page**, one line under the top navigation, the Event Model canvas
included: the attached **runner**, when there is one (its state, how long it has been up, whether it offers warm runs,
when its code was built -- or, for a runner that is not connected, when it was last seen instead of an
uptime; several runners fold into one segment with a dropdown), the **build** -- shown
only when a watched project does not compile, and then **the whole strip turns red**, with the
compiler errors a click away -- the **live run** with a mini progress bar (several live runs are a
dropdown, filtered by the board's repository filter), **watch** when `bobcat watch` has reported a
build, and the **connection** as a dot.

**A broken build shows where you are looking**
([bobcat#795](https://github.com/JasperFx/bobcat/issues/795)): the strip turns red on every page, the
suite's own row carries a `build failed` chip (`building…` while it rebuilds), and the suite's run
pages say the run is of the code before the break, with the compiler's errors. The build is matched
to the suite by the suite's **assembly name** and the checkout, the same identity its runs report
under, so a `Tests.csproj` that builds `BankAccountES.Tests` lights the `BankAccountES.Tests` row,
and the same suite in another worktree is not blamed. The strip's error dialog closes itself once
the next report says the build is fixed.

![A broken build: the strip is red and says the suite does not compile, and the suite's row says build failed](/images/bobcat-ui-build-broken.png)

![The same suite's run page says the run is of the code before the break and shows the compiler's errors](/images/bobcat-ui-build-broken-run.png)

- **Steps stream in** for the scenario in flight: step *n* of *N* with elapsed time, row *k* of *M*
  for a table, and the interim message of a step that is polling.
- **Retries and flakiness are reported honestly.** A pass on a retry is counted and shown as one,
  never folded into a clean pass.
- **A supervised run shows its topology**: the lanes and what each was handed, what is running in
  each right now, recycled resources, worker faults with their exit code and standard error, stalled
  tests, and peak worker memory when sampling is on. Once the run finishes, its Workers block says
  how they ended instead: how long the run took, its final counts, the lanes and how many crashed,
  with nothing left "in flight" or "running now". An orphaned run keeps its last progress line, as
  what was last heard.
- **Foreign suites count too.** A supervised run of a plain xUnit or TUnit suite that publishes no
  scenarios of its own still gets per-test progress, forwarded by the supervisor in the framework's
  own words -- Passed, Failed, Skipped and so on.
- **Orphans render as orphans.** A run whose process died without finishing is marked orphaned
  rather than "running" forever: a run the UI hears nothing from for 30 seconds (three of the
  publisher's heartbeats; `BOBCAT_MONITOR_ORPHAN_SECONDS` changes it, zero turns it off) loses its
  progress bar, gains an Eject button, and is evicted like a finished run. Its next event, should the
  publisher only have been slow, makes it live again. A restarted UI orphans any run whose archive has
  no finish, as before.
- **The tag, session and command a run was launched with travel with it.** `BOBCAT_RUN_TAG`, the
  agent session that started the run and the console command that caused it are on the run's state in
  the board and on its page, for the views that show them.
- **Several repositories on one box** are told apart by a repository filter, and a supervised run
  across several worker processes is one card, not one per worker.
- **A project that no longer compiles says so**, in the status strip on every page, with its
  first compiler errors a click away: `bobcat watch` reports each rebuild to the UI, and so does
  `stoat runner` for a resident runner it rebuilds. Until the build is fixed, the suite's runs are of
  the code before the change that broke it.

**A run's page** opens from its card. It leads with a breadcrumb trail -- `Runs › suite › run` --
whose run segment carries the run's identity (when it started, its tag, its branch), then the run's
header: when it started, one labelled clock (how long it took, or how long it has been going), its
tag, the checkout and branch (the full path is the tooltip), its mode and the command that caused it,
and the agent session if any. Summary tiles count passed, failed, running, no result yet and passed
on retry, and while the run is live the same overall progress bar the board's suite row shows:
done of the planned total, elapsed and an estimate, green until the first failure and red after it. Down the side is a **table of contents**: the suite tree, suite › feature › scenario,
with a live status on every node and the counts per feature. A tile or a chip filters it and the
page by status (an acceptance specification not yet passing has a tile and a chip of its own,
`?status=acceptance`, and is not among the failed), clicking a node scrolls to it, **Go to running** scrolls the running scenario into
view, and **follow** keeps it there as the run advances. A passed scenario is folded to its line;
a failed or running one is open on its specification, and any of them opens with a click.

![A run's page: the trail back, the run's identity, Re-run failed and Run again, the tiles, the table of contents and the scenarios by feature, a failed one open on its specification](/images/bobcat-ui-run-page.png)

Filtering to **failed** (a tile, a chip, or `?status=failed` in the URL) leaves just the failures,
each open on its specification: which steps failed, the named comparisons that did not hold, and the
`Given` the scenario started from.

![The same run filtered to its failures, each open on its specification with the cells that disagreed](/images/bobcat-ui-run-page-failed.png)

**Big suites** ([bobcat#801](https://github.com/JasperFx/bobcat/issues/801)):

- **The tree goes as deep as the suite does.** A Bobcat specification sits under its feature. A
  supervised xUnit or TUnit test has no feature, so it sits under the namespace and class its name
  gives: `Tests.Services.AlertTests.raises_once` is `raises_once` under Tests › Services › AlertTests.
  A level that only leads to one other level is shown as one node (`Tests.Services`), and every node
  carries the counts of everything beneath it.
- **Fold and unfold** any node with its ▸/▾, on the rail or on the page (they share one state), or
  all of them at once with ⊟ / ⊞ beside **follow**. On a run of more than 100 scenarios a node that
  passed starts folded, so what failed or is running is what you see on arrival. A status filter
  shows everything it matches unfolded, and **Go to running** or a link into a section unfolds the
  way to it.
- **Zoom into** any node with ⤢: it becomes the whole page, its tiles and counts included. The trail
  grows a crumb per level (`Runs › suite › run › Tests › Services`), so the run segment goes back to
  the whole run and each level back to itself. **Go to running** zooms out when the running test is
  outside the node.
- **The zoom and the filter are in the URL**: `?in=suite:Tests.Services&status=failed` arrives
  zoomed and filtered, and a crumb keeps the filter as it zooms out.

A supervised run of Bobcat's own 1,260-test `Bobcat.Tests` on four workers opens as its namespaces,
each folded to one line with its count, rather than one list of 1,260 lines. Everything passed, so
every namespace starts folded; a namespace with a failure would be the one open, down to the failed test:

![A 1,260-test xUnit suite on arrival: the workers, then every namespace folded to one line with its count](/images/bobcat-ui-big-suite.png)

Zoomed into `Runtime`, the page is that namespace's 216 tests: the tiles count only them, the
trail reads `Runs › Bobcat.Tests › run › Bobcat.Tests › Runtime`, and each test class is a folded line
with its count.

![Zoomed into Runtime: its classes folded, a crumb per level back out](/images/bobcat-ui-big-suite-zoomed.png)

Each scenario has a page of its own at `/runs/{runId}/specs/{Feature}/{Scenario}` -- a URL you can
paste into a pull request, with the same trail back, `Runs › suite › run › feature › scenario`, whose
feature segment is the class for a supervised xUnit test --
that renders the specification the test produced: each step with its
verdict and duration, each named comparison judged on its own (`✗ count: expected '12', got '0'`),
tables as grids, the scenario's own reports beneath the steps (what the system did, as grids -- a
failing scenario's, or every scenario's on a `--verbose` run), and an exception in a panel at the
foot of the page with Bobcat's filtered frames.

The board loads in one request however many runs it holds: a summary per run, with its events
fetched only when its page is opened or while it is live. The attached runners and the build reports
are pushed to the page as they change, so nothing on it polls.

![A failed specification on its own page: the trail back, Run again and Run Sets, and a set comparison with a missing row and an extra one](/images/bobcat-ui-spec.png)

### Run buttons

The **Run again**, **Re-run failed**, **Run *feature*** and (on the canvas) **Run this slice**
buttons work when a
[resident runner](resident-runner.md) is attached for that suite:

```bash
bobcat resident ./artifacts/MySpecs
```

A runner registers what its suite specifies, and the buttons send it the identities to run, **cold**
(a fresh test host on the current code) or **warm** (a test host kept open between runs). Every
button says which it will send -- `▶ Run again · warm` -- from the choice remembered in your browser,
which the Cold / Warm switch in the dialog changes for every button at once; a runner with no warm
host gets a cold run, and the button says so.

**With one runner to run it, a press runs it**, and the button follows the run to its result, `1 passed`
or `1 failed`, with a link to it. The dialog opens when there is something to decide: several runners, one
that cannot take a command, or one in another checkout than the run on the page, since running in the
wrong worktree tests the wrong code. **▾** beside the button always opens it. With no runner attached, the button says how to start
one.

The board gives every attached runner a row for its suite, before anything has run, with its state
and a **Run all** button that runs its whole project; the status strip names the runner on every
page. The row's `runner` link opens its page, at
`/runners/{runnerId}`: every specification it can run, by feature, with the steps each one plans,
and a run button for each feature and each specification. An outline, a search box and a **#** link beside each
specification work as they do on the [Specifications tab](#the-specifications-tab). It is the UI's `bobcat preview`, and like
it shows templates (`{amount}`) rather than values, because nothing has run — except a table written
as a constant at the call site (a raw string literal, or a `nameof` interpolation), which is a build
fact like the template and is drawn as a grid under its step, with no verdict column (bobcat#827). A
table built at run time or passed through a variable shows the sentence only. A run page's **Run again** runs every
specification that run ran, whatever happened to them. Over the API, a command can name `"all": true`
in place of `specs` or `feature`: the UI resolves it to every identity the runner registered.

![A runner's page: Run all for its 122 specifications, then each feature with Run feature and each specification with its planned steps and Run](/images/bobcat-ui-runner.png)

A run a button started says so on its card and on its live progress panel -- `Run 2 in feature Bank ·
warm · from bobcat-ui`, or `Run all` -- and while it runs, how many scenarios have finished of the
specifications it selected, which is also the planned total its bar is drawn against.
On a specification's page, **Run again** moves the page to the new run's result as soon as it has one, and
Back is the result it was pressed on. When any later run in the same checkout has run the specification, its
page says so: `Newer result: passed`, with a link. **Previous** and **next failure** (or `p` and `n`)
step through the run's failures.

The board keeps the latest finished runs of each suite (`BOBCAT_MONITOR_RETENTION_RUNS`, 5 by
default), so pressing buttons can evict the run a page is open on. That page then says the run was
evicted and where its archive is, rather than calling it unknown.

A resident runner relaunched on a rebuild registers again but runs nothing, so the UI follows it in
three ways. The latest run of its suite is marked **from before the last rebuild** (the runner says
when its host was built). Specifications it no longer has are dropped from the canvas's slices (a new
one reaches the canvas with the next run). And pressing Run on an earlier run's page for a spec
renamed since says the runner no longer has it, instead of blaming another suite. Re-running on a
rebuild automatically is not done: a run nobody asked for costs a database and a CPU.

### Exports

Every card exports its run, and so does `GET /api/runs/{runId}/export?format=…`:

| Format | |
|---|---|
| **CTRF** | the default and the richest -- retries, attempts, flakiness and steps all have fields of their own |
| **JUnit XML** | lossy, for the CI systems that ingest nothing else |
| **NDJSON** | the raw event stream the run published, exactly as it arrived |

## The Specifications tab

The **Specifications** tab shows every specification of the spec projects the UI was pointed at, Given/When/Then
with its values, [read from their builds](reviewing-specifications.md) with nothing run. As it opens there is no
verdict, no timing and no run button. It is for reading a suite and reviewing it, which a database that isn't up can't
hold back.

- Specifications are grouped as an Event Model reads: chapter, slice (or feature, for a spec bound to no slice),
  then rule. Each spec keeps the order it has in its file.
- A pending specification is marked pending. A theory lists its example rows, with its parameters as `<name>` in
  the steps.
- Values are in italics. An expression the generator could not follow is shown as written and marked, and under that
  spec sits its last run's steps, labelled current or stale against the source as it is now.
- Each spec links to its file and line through a `vscode://` link, which VS Code and Cursor open.
- A search box narrows by title, rule or step text. **Print** gives a clean page: the header, the status line and the
  controls are left off.
- The outline on the left lists each slice and its specifications, and goes to the one you click.
- The search, the chosen project and the results switch are in the page's address, so the page as it stands can be
  shared. **#** beside a specification is a link to that specification.

**Results**, off unless switched on, adds how each specification last ran, with a link to that run's page for it, and
a link from a slice to the Event Model when the model has it. It reads the runs on the board that were of the same
checkout; a theory reads as its worst row, and a result from before the last build says so. With a
[resident runner](resident-runner.md) of the suite attached, each specification and each slice has a run button.

The UI reads each project's newest `bin/*/*/<project>.dll` and reads it again when it is rebuilt, so **Reload** after a
build is enough. It never loads or runs the assembly. With no spec project found, the tab says where it looked; start
the UI with `--specs` to name one. The same page, as one file, is `bobcat preview --html`.

## The Flakiness tab <Badge type="tip" text="1.7.0" /> {#the-flakiness-tab}

The **Flakiness** tab lists each specification that was retried in a run the UI holds, or that
[`bobcat soak`](bobcat-tool.md#soak-ui) measured, with both side by side:

- **Retries**: how many runs retried it, how many of those still failed, and the last retry's reason;
- **Newest soak**: how many runs failed and the 95% range, how the soak ran it, when and at which commit, the
  causes with their counts, and where each [capture](bobcat-tool.md#soak-captures) of a failed attempt is.

A specification only soaked is listed too, which is how one that never needed a retry shows it is stable. The UI
keeps the last 200 soaks while it runs; `GET /api/flakiness` serves the tab's lines as JSON.

## The Event Model canvas

At `/event-model`. **The canvas draws the Event Model** -- chapters, slices, and each slice's trigger,
command, aggregate, events, read models and external systems in the usual lanes -- with the same
`@jasperfx/event-model-vue` renderer CritterWatch uses, so a model looks the same in both.

![The Event Model canvas, found to the K9CRUSH board's home check slices: AcceptHomeCheckAssignment green from its passing specification, with a check on each card it touched, and RequestHomeCheck in the orange of drift because its specification did not run](/images/bobcat-ui-event-model.png)

### What a slice shows

Beyond the lanes, the canvas draws what the model says about each slice, when the producer said it. A
Bobcat 1.2 `import-event-model` of a dcb.events Playground model or a typed EM Spec board says most of
it; an application declares the rest with JasperFx 3.17's fluent verbs (`Tag`, `Reads…By`, `Refuses`,
`Actor`, `Every`, `FromScreen`, `Describe`, `Shape`).

- **A consistency boundary.** A command that reads by tag decides inside a Dynamic Consistency
  Boundary: its column gets a dotted rule and a pale wash, and its event cards carry the tags they are
  tagged with as chips. Select the slice and a **Consistency boundary** panel appears under the canvas,
  in the dcb.events shape: each read (a model or a projection, by which tag, from which command member),
  the events it folds, the resulting query, the projections declared outside the boundary, and the ways
  the command refuses. All of it is implementation, so the behaviour view (see Reading it) leaves it out.
- **Who, when and through what.** The trigger card badges the slice's actor, and the filter bar offers
  one chip per actor. A scheduled automation's header says its cadence (`every 5m`, `cron 0 9 * * MON`).
  A named screen is a card of its own in the wireframe lane. A description, of a slice or of an element,
  shows on hover.
- **Fields.** Select a card whose type has a shape and a **Fields** panel lists its fields with their
  flags (identity, tag, generated, pii) and mappings. Pick a field and its trail lights up across the
  slice: the cards whose type carries the field, or that its mapping points at, stay lit and the rest
  fall back. A field nothing in the model supplies is marked `?`, and the slice header carries the count
  of those questions.
- **Specifications read from the build** (bobcat#967). In a slice's drawer, each bound specification shows its steps
  with their values as the [Specifications tab](#the-specifications-tab) does, above how it last ran. A spec the
  build binds to the slice that the model on the canvas does not list (a model pushed without its spec half) is
  listed under **Also bound to this slice in the build**.
- **Examples.** When a bound specification carries the example it states (on JasperFx 3.18, `import-event-model`
  writes the board's examples and the generator carries each projected spec's), the canvas adds a strip under the
  lanes and every such slice fills its part of it: one pill per specification, with the scenario name and a
  dot for its outcome in the selected run (green passed, red failed, an amber ring not run, a grey ring with no
  run). The pill's tooltip gives its given / when / then lines with the values inline; click the pill and the
  example opens in a panel under the canvas, its lines uncut, until you click the pill again, its × or press
  Esc. Opening an example does not open the drawer. The strip scrolls rather than grows. A pending example is
  written muted. The slice's own verdict badge is unchanged.
- **Rules, questions and guesses.** On JasperFx 3.19 an application's `EventModelDefinition` can give a
  slice Example Mapping rules (`.Rule("…")`) and questions (`.Question("…")`), and mark a hint it guessed with
  `.Inferred()`. The examples strip then lists each rule over the specifications that claim it, marks a rule
  nobody has an example for (`no examples`) and one only a specification claims (`not declared`), and colours a
  rule from the selected run: green when every claiming specification passed, red when one failed. A question
  is a red card in the wireframe lane, counted in the slice header; a slice with many rules shows a muted
  `split?`. A guessed hint is a dotted hotspot card labelled `Inferred` until someone decides it. Bobcat's own
  producers write them too: a projected specification [claims a rule](marker-steps.md#rule) with `Rule = "…"`,
  `import-event-model` carries the rules a dcb.events or ESDM model states, and it marks every hint it guessed
  [`.Inferred()`](bobcat-tool.md#reimport-inferred).
- **Labels in the domain language.** An application written in English for people who read another
  language puts `[EventModelLabel("…")]` on its types, members and record parameters (see
  [Labels in the Domain Language](https://shared-libs.jasperfx.net/event-modeling/declaring#labels-in-the-domain-language)).
  The canvas then shows the labels on the cards, in the header of a slice named after a labelled type, in
  the Fields panel, on the stream rows and in the Consistency boundary panel, and the example lines name
  events, read models and values by them. A card's tooltip gives the code name. Slice names, links and run
  outcomes still join on the code's names, so a label changes only what people read. The application's push
  and the specifications' push read the labels from the same attributes, so they differ only when one of them
  was built before a label changed. Then the newest push decides the label, the slices keep their places, and
  every slice holding the type wears a ≠ on its header with both labels on the tooltip until the other half is
  pushed again.

Click a slice and the drawer lists the specifications bound to it, each with its example in the same
given / when / then lines the canvas's example panel shows, its outcome in the selected run and the types it touched,
and puts the same facts beside them: the slice's description,
its actor, schedule and screen, the reads inside its boundary, the reasons it declares it refuses, its
rules with where each stands in the selected run, its open questions, and the hints marked as guesses. Each
specification names the rule it claims.

![A slice's drawer: AcceptHomeCheckAssignment's pattern, the aggregates its import guessed, Run this slice, and its specification with its example, its steps from the selected run and the types it touched](/images/bobcat-ui-event-model-slice.png)

A specification that refused the command for a reason the slice does not declare says so under that
specification. On the canvas, a card whose type a bound specification touched in the selected run wears
a small ✓, with the specifications that touched it on its tooltip.
For a labelled slice the drawer's title is the label, with the slice's code name under it, and the reads,
the examples and the touched types go by their labels as on the canvas. A link to the slice from a run or a
specification page shows the label too, with the code name on its tooltip.

A model from a producer below JasperFx.Events 3.17 carries none of these members and draws exactly as it
did before.

### Getting a model onto it

A push names a **model** and a **source**, and the canvas merges every source naming the same model,
so each producer contributes what it can see. A model usually has two halves, and they come from two
different places.

**The application's half, from the application.** Its handlers, endpoints, aggregates and
projections, and any overlay registered in `Program.cs` with `AddEventModel`, can be described only by
the running application, and **nothing pushes them for you**:

```bash
dotnet run --project src/MyApp -- event-model --url http://localhost:5525/api/event-model
```

**Live, as you edit.** `watch-event-model` rebuilds the application on each change and pushes the
model again, and starts a `bobcat ui` (with `--no-browser --idle-shutdown`) if none is answering:

```bash
bobcat watch-event-model src/MyApp
```

**The specifications' half, from a spec run.** A run that finds the UI publishes **only what its spec
assembly declares**: the slices its `[BobcatSpec]` tests are bound to, the roles their steps stamp, and
the specification identities that run outcomes join on. It never brings the application's handlers,
its overlay or anything else the application derives. Wolverine's BankAccountES sample shows the
difference: its spec runs publish 9 slices, while its 13 slices, the trigger labels from the overlay in
`Program.cs` and the events its handlers really emit reach the canvas only from the application's push.
A spec half is published under a source named for the spec assembly, and with the same
never-slow-never-fail rule as everything else a run publishes.

The halves merge only when they name the same model: Wolverine names the application's model for its
`ServiceName`, and `[assembly: EventModelName("…")]` names the spec assembly's. A spec half whose name
looks like a misspelling of the model the UI is serving (`BankAccountES.Tests` beside `BankAccountES`)
is not published, and the run says why on standard error. **`dotnet test` does not show that
message**; run the test project's executable directly to see it.

**From an eventmodelers.ai board**, while you import it:

```bash
bobcat import-event-model board.yaml --url http://localhost:5525
```

**Hotspots that compare sources need both halves.** A **sources disagree** hotspot is not pushed by
anyone: the UI finds it when it merges a model's sources, where two of them describe the same slice
differently. In BankAccountES, the application derives that `FreezeAccount` emits `AccountFrozen` and
`AccountFlagged`, and its specification mentions only `AccountFrozen`. With only the application's
half on the UI that model has no hotspot; it appears once a spec run has published its half.

### Which model

![The Event Model canvas header, with the model switcher open on two models, each with when it was last pushed](/images/bobcat-ui-event-model-switcher.png)

The UI keeps every model pushed to it, each with when every source was last pushed and the checkout
it came from.

- **The header says how fresh the model is.** Under the model's name, each source is listed with when
  it was last pushed and the repository (and branch) it came from, so a model nobody has pushed for a
  fortnight says so. A source stored before the UI recorded push times reads **last written**, and its
  time is its file's. When the board has runs and none is from this model's repository, a tag says that
  too.
- **A switcher, when there is more than one model.** It lists every model, newest push first. The
  choice goes into the URL as `?model=`, so a reload or a pasted link opens the same model.
- **Which model opens first.** With no `?model=`, the canvas opens on the most recently pushed model
  that has a source from a repository with runs on the board, or failing that the most recently pushed
  model of all.

The same lists are on the wire: `GET /api/event-models` lists the models with their sources, and
`GET /api/event-model?name=…` reads one. A bare `GET /api/event-model` still serves the model pushed
last.

**Taking a half out of a model.** A source that no longer pushes, such as a renamed spec assembly or an
old build's export, keeps merging into the canvas until it is removed:

```bash
curl -X DELETE "http://localhost:5525/api/event-model/BankAccountES-Tests?name=BankAccountES"
```

Without `?name=` it removes that source's half of the model a bare `GET` serves. The answer is 204 when a
half was removed and 404 when the model has none from that source. The source's next push brings its
half back.

### Reading it

- **Slices are coloured from a run.** Pick a run from the selector at the top -- the newest by
  default -- and each slice takes the colour of its bound specifications' outcomes in that run. A
  specification that did not run there, and a slice with none bound, are drawn in the orange of
  drift.
- **Hotspots** mark what needs a decision: a specification declared but still pending, or **sources
  disagree** -- two sources describing the same slice differently, shown with both claims.
- **Click a slice** to open its drill-down: each bound specification with its outcome and a link to
  its rendered page, and the types the scenario actually touched, with any the model does not declare
  called out.
- **Find a slice** by name, filter to a chapter, to slices with or without a spec, or to hotspots, and
  zoom, fit or focus. The filter chips come in labelled rows: **Domain** (A to Z), **Chapter** and
  **Actor** (in the order of the board), and **Show** (no spec, has spec, hotspots).
- **Implementation or behaviour.** The canvas opens in the implementation view, everything the code
  does: handlers, aggregates, messages and projections, and the tags and boundary of a slice that
  decides inside a Dynamic Consistency Boundary. Click **Hide implementation** in the toolbar for the
  behaviour view, the board a domain expert reads: screens, commands, events and read models. The
  arrows still join them past the hidden cards: a command points at its event, an event at the read
  model its projection feeds, and a query's read model at the trigger that asks for it. **Show
  implementation** brings the cards back. The behaviour view goes into the URL as `?view=behaviour`, so
  a reload or a pasted link opens it again, and it stays on when you switch models.

The links go both ways: a scenario bound to a slice links to that slice on the canvas, opened on that
specification and coloured from that run.

## Where it keeps things

Run history and Event Model documents live under **`~/.bobcat/monitor/runs`** --
`BOBCAT_MONITOR_DATA` moves it. Each run is one NDJSON file of the events it published. Each Event
Model has a folder under `event-models/` (bobcat#799), holding one JSON file per source plus a
`pushes.json` recording when and from which repository each source was last pushed. A UI from before
#799 kept one `event-model.{source}.json` per source beside the runs; a newer UI moves those into the
folders on startup and renames the originals `*.migrated`. A restarted UI replays all of it, so the
board and the canvas come back as they were.

Two settings bound two different things:

| Variable | Default | What it bounds |
|---|---|---|
| `BOBCAT_MONITOR_RETENTION_RUNS` | 5 | the **board**, counted per repository and suite. A run evicted from the board is *ejected*: its file moves to `ejected/` and stays there |
| `BOBCAT_MONITOR_RETENTION_DAYS` | 14 | the **archive**, by age. The only thing that ever deletes a file |
| `BOBCAT_MONITOR_ORPHAN_SECONDS` | 30 | how long a **live run** may go silent before it is orphaned -- and so ejectable, and evicted like a finished run |
| `BOBCAT_MONITOR_TRANSIENT_MODEL_MINUTES` | 60 | how long the UI keeps an **Event Model half pushed from a checkout under the system temp folder** -- a sample model a test built in a scratch folder ([bobcat#907](https://github.com/JasperFx/bobcat/issues/907)). `GET /api/event-models` lists such a half with `transient: true`; once it is older than this, the UI forgets it. A half pushed again is kept from its new push |
| `BOBCAT_MONITOR_SETTLE_SECONDS` | 30 for `bobcat ui`; off for a host that composes the console | how long a **finished or orphaned run** stays quiet before the console keeps only its summary in memory and reads its steps back from its archive |

Zero or a negative number turns any of them off. The **Eject** button on a card does by hand what the
board limit does automatically, and **a live run is never ejected**: orphaned first, then ejectable.

The board's count is per suite, where a suite is the repository plus the suite name: the repository
is the `owner/name` read from the checkout's git remote, the same identity the board's repository
filter groups by. Every branch and every worktree of a repository therefore counts against one
allowance -- five finished runs of `Bobcat.Xunit.Samples` across all of a repository's checkouts, not
five per checkout -- and the branch stays a property of the run shown on its card. A run whose path
is not a checkout on this machine (one published from another box) is grouped by that path.

When all of those are re-runs of part of the suite, its last whole run is kept as well, one over the
count, so the board can still say how the suite stands. A whole run is one within a tenth of the largest
on the board.

The same settings also read as configuration keys, `Monitor:DataPath`, `Monitor:RetentionRuns`,
`Monitor:RetentionDays`, `Monitor:OrphanSeconds`, `Monitor:SettleSeconds`, `Monitor:TransientModelMinutes` and
`Monitor:IdleMinutes`, which win over the variables when both are set.

### Finished runs live in their archives

A finished run's steps, cells, exceptions and earlier attempts are only read when someone opens that
run, so the console does not keep them in memory. Once a finished (or orphaned) run has been quiet for
`BOBCAT_MONITOR_SETTLE_SECONDS`, it *settles*: the console keeps its counts, a verdict per
specification, its failures with their messages and its retried tests, and writes those to a
`{runId}.summary.json` file beside the run's `.ndjson` archive. Opening the run, `run-status`,
`failing-tests`, `failing-spec` and the exports read the rest back from the archive, so they answer
exactly as before. A restart loads each settled run from its summary file rather than replaying its
archive. A summary file that no longer matches its archive (a late event, or an older console) is
ignored, and that archive is replayed as before.

An event that arrives for a settled run, a straggler after the run finished, puts the run's detail back
in memory; it settles again once it goes quiet. If a settled run's archive is deleted by hand, the board
keeps the card and its counts, and opening the run says the archive is gone.

The grace period is 30 seconds, in `bobcat ui` and in a host that composes the console with
`AddBobcatUi` alike (since Bobcat.Ui 1.3; 1.2.9 settled only in `bobcat ui`). Zero or less never settles,
which keeps every run's detail in memory.

A host's own code chooses what it reads (bobcat#911). `RunProjection.Outcomes` is on every run, live or
settled, and carries the counts, a verdict per specification, the failures and the retried tests: that is
what a board-wide reader wants. `MonitorRunRegistry.ReadDetailAsync` hands a reader one run's full detail,
folded from its archive when the run has settled. `RunProjection.ResidentScenarios` is only the detail held
in memory, null once the run settles, so it is for a reader of live runs. `RunProjection.HasDetail` says
which a run is. 1.3 renamed `RunProjection.Scenarios` to `ResidentScenarios` so that code written against
the old name stops compiling rather than reading an empty collection, and made `AgentQueries.RunStatus`,
`FailingTests`, `FailingSpec` and `ExportRun` return `Task<string>`.
For the global tool the environment is the practical way to set them, so the variables above are the
spellings to use.

## Querying it from the command line


The same runs and model are readable as JSON from the `bobcat` tool, which is how an AI agent reads
them: `bobcat failing-tests`, `bobcat failing-spec`, `bobcat slice-coverage` and the rest. See
[Querying Runs from the Command Line](agent-queries.md).

For a run kept as a file rather than watched live -- a CI artifact, say -- see the
[JSON results file](bobcat-tool.md#results-file) and the [HTML results page](bobcat-tool.md#results-page),
which renders a scenario with the same components the UI uses.

## Hosting the console in another application

The console is also a NuGet package, **`Bobcat.Ui`** (since Bobcat 1.2.3), for an ASP.NET Core application that wants to
serve the run board and the Event Model beside endpoints of its own. `bobcat ui` is that same package
hosted by itself, so every route is the same in both: `/api/ping`, `/api/ingest`, `/api/runs`,
`/api/event-model`, the exports, `/api/runners`, `/api/agent/*` and the page.

```bash
dotnet add package Bobcat.Ui
```

It targets `net10.0` and brings `JasperFx`, `JasperFx.Events`, `WolverineFx.Http`, `WolverineFx.SignalR`
and `WolverineFx.RuntimeCompilation` with it. The page is embedded in the assembly; there is no
second package of static files.

The host calls `UseWolverine` itself and adds the console to it:

<<< ../src/Bobcat.Ui.Tests/ComposingHostTests.cs#composing-host{cs}

| Call | What it does |
|---|---|
| `opts.IncludeBobcatUi()` | inside `UseWolverine`: adds the console's endpoints and handlers to Wolverine's discovery, turns on SignalR, and publishes the console's live updates to it. Without it the host starts and every console route answers 404 |
| `services.AddBobcatUi(configuration, idleShutdown)` | registers the console's services and reads the [`Monitor:*` settings](#where-it-keeps-things). Pass `idleShutdown: false` in a host that does other work: the idle ceiling stops the whole application |
| `app.UseBobcatUiActivity()` | first in the pipeline; counts requests for the idle ceiling |
| `app.UseBobcatUiSpa()` | serves Bobcat's page at the root. The page answers every unmatched `GET` outside `/api` with its own `index.html`, so a host with a single-page application of its own leaves this out and keeps the endpoints |
| `app.MapWolverineSignalRHub(BobcatUiHost.HubRoute)` | maps the hub at `/api/messages`, where the page listens for live updates |

**The Specifications tab in a composed host.** `Bobcat.Ui` references no Bobcat library, so it never reads a spec
assembly itself. It serves `GET /api/specifications` from an `ISpecificationSource`, and the default one serves an
empty list. `bobcat ui` supplies one that reads the spec projects it was pointed at. A host that wants the tab
registers its own after `AddBobcatUi`, returning the document `bobcat preview --json` prints, wrapped as
`{"suites":[{"review":{…},"snapshots":{}}],"searched":[]}`.

**Who ran a run.** A run carries the agent session that started it (`Session`, from
`CLAUDE_CODE_SESSION_ID`), and the page shows it on each run card and on the run's page. Bobcat knows
neither what a host calls a session nor where its page for one is, so by default it shows the id,
shortened. A host that does know passes `DescribeSession` on the overload of `AddBobcatUi` that takes
options ([bobcat#906](https://github.com/JasperFx/bobcat/issues/906)):

<<< ../src/Bobcat.Ui.Tests/SessionLinkTests.cs#describe-session{cs}

The page asks `GET /api/session-links/{session}` once per session and shows the label, linked to the
URL. A URL is kept only when it is a path on the host (`/agents/…`) or an `http(s)` address. A hook that
returns null or throws reads as no hook, so it can never break the board.

After `AddBobcatUi` the host can resolve what the console keeps and build on it: `MonitorRunRegistry`
(the runs, live and archived), `EventModelStore` (the Event Model, one document per source, merged on
read), `RunnerRegistry`, `BuildStatusRegistry`, `IRepositoryIdentity` and `SignalRBatchAccumulator`.

A run read from `MonitorRunRegistry` (`Find`, `All`) carries what its publisher said about it, the same
whether it arrived live or was rebuilt from its archive after a restart. A run archived before a
publisher sent one of these reads it as null.

| Member | What it says |
|---|---|
| `RunProjection.AcceptanceFailing` | Acceptance specs that failed outside strict mode, as the publisher counted them. In neither `Passed` nor `Failed` |
| `RunProjection.DroppedEvents` | events the publisher dropped on the way to this console. When set, the scenarios may be short while the counts are complete |
| `ScenarioProjection.ParentSpecId` | for one row of a data-driven spec (a theory case, a `[TestCase]`), the method's identity, which is what a slice binds. `Uid` is the row's own |
| `ScenarioProjection.Lifecycle` | `Acceptance` for an Acceptance spec, null for a Regression one |

`GET /api/runs` and `GET /api/runs/{id}` serve the same four as `acceptanceFailing`, `droppedEvents`,
`parentSpecId` and `lifecycle`.

A host that keeps something derived from the runs can follow them as they change (bobcat#887, bobcat#885):

| `MonitorRunRegistry` member | What it does |
|---|---|
| `Changed` | raised after every ingested batch and after the orphan sweep orphans a run, outside the registry's lock. Unchanged |
| `RunsChanged` | raised right after `Changed`, at the same moments, with a `RunChanges`: `Runs` (every run the change touched, in the order the batch first named it), `Finished` (those that finished with it), `Orphaned` (those the sweep orphaned) and `Removed` (finished runs the board ejected to stay under its per-suite cap). Ejecting by hand and the archive's age sweep raise neither event |
| `ReadRuns(runIds, reader)` | `ReadAll` for the named runs only, under the same lock; a run the board does not have is left out |
| `RunProjection.ResidentScenarios` | the scenarios a reader sees, less the supervisor's forwarded mirrors, while the run's detail is in memory; null once it settles ([above](#finished-runs-live-in-their-archives)). Computed once per change to the run's scenarios and reused by every read until the next one, as a read-only collection. `RunProjection.ScenarioCount` is its count, settled or not |
| `RunProjection.Outcomes` | the run's counts, a verdict per specification, its failures and its retried tests, on every run, live or settled |
| `ReadDetailAsync(runId, reader)` | `reader` over one run's full detail, folded from its archive when the run has settled; the answer's `State` says when there is no such run or its archive is gone |

| `EventModelStore` member | What it does |
|---|---|
| `Models()` | every model, newest push first. `EventModelSummary.Slices` counts the merged model's slices, and each source's `EventModelSourceSummary.Slices` the slices that half brought |
| `Remove(source, name)` | takes one source's half out of the model `name` (or, with no name, the model a bare `Read()` serves), on disk too. True when there was such a half. `DELETE /api/event-model/{source}` ([above](#which-model)) calls it; a host calling it directly publishes `EventModelChanged` itself if its page should redraw |

**A run says which agent session started it.** `RunProjection.Session` is `BOBCAT_AGENT_SESSION` from
the run's environment when that was set, otherwise `CLAUDE_CODE_SESSION_ID`, and null for a run started
with neither -- a person's run, a run from an older publisher, or a run a console command asked for.
Beside `RunProjection.Tag` (`BOBCAT_RUN_TAG`, a plan node, say), it is how a host lines test progress up
with the agent activity it shows. A host that launches agents can set `BOBCAT_AGENT_SESSION` for them
to name the session in its own terms. Both survive the archive, and both are on `GET /api/runs` as
`session` and `tag`. `GET /api/runs?session=<id>` and `?tag=<tag>` narrow the list to an exact match,
and together to runs matching both; `GET /api/agent/runs?session=<id>` (`bobcat list-runs --session`)
does the same for the [command-line queries](agent-queries.md#your-own-runs).

**Bind 5525 if runs should arrive with no configuration.** Every Bobcat publisher probes
`http://localhost:5525` unless `BOBCAT_MONITOR_URL` says otherwise. A host that owns that port is the
console as far as a test run can tell, and `bobcat ui` started beside it
[stands aside](#launching-it) rather than failing on the port.

## Troubleshooting

**"A console is already listening on http://localhost:5525 … so this one is standing aside."** Not an
error, and the exit code is 0: another `bobcat ui`, or an application
[hosting the console](#hosting-the-console-in-another-application), already serves that address, so
open it there. For a second console, run this one with `--port` and name it in `BOBCAT_MONITOR_URL`.

**"Could not listen on http://localhost:5525 … Something else holds the port, and it is not a Bobcat
console."** Whatever has the port does not answer `GET /api/ping` as a console does. Stop it, or run
this one with `--port` and point publishers at it with `BOBCAT_MONITOR_URL`. To see what holds the port:

```bash
lsof -i tcp:5525          # macOS and Linux
```

**A run never appears.** The probe happens once, at the start of the run, so a UI started afterwards
misses that run. Check that `BOBCAT_MONITOR` is not `0` and that `BOBCAT_MONITOR_URL`, if set, names
this UI.

**The canvas says there is no model.** Nothing has pushed one yet: use one of the
[sources above](#getting-a-model-onto-it).

**Slices stay uncoloured.** The selected run has no scenarios whose identities the model's slices
bind. Pick a run of the spec suite that binds them, and see [Spec Identities](spec-identities.md) for
how the join works.
