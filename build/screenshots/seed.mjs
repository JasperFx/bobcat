// The parts of the screenshot demo that are not a process shoot.sh starts (build/screenshots/README.md).
//
//   node seed.mjs crittercrush <console> <fixture.ndjson> <checkout>   a recorded CritterCrush.Specs run, ingested
//   node seed.mjs commands <console> <runner id>                        Run buttons pressed on the sample runner
//   node seed.mjs build <console> <checkout> <state>                    a build of the samples, as `bobcat watch` reports it
//   node seed.mjs wait-live <console> <suite> <fraction>                waits until a live run of <suite> is that far along
//   node seed.mjs runs <console>                                        prints the run ids capture.mjs reads
//
// The recorded run is src/Bobcat.Ui.Tests/Fixtures/crittercrush-supervised-bobcat-0.60.1.ndjson, a real supervised run
// of the public CritterStackSamples' CritterCrush.Specs. Its checkout, session and tag are replaced here, before it
// reaches the console, and its times are moved to three hours ago.
import { readFileSync } from 'node:fs'
import { randomUUID } from 'node:crypto'

const [command, base, ...args] = process.argv.slice(2)
if (!command || !base) {
  console.error('usage: node seed.mjs <crittercrush|commands|build|wait-live|runs> <console url> ...')
  process.exit(2)
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))

const call = async (method, route, body) => {
  const response = await fetch(base + route, {
    method,
    headers: body === undefined ? {} : { 'content-type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body)
  })
  if (!response.ok) throw new Error(`${method} ${route} answered ${response.status}: ${await response.text()}`)
  const text = await response.text()
  return text.length > 0 ? JSON.parse(text) : null
}

const runs = () => call('GET', '/api/runs')

const iso = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}/

// Every timestamp in a recorded run moves by the same amount, so its durations stay what they were.
const shift = (node, by) => {
  if (Array.isArray(node)) return node.map((x) => shift(x, by))
  if (node && typeof node === 'object') return Object.fromEntries(Object.entries(node).map(([k, v]) => [k, shift(v, by)]))
  if (typeof node === 'string' && iso.test(node)) return new Date(Date.parse(node) + by).toISOString()
  return node
}

const crittercrush = async ([fixture, checkout]) => {
  const events = readFileSync(fixture, 'utf8').split('\n').filter((x) => x.trim()).map((x) => JSON.parse(x))
  const started = events.find((e) => e.type === 'run_started')
  const by = Date.now() - 3 * 3600_000 - Date.parse(started.startedAt)
  const runId = randomUUID()
  const cleaned = events.map((e) => {
    const event = shift({ ...e, runId }, by)
    if (event.type === 'run_started') {
      event.repository = checkout
      event.session = null
      event.tag = null
    }
    if ('processId' in event) event.processId = 40000 + (event.lane ?? 0)
    return event
  })
  const text = JSON.stringify(cleaned)
  if (text.includes('/Users/') || text.includes('/home/')) throw new Error('the recorded run still names a local path')
  await call('POST', '/api/ingest', { events: cleaned })
  console.log(`CritterCrush.Specs run ${runId} ingested`)
}

// Waits until the console has one more finished run of the suite than it had.
const finishedOf = async (suite) => (await runs()).filter((r) => r.suite === suite && r.finished).length

const press = async (runnerId, request) => {
  const suite = (await call('GET', '/api/runners')).find((r) => r.runnerId === runnerId)?.suite
  if (!suite) throw new Error(`no runner ${runnerId}`)
  const before = await finishedOf(suite)
  await call('POST', `/api/runners/${encodeURIComponent(runnerId)}/commands`, request)
  for (let i = 0; i < 240; i++) {
    await sleep(500)
    if ((await finishedOf(suite)) > before) return
  }
  throw new Error(`the runner never finished ${JSON.stringify(request)}`)
}

// The samples' history on the board: two green features, a red one, then the whole suite warm. The suite fails on
// purpose (Bobcat.Xunit.Samples shows how every outcome renders), which is what the run page shots want.
const commands = async ([runnerId]) => {
  for (const request of [
    { feature: 'Opening accounts', mode: 'cold' },
    { feature: 'Overnight reconciliation', mode: 'warm' },
    { feature: 'Calculator', mode: 'warm' },
    { all: true, mode: 'cold' }
  ]) {
    await press(runnerId, request)
    console.log(`pressed ${JSON.stringify(request)}`)
  }
}

// What `bobcat watch` reports about the samples' build: build-failed with the compiler's errors, or built. The errors
// are in the compiler's own format, with the demo checkout's paths.
const build = async ([checkout, state]) => {
  const file = '/code/bobcat/src/Bobcat.Xunit.Samples/Application/Calculator.cs'
  await call('POST', '/api/build-status', {
    suite: 'Bobcat.Xunit.Samples',
    repository: checkout,
    branch: 'main',
    state,
    detail: state !== 'build-failed' ? null : [
      `${file}(12,51): error CS0103: The name 'factor' does not exist in the current context [/code/bobcat/src/Bobcat.Xunit.Samples/Bobcat.Xunit.Samples.csproj]`,
      `${file}(14,52): error CS1002: ; expected [/code/bobcat/src/Bobcat.Xunit.Samples/Bobcat.Xunit.Samples.csproj]`
    ].join('\n'),
    at: new Date().toISOString()
  })
  console.log(`${state} reported for Bobcat.Xunit.Samples`)
}

const waitLive = async ([suite, fraction]) => {
  for (let i = 0; i < 600; i++) {
    const live = (await runs()).find((r) => r.suite === suite && !r.finished)
    if (live && live.totalScenarios && live.scenariosFinished / live.totalScenarios >= Number(fraction)) {
      console.log(`${suite} is ${live.scenariosFinished} of ${live.totalScenarios}`)
      return
    }
    await sleep(100)
  }
  throw new Error(`no live run of ${suite} got to ${fraction}`)
}

const listRuns = async () => {
  for (const run of await runs()) console.log(`${run.runId} ${run.suite} ${run.finished ? 'finished' : 'live'} ${run.tag ?? ''}`)
}

const commandsByName = {
  crittercrush,
  commands,
  build,
  'wait-live': waitLive,
  runs: listRuns
}

const handler = commandsByName[command]
if (!handler) {
  console.error(`unknown command ${command}`)
  process.exit(2)
}
await handler(args)
