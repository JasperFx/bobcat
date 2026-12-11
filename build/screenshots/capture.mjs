// Captures the docs' screenshots of the Bobcat UI from the seeded console (build/screenshots/README.md).
//
//   node capture.mjs <console url> <output folder> <results page> [name ...]
//
// One browser, light theme, a 1280x800 window at twice the pixels, UTC and en-US, so the times read the same wherever
// it runs. Each shot names the docs page it is for; the names are the files the pages reference. With names, only those
// are taken (shoot.sh takes them in three passes, because a runner going away and a live run change the board).
//
// Before each picture the page's text is checked for this machine's user name, home folder and temporary folders; a
// shot that shows any of them fails rather than being written.
import { chromium } from 'playwright'
import os from 'node:os'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const [base, out, resultsPage, ...only] = process.argv.slice(2)
if (!base || !out || !resultsPage) {
  console.error('usage: node capture.mjs <console url> <output folder> <results page> [name ...]')
  process.exit(2)
}

const forbidden = [os.userInfo().username, os.homedir(), os.tmpdir(), '/var/folders', '/private/', 'docs-screenshots']
  .filter((x) => x && x.length > 2)

const viewport = { width: 1280, height: 800 }
const browser = await chromium.launch()

const runs = await (await fetch(`${base}/api/runs`)).json()
const newest = (suite, filter = () => true) =>
  runs.filter((r) => r.suite === suite && filter(r)).sort((a, b) => b.startedAt.localeCompare(a.startedAt))[0]

const withTheme = (route) => `${route}${route.includes('?') ? '&' : '?'}theme=light`

const settle = async (page) => {
  await page.waitForLoadState('networkidle')
  // Nothing hovered: a tooltip left over from a click must not end up in the picture.
  await page.mouse.move(viewport.width - 4, viewport.height - 4)
  await page.waitForTimeout(1000)
}

const open = async (page, route) => {
  await page.goto(base + withTheme(route), { waitUntil: 'networkidle' })
  await settle(page)
}

// The whole suite run from the runner's Run all, which fails on purpose: Bobcat.Xunit.Samples shows how every outcome renders.
const samplesRun = () => newest('Bobcat.Xunit.Samples', (r) => r.finished && r.scenarios > 100)
const crittercrushRun = () => newest('CritterCrush.Specs')
const canvas = (extra = '') => `/event-model?model=CritterCrush&run=${crittercrushRun().runId}${extra}`

const shots = [
  // bobcat-ui.md, the top of the page and "The run board"
  ['bobcat-ui-run-board', async (page) => { await open(page, '/runs') }, { height: 520 }],

  // bobcat-ui.md, "The run board": a gate's units gathered into one row, opened
  ['bobcat-ui-gate', async (page) => {
    await open(page, '/runs')
    await page.getByTestId('gate-toggle').first().click()
    await settle(page)
  }, { height: 700 }],

  // bobcat-ui.md, "The run board": a run's page, whole and filtered to its failures, and one specification
  ['bobcat-ui-run-page', async (page) => { await open(page, `/runs/${samplesRun().runId}`) }, { height: 1000 }],
  ['bobcat-ui-run-page-failed', async (page) => { await open(page, `/runs/${samplesRun().runId}?status=failed`) }, { height: 1000 }],
  ['bobcat-ui-spec', async (page) => {
    const uid = 'Sets/a set of names missing one and expecting one that is not there'
    await open(page, `/runs/${samplesRun().runId}/specs/${uid.split('/').map(encodeURIComponent).join('/')}`)
  }, { height: 600 }],

  // bobcat-ui.md, "Big suites": a supervised run of Bobcat.Tests on arrival, then zoomed into one namespace
  ['bobcat-ui-big-suite', async (page) => { await open(page, `/runs/${newest('Bobcat.Tests', (r) => r.finished).runId}`) }, { height: 1000 }],
  ['bobcat-ui-big-suite-zoomed', async (page) => {
    await open(page, `/runs/${newest('Bobcat.Tests', (r) => r.finished).runId}?in=suite:Bobcat.Tests.Runtime`)
  }, { height: 1000 }],

  // bobcat-ui.md, "Run buttons": the runner's own page
  ['bobcat-ui-runner', async (page) => { await open(page, '/runners/samples-runner') }],

  // bobcat-ui.md, "The Event Model canvas": the K9CRUSH board's home check slices, coloured from the CritterCrush.Specs
  // run: one slice whose specification passed, one whose specification did not run there
  ['bobcat-ui-event-model', async (page) => {
    await open(page, canvas())
    await page.getByPlaceholder('Find a slice').fill('HomeCheck')
    await settle(page)
  }, { height: 1000 }],

  // bobcat-ui.md, "What a slice shows": a slice's drawer, opened on the specification bound to it
  ['bobcat-ui-event-model-slice', async (page) => {
    await open(page, canvas(`&spec=${encodeURIComponent('AcceptHomeCheckAssignment/home check assignment accepted')}`))
  }],

  // bobcat-ui.md, "Which model": the switcher open
  ['bobcat-ui-event-model-switcher', async (page) => {
    await open(page, canvas())
    await page.getByTestId('model-switcher').click()
    await settle(page)
  }, { height: 500 }],

  // bobcat-tool.md, "The HTML results page": the page `bobcat run --html` wrote for the first samples run
  ['bobcat-ui-results-page', async (page) => {
    await page.goto(`${pathToFileURL(resultsPage).href}?theme=light`, { waitUntil: 'load' })
    await settle(page)
  }, { height: 1000 }],

  // bobcat-ui.md, "The run board": the runner stopped, so its row says how to start one
  ['bobcat-ui-start-a-runner', async (page) => { await open(page, '/runs') }, { height: 520 }],

  // bobcat-ui.md, "A broken build": the strip and the row, then the suite's run page
  ['bobcat-ui-build-broken', async (page) => { await open(page, '/runs') }, { height: 520 }],
  ['bobcat-ui-build-broken-run', async (page) => { await open(page, `/runs/${samplesRun().runId}`) }, { height: 700 }],

  // bobcat-ui.md, "The run board": a supervised run in flight
  ['bobcat-ui-live-run', async (page) => { await open(page, '/runs') }, { height: 560 }]
]

let failed = 0
for (const [name, take, options = {}] of shots) {
  if (only.length > 0 && !only.includes(name)) continue
  const context = await browser.newContext({
    viewport: { width: viewport.width, height: options.height ?? viewport.height },
    deviceScaleFactor: 2,
    colorScheme: 'light',
    timezoneId: 'UTC',
    locale: 'en-US'
  })
  const page = await context.newPage()
  try {
    await take(page)
    const text = await page.evaluate(() => document.body.innerText)
    const leak = forbidden.find((x) => text.includes(x))
    if (leak) throw new Error(`the page shows "${leak}"`)
    const file = path.join(out, `${name}.png`)
    await page.screenshot({ path: file })
    console.log(`  ${file}`)
  } catch (error) {
    failed++
    console.error(`  ${name} failed: ${error.message.split('\n')[0]}`)
  } finally {
    await context.close()
  }
}
await browser.close()
process.exit(failed > 0 ? 1 : 0)
