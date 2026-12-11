#!/usr/bin/env bash
# Retakes the docs' screenshots of the Bobcat UI (build/screenshots/README.md): builds the tool as it ships, starts
# `bobcat ui` on an ephemeral port with every data path in a throwaway folder, seeds it with real runs of this
# repository's own suites and the public K9CRUSH board, captures the pages into docs/public/images, then stops
# everything and deletes the folder. It never reads or writes ~/.bobcat, and never talks to a console on 5525.
#
#   build/screenshots/shoot.sh                 everything
#   SHOTS_KEEP=1 build/screenshots/shoot.sh    leave the console up and the folder in place, to look around
#
# CRITTERCRUSH_BOARD names the K9CRUSH board export the Event Model is imported from, by default a CritterStackSamples
# checkout beside this one.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
work="${SHOTS_WORK:-$(mktemp -d "${TMPDIR:-/tmp}/bobcat-shots.XXXXXX")}"
work="$(cd "$work" && pwd)"
out="${SHOTS_OUT:-$repo/docs/public/images}"
board="${CRITTERCRUSH_BOARD:-$repo/../CritterStackSamples/CritterCrush/models/K9CRUSH.emlang.v3.2026-07-31.yaml}"
fixture="$repo/src/Bobcat.Ui.Tests/Fixtures/crittercrush-supervised-bobcat-0.60.1.ndjson"

case "$work" in
  "$HOME/.bobcat"*|"$repo"*) echo "SHOTS_WORK must be a throwaway folder outside the checkout" >&2; exit 2 ;;
esac
[[ -f "$board" ]] || { echo "no K9CRUSH board at $board: set CRITTERCRUSH_BOARD" >&2; exit 2; }

free_port() {
  local port
  port="$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')"
  case "$port" in 5525|5526|5527) free_port; return ;; esac
  echo "$port"
}
console_port="$(free_port)"
proxy_port="$(free_port)"
console="http://127.0.0.1:$console_port"
wire="http://127.0.0.1:$proxy_port"

# The machine-wide gate lock: nothing here builds, tests or serves while a gate holds it.
wait_for_gate() {
  while [[ -e "$HOME/.critter-gate/LOCK" ]]; do echo "waiting for ~/.critter-gate/LOCK"; sleep 15; done
}

pids=()
runner_pid=""
cleanup() {
  if [[ "${SHOTS_KEEP:-0}" == "1" ]]; then
    echo "left running: $console (pids ${pids[*]:-} $runner_pid), data in $work"
    return
  fi
  for pid in $runner_pid ${pids[@]+"${pids[@]}"}; do kill "$pid" 2>/dev/null || true; done
  for pid in $runner_pid ${pids[@]+"${pids[@]}"}; do wait "$pid" 2>/dev/null || true; done
  rm -rf "${work:?}"
}
trap cleanup EXIT
echo "working in $work"

# --- The tool as it ships (the UI embedded), and the suites the demo runs, all Release.
wait_for_gate
export MSBUILDDISABLENODEREUSE=1
cli="$repo/src/Bobcat.Console/bin/Release/net10.0/Bobcat.Cli.dll"
BOBCAT_MONITOR=0 dotnet build "$repo/src/Bobcat.Console" -c Release -v q -nologo
BOBCAT_MONITOR=0 dotnet "$cli" generate-ui-contracts --front-end "$repo/src/Bobcat.Ui.FrontEnd/src"
BOBCAT_MONITOR=0 dotnet build "$repo/src/Bobcat.Console" -c Release -p:EmbedFrontend=true -v q -nologo
gate_suites=(Bobcat.EventModel.Tests Bobcat.Generators.Tests Bobcat.Xunit.Tests)
for project in Bobcat.Xunit.Samples Bobcat.Tests "${gate_suites[@]}"; do
  BOBCAT_MONITOR=0 dotnet build "$repo/src/$project" -c Release -v q -nologo
done
(cd "$here" && { [[ -d node_modules ]] || npm ci --no-audit --no-fund; } && npx playwright install chromium)

# --- Throwaway checkouts whose remotes name the public repositories, so the console reads JasperFx/bobcat and
#     JasperFx/CritterStackSamples without any path on this machine reaching it.
fake_checkout() {
  mkdir -p "$1/.git"
  printf '[remote "origin"]\n\turl = https://github.com/%s.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n' "$2" > "$1/.git/config"
}
fake_checkout "$work/code/bobcat" JasperFx/bobcat
fake_checkout "$work/code/CritterStackSamples" JasperFx/CritterStackSamples
mkdir -p "$work/home" "$work/tmp" "$work/data" "$work/results"

# --- The console. Orphaning is off so the live run in the last pass stays live however long the capture takes.
wait_for_gate
env -i PATH="$PATH" HOME="$work/home" TMPDIR="$work/tmp" DOTNET_ROOT="${DOTNET_ROOT:-}" \
  BOBCAT_MONITOR=0 BOBCAT_MONITOR_DATA="$work/data" BOBCAT_MONITOR_ORPHAN_SECONDS=0 \
  dotnet "$cli" ui --no-browser --port "$console_port" > "$work/ui.log" 2>&1 &
