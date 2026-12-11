# The docs' screenshots

`shoot.sh` retakes every screenshot of the Bobcat UI in `docs/public/images/` (the table below says which page shows
each one):

```bash
build/screenshots/shoot.sh
```

What it does, in order:

1. Builds the `bobcat` tool as it ships (Release, the UI embedded), and in Release the suites the demo runs:
   `Bobcat.Xunit.Samples`, `Bobcat.Tests`, `Bobcat.EventModel.Tests`, `Bobcat.Generators.Tests` and `Bobcat.Xunit.Tests`.
2. Starts `bobcat ui` on an ephemeral port, never 5525, with `HOME`, `TMPDIR` and the console's data
   (`BOBCAT_MONITOR_DATA`) in a new folder under `$TMPDIR`. It never reads or writes `~/.bobcat`, and never talks to a
   console already running on this machine.
3. Starts `proxy.mjs` in front of it. Every run, runner, build report and Event Model push in the demo goes through the
   proxy, which rewrites this checkout's path to `/code/bobcat`, a branch to `main` and the home folder to `~`. A
   repository travels as a throwaway checkout in the temporary folder whose remote names the public repository, so the
   console still reads `JasperFx/bobcat`. A body that still names the user or the home folder is refused, not stored.
4. Seeds it with real runs, each from a clean environment and a made-up agent session (`7f3c2a10`):
   - the public K9CRUSH board, imported with `bobcat import-event-model` as the `CritterCrush` model;
   - the recorded supervised run of CritterStackSamples' `CritterCrush.Specs` in
     `src/Bobcat.Ui.Tests/Fixtures`, with its checkout, session and tag replaced and its times moved to three hours ago
     (`seed.mjs crittercrush`);
   - `bobcat run` of `Bobcat.Xunit.Samples`, which also writes the HTML results page. The samples fail on purpose:
     they exist to show how every outcome renders;
   - a resident runner for the samples, and four presses of its Run buttons (`seed.mjs commands`);
   - a supervised run of `Bobcat.Tests` on four workers, then a gate of the three smaller suites tagged
     `push-gate/{project}.net10.0`.
5. Captures with Playwright (`capture.mjs`): Chromium, light theme, 1280 wide at twice the pixels, UTC, en-US. It
   takes three passes: everything with the runner attached; then with the runner stopped and with a failed build of
   the samples reported (`seed.mjs build`); then a second `Bobcat.Tests` run on one worker, captured while it runs.
6. Stops everything and deletes the folder.

| Image | Page |
|---|---|
| `bobcat-ui-run-board.png` | bobcat-ui.md, the top and *The run board* |
| `bobcat-ui-gate.png` | bobcat-ui.md, *The run board* (a gate is one row) |
| `bobcat-ui-live-run.png` | bobcat-ui.md, *The run board* (a live run) |
| `bobcat-ui-start-a-runner.png` | bobcat-ui.md, *The run board* (Run all only where it can run) |
| `bobcat-ui-build-broken.png`, `bobcat-ui-build-broken-run.png` | bobcat-ui.md, *The run board* (a broken build) |
| `bobcat-ui-run-page.png`, `bobcat-ui-run-page-failed.png` | bobcat-ui.md, *The run board* (a run's page) |
| `bobcat-ui-big-suite.png`, `bobcat-ui-big-suite-zoomed.png` | bobcat-ui.md, *The run board* (big suites) |
| `bobcat-ui-spec.png` | bobcat-ui.md, *The run board* (a scenario's page) |
| `bobcat-ui-runner.png` | bobcat-ui.md, *Run buttons* |
| `bobcat-ui-event-model.png` | bobcat-ui.md, *The Event Model canvas* |
| `bobcat-ui-event-model-slice.png` | bobcat-ui.md, *What a slice shows* |
| `bobcat-ui-event-model-switcher.png` | bobcat-ui.md, *Which model* |
| `bobcat-ui-results-page.png` | bobcat-tool.md, *The HTML results page* |

The docs site does not swap images by theme, so there are no dark copies.

## What it needs

- **Node** and **npm**: `npm ci` here installs the pinned Playwright, and `npx playwright install chromium` its browser.
  The script runs both when `node_modules` is missing.
- **The .NET SDK** the repository builds with, and `python3` (for a free port).
- **Docker**, for the few `Bobcat.Tests` tests that start a container. Without it they fail, and the failures show on
  the big-suite and live-run pictures.
- **The K9CRUSH board**: `CRITTERCRUSH_BOARD` names it, by default
  `../CritterStackSamples/CritterCrush/models/K9CRUSH.emlang.v3.2026-07-31.yaml` beside this checkout (public,
  JasperFx/CritterStackSamples). The script stops without it.

## Options

| | |
|---|---|
| `SHOTS_KEEP=1` | Leave the console up and the folder in place, to look around; the script prints the address. Stop the console yourself afterwards. |
| `SHOTS_WORK=<folder>` | The temporary folder (a new one under `$TMPDIR` by default). Refused inside the checkout or `~/.bobcat`. |
| `SHOTS_OUT=<folder>` | Where the images go, `docs/public/images` by default. |

`node capture.mjs <console url> <folder> <results page> [name ...]` retakes only the named shots against a console left
up with `SHOTS_KEEP=1`.

## Before committing

Look at every image. The demo names only public repositories (`JasperFx/bobcat`, `JasperFx/CritterStackSamples`), the
made-up checkout `/code/bobcat` and the made-up session `7f3c2a10`. `capture.mjs` refuses a shot whose page text names
this machine's user, home folder or temporary folder, but it reads only text: anything else in a picture that is not
from the demo (a private repository, a person's name, a token, an email address, a path on this machine) means
something leaked into the throwaway console, so find out how before committing it.

The times on the pages are relative to when the script ran, and the runs are real, so a retake differs a little from
the last one: durations, process ids, and whichever test happens to fail in this environment.