pids+=($!)
until curl -sf "$console/api/ping" > /dev/null; do
  kill -0 "${pids[0]}" 2>/dev/null || { echo "bobcat ui exited" >&2; cat "$work/ui.log" >&2; exit 1; }
  sleep 0.5
done
echo "console on $console"

SHOTS_REAL_ROOT="$repo" SHOTS_FAKE_ROOT="$work/code/bobcat" node "$here/proxy.mjs" "$proxy_port" "$console" > "$work/proxy.log" 2>&1 &
pids+=($!)
until curl -sf "$wire/api/ping" > /dev/null; do sleep 0.2; done

# Every publisher: a clean environment pointed at the proxy, a made-up agent session, nothing from this shell.
publish=(env -i PATH="$PATH" HOME="$work/home" TMPDIR="$work/tmp" DOTNET_ROOT="${DOTNET_ROOT:-}"
  BOBCAT_MONITOR=1 BOBCAT_MONITOR_URL="$wire" BOBCAT_AGENT_SESSION=7f3c2a10-5d1e-4b8a-9c11-2e6f0a4d8b93)
extra_env=()
run_bobcat() { (cd "$repo" && "${publish[@]}" ${extra_env[@]+"${extra_env[@]}"} dotnet "$cli" "$@"); }

# --- The Event Model: the whole K9CRUSH board, and a recorded CritterCrush.Specs run to colour it.
run_bobcat import-event-model "$board" --model CritterCrush --out "$work/code/CritterStackSamples/CritterCrush" --url "$wire" > "$work/import.log" 2>&1
node "$here/seed.mjs" crittercrush "$console" "$fixture" "$work/code/CritterStackSamples"

# --- The samples: one run from the command line (which also writes the HTML results page), then a resident runner
#     and its Run buttons. The samples fail on purpose, to show how every outcome renders.
run_bobcat run src/Bobcat.Xunit.Samples --no-build --configuration Release --html "$work/results/results.html" > "$work/samples.log" 2>&1 || true
node -e '
  const fs = require("fs"); const [file, root, home] = process.argv.slice(1)
  let text = fs.readFileSync(file, "utf8").split(root).join("/code/bobcat").split(home).join("~").split("docs-screenshots").join("main")
  fs.writeFileSync(file, text)' "$work/results/results.html" "$repo" "$HOME"

(cd "$repo" && exec "${publish[@]}" dotnet "$cli" resident src/Bobcat.Xunit.Samples/bin/Release/net10.0 --id samples-runner --url "$wire") > "$work/runner.log" 2>&1 &
runner_pid=$!
until curl -sf "$console/api/runners" | grep -q '"connected":true'; do
  kill -0 "$runner_pid" 2>/dev/null || { echo "the resident runner exited" >&2; cat "$work/runner.log" >&2; exit 1; }
  sleep 0.5
done
node "$here/seed.mjs" commands "$console" samples-runner

# --- A big plain xUnit suite under the supervisor, then a gate of three smaller ones.
wait_for_gate
run_bobcat run src/Bobcat.Tests --no-build --configuration Release --workers 4 > "$work/bobcat-tests.log" 2>&1 || true
for project in "${gate_suites[@]}"; do
  extra_env=(BOBCAT_RUN_TAG="push-gate/$project.net10.0")
  run_bobcat run "src/$project" --no-build --configuration Release --workers 2 > "$work/gate-$project.log" 2>&1 || true
done
extra_env=()

mkdir -p "$out"
status=0
capture() { node "$here/capture.mjs" "$console" "$out" "$work/results/results.html" "$@" || status=1; }

# --- Pass one: everything with the runner attached.
capture bobcat-ui-run-board bobcat-ui-gate bobcat-ui-run-page bobcat-ui-run-page-failed bobcat-ui-spec \
  bobcat-ui-big-suite bobcat-ui-big-suite-zoomed bobcat-ui-runner bobcat-ui-event-model bobcat-ui-event-model-slice \
  bobcat-ui-event-model-switcher bobcat-ui-results-page

# --- Pass two: the runner goes away, then the samples stop compiling.
kill "$runner_pid" 2>/dev/null || true
wait "$runner_pid" 2>/dev/null || true
runner_pid=""
for _ in $(seq 1 120); do
  curl -sf "$console/api/runners" | grep -q '"connected":true' || break
  sleep 0.5
done
capture bobcat-ui-start-a-runner
node "$here/seed.mjs" build "$console" "$work/code/bobcat" build-failed
capture bobcat-ui-build-broken bobcat-ui-build-broken-run
node "$here/seed.mjs" build "$console" "$work/code/bobcat" built

# --- Pass three: Bobcat.Tests again on one worker, captured while it runs.
wait_for_gate
run_bobcat run src/Bobcat.Tests --no-build --configuration Release --workers 1 > "$work/bobcat-tests-live.log" 2>&1 &
live_pid=$!
node "$here/seed.mjs" wait-live "$console" Bobcat.Tests 0.3
capture bobcat-ui-live-run
wait "$live_pid" || true

echo "screenshots in $out"
exit "$status"
