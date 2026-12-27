<script setup lang="ts">
import RunSession from '@/components/RunSession.vue'
import { folderNameOf, nothingRanText, ranNothing, verdictTextOf, verdictToneOf } from '@/lib/runBoard'
import { computed, nextTick, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter, type LocationQuery } from 'vue-router'
import ScenarioProgress from '@/components/ScenarioProgress.vue'
import SpecificationView from '@/components/SpecificationView.vue'
import { useRunsStore, visibleScenarios, type ScenarioState } from '@/stores/runs-store'
import SupervisorTopology from '@/components/SupervisorTopology.vue'
import RunButton from '@/components/RunButton.vue'
import MissingRun from '@/components/MissingRun.vue'
import Breadcrumbs from '@/components/Breadcrumbs.vue'
import LiveRunProgress from '@/components/LiveRunProgress.vue'
import RunToc from '@/components/RunToc.vue'
import { useRunners } from '@/composables/useRunners'
import { storeToRefs } from 'pinia'
import { useRunnersStore } from '@/stores/runners-store'
import { buildProblemFor, buildProblems } from '@/lib/builds'
import { formatAbsolute, formatDuration, formatRelative, useNow } from '@/composables/time'
import { titleMark, usePageTitle } from '@/composables/pageTitle'
import { ensureRunEvents } from '@/messages/hydrate'
import { commandForRun, describeCommand, rebuiltSince } from '@/lib/runners'
import { commandLineOf, plannedHintOf } from '@/lib/liveProgress'
import { sliceFor, sliceLinkTooltip, sliceTitleOf, useEventModelStore } from '@/stores/event-model-store'
import { sliceHref, specHref } from '@/lib/specLinks'
import { runCrumb, runsCrumb, suiteCrumb, unzoomedRunCrumb, zoomCrumb } from '@/lib/crumbs'
import {
  allNodes,
  buildRunTree,
  filterTree,
  findNode,
  flattenTree,
  fullNameOf,
  pathToScenario,
  runningScenario,
  scenarioAnchor,
  startsCollapsed,
  startsExpanded,
  summarize,
  TOC_STATUSES,
  uidsUnder,
  wrapPiecesOf,
  zoomTree,
  type SuiteNode,
  type TocStatus,
} from '@/lib/runTree'

/**
 * One run (bobcat#787): its identity in the header, the summary tiles and the overall bar, a
 * table-of-contents rail down the side, and the scenarios by feature — a passed one folded to a
 * line, a failed or running one open on its specification.
 *
 * bobcat#801, for suites of thousands: the tree goes as deep as the suite's namespaces, any node can
 * be folded (or all of them at once) and zoomed into, and the zoom and the status filter live in the
 * URL (`?in=` and `?status=`), so a reload, a shared link and the breadcrumbs all keep them.
 */
const props = defineProps<{ runId: string }>()

const runs = useRunsStore()
const model = useEventModelStore()
const route = useRoute()
const router = useRouter()
const run = computed(() => runs.runById(props.runId))
const { runners } = useRunners()

usePageTitle(() => {
  const r = run.value
  return r ? `${titleMark(verdictToneOf(r))}${verdictTextOf(r)} · ${r.suite}` : 'Run'
})
const now = useNow(1000)

// bobcat#784: the board hydrates from a summary per run; this page is where a run's events are
// wanted, so it asks for the archive — once, and not at all for a run first seen live.
watch(() => props.runId, (runId) => void ensureRunEvents(runId), { immediate: true })

/** bobcat#652: this run is of the code before the runner's last rebuild. */
const stale = computed(() => (run.value ? rebuiltSince(run.value, runners.value) : undefined))

// bobcat#795: this suite's build is broken right now — the runs here are of code from before the break.
const { builds } = storeToRefs(useRunnersStore())
const brokenBuild = computed(() =>
  run.value ? buildProblemFor(buildProblems(builds.value, runners.value), run.value.suite, [run.value.repository]) : undefined,
)
const scenarios = computed(() => (run.value ? visibleScenarios(run.value) : []))

onMounted(() => {
  // Specification → slice (stoat#61) needs the model; nothing else on this page does.
  if (model.status === 'idle') void model.load()
})

/**
 * bobcat#645: this run's selection, to run again — every specification it ran, whatever happened
 * to them. A supervised foreign test has no feature, so no identity a runner knows.
 */
const selection = computed(() => scenarios.value.filter((s) => s.feature).map((s) => s.uid))

/** stoat#78: what "re-run failed" runs. A supervised foreign test has no feature, so no identity a runner knows. */
const failed = computed(() =>
  scenarios.value.filter((s) => (s.status === 'failed' || s.status === 'aborted') && s.feature).map((s) => s.uid),
)

function isFailed(status: string): boolean {
  return status === 'failed' || status === 'aborted'
}

function sliceOf(uid: string) {
  return sliceFor(model.descriptor, uid)
}

// --- Identity (bobcat#787): what the header says about the run beyond its suite.

/** The command that caused this run (bobcat#646), from the pushed runner list; undefined for a run nobody commanded. */
const commanded = computed(() => commandForRun(runners.value, props.runId))

/** The specifications a commanded run was asked for: on the rail before they are reached. */
const expected = computed(() => commanded.value?.command.specs ?? [])

/** `supervised · Run 3 in feature Bank · warm · from bobcat-ui`: the run's mode, and the command's when there is one. */
const modeLine = computed(() => {
  if (!run.value) return ''
  const parts = [run.value.mode]
  if (commanded.value) parts.push(describeCommand(commanded.value.command, commanded.value.runner))
  return parts.join(' · ')
})

/** One labelled clock: how long a finished run took, how long a live one has been going, or when an orphan was last heard. */
const clock = computed(() => {
  const r = run.value
  if (!r) return null
  if (r.finished) {
    const took = formatDuration(r.startedAt, r.finishedAt)
    return took ? `took ${took}` : null
  }
  if (r.orphaned) {
    const heard = formatRelative(r.lastEventAt, now.value)
    return heard ? `orphaned — last heard ${heard}` : 'orphaned'
  }
  const elapsed = formatDuration(r.startedAt, new Date(now.value).toISOString())
  return elapsed ? `running for ${elapsed}` : null
})

const startedAt = computed(() => (run.value ? formatAbsolute(run.value.startedAt) : null))
const startedAgo = computed(() => (run.value ? formatRelative(run.value.startedAt, now.value) : null))

/**
 * The repository's name when the server resolved one, else the checkout's folder (bobcat#906: a
 * checkout with no remote showed its whole local path); the path is its tooltip either way.
 */
const repositoryName = computed(() => {
  if (!run.value) return null
  const slug = runs.repositoryOf(run.value)
  return slug ? (slug.split('/').pop() ?? slug) : folderNameOf(run.value.repository)
})

/** bobcat#906: a finished run that ran no tests says so above its tiles, which would otherwise read "0 passed". */
const empty = computed(() => (run.value && ranNothing(run.value) ? nothingRanText(run.value) : null))

/**
 * `Runs › Suite › run`, and on a zoomed page a crumb per level beneath it (bobcat#801): the run
 * segment then leads back to the whole run, each level to itself, the last is where the reader is.
 */
const crumbs = computed(() => {
  const r = run.value
  if (!r) return []
  const trail = [runsCrumb(), suiteCrumb(r.suite)]
  const zoomed = zoom.value ? findNode(tree.value, zoom.value) : null
  if (!zoomed) return [...trail, runCrumb(r, true, now.value)]
  return [
    ...trail,
    unzoomedRunCrumb(r, filter.value, now.value),
    ...zoomed.ancestors.map((node) => zoomCrumb(r.runId, node, false, filter.value)),
    zoomCrumb(r.runId, zoomed.node, true, filter.value),
  ]
})

/** A live run's bar is the board's (bobcat#786): the same computation, so the two never disagree. */
const live = computed(() => !!run.value && !run.value.finished && !run.value.orphaned)
const plannedHint = computed(() => (run.value ? plannedHintOf(run.value, runners.value) : null))
const commandLine = computed(() => (run.value ? commandLineOf(run.value, runners.value) : null))
/** The suite's earlier runs, for the bar's estimate. */
const previousRuns = computed(() => {
  const r = run.value
  if (!r) return []
  return runs.runsNewestFirst.filter((other) => other.runId !== r.runId && other.suite === r.suite && other.repository === r.repository)
})

// --- The tree, the tiles and the rail.

const tree = computed(() => buildRunTree(scenarios.value, expected.value))
const running = computed(() => runningScenario(scenarios.value))
const byUid = computed(() => new Map(scenarios.value.map((s) => [s.uid, s])))

function queryString(value: LocationQuery[string] | undefined): string | null {
  const first = Array.isArray(value) ? value[0] : value
  return typeof first === 'string' && first.length > 0 ? first : null
}

function isStatus(value: string | null): value is TocStatus {
  return value !== null && (TOC_STATUSES as readonly string[]).includes(value)
}

/**
 * The status filter and the zoom (`?status=`, `?in=<anchor>`). The page owns both and reacts at
 * once; the URL is written from them, so a reload, a shared link and the browser's Back keep them,
 * and a link that carries them sets them on arrival.
 */
const filter = ref<TocStatus | null>(null)
const follow = ref(false)
/** The node the page is zoomed into, or null for the whole run. */
const zoom = ref<string | null>(null)

/**
 * How many of this page's own URL writes are still in flight. While any is, a change to the URL is
 * an echo of an earlier write and not the reader's: two quick changes (a filter, then a zoom) would
 * otherwise see the first write land after the second was decided, and undo it.
 */
let writing = 0

watch(
  () => [queryString(route.query.status), queryString(route.query.in)] as const,
  ([status, zoomed]) => {
    if (writing > 0) return
    const wanted = isStatus(status) ? status : null
    if (filter.value !== wanted) filter.value = wanted
    if (zoom.value !== zoomed) zoom.value = zoomed
  },
  { immediate: true },
)

watch(filter, (status) => {
  if (writing === 0 && queryString(route.query.status) === status) return
  void writeUrl('replace')
})

/**
 * Write the filter and the zoom into the URL, from the page's own state rather than from the URL —
 * which may not yet hold a write still in flight — keeping any other query the URL carries and
 * dropping a hash already acted on. A zoom pushes, so Back zooms out; a filter replaces.
 */
function writeUrl(how: 'push' | 'replace'): Promise<unknown> {
  const query: Record<string, string> = {}
  for (const [key, value] of Object.entries(route.query)) {
    const text = queryString(value)
    if (text !== null && key !== 'status' && key !== 'in') query[key] = text
  }
  if (filter.value) query.status = filter.value
  if (zoom.value) query.in = zoom.value
  writing++
  const location = { path: route.path, query }
  return (how === 'push' ? router.push(location) : router.replace(location)).finally(() => writing--)
}

/** The tree the page shows: the whole run, or the node it is zoomed into. A stale `?in=` shows the whole run. */
const scoped = computed(() => zoomTree(tree.value, zoom.value))

/** The tiles count what the page shows: the run, or on a zoomed page that node's scenarios alone. */
const summary = computed(() => {
  const r = run.value
  if (!r) return null
  const zoomed = zoom.value ? findNode(tree.value, zoom.value) : null
  if (!zoomed) return summarize(r, scenarios.value, expected.value)
  const inside = uidsUnder(zoomed.node)
  return summarize(
    { counts: null, finished: r.finished, totalScenarios: null },
    scenarios.value.filter((s) => inside.has(s.uid)),
    expected.value.filter((uid) => inside.has(uid)),
  )
})

// --- Folded or open, per node (bobcat#801): one state for the rail and the page.

/** The reader's own folds and unfolds, over the default. */
const folded = reactive(new Map<string, boolean>())

/** How many scenarios the page shows, which decides whether a passed node starts folded. */
const size = computed(() => TOC_STATUSES.reduce((sum, status) => sum + scoped.value.counts[status], 0))

function isCollapsed(node: SuiteNode): boolean {
  const own = folded.get(node.anchor)
  if (own !== undefined) return own
  // The only node at the top — the one the page is zoomed into, usually — starts open: zooming in
  // is asking to see inside it, and a single folded line would show nothing at all.
  const roots = scoped.value.features
  if (roots.length === 1 && roots[0]!.anchor === node.anchor) return false
  return startsCollapsed(node, size.value, filter.value !== null)
}

/** The anchors folded right now, for the rail. */
const collapsed = computed(() => new Set(allNodes(scoped.value).filter(isCollapsed).map((node) => node.anchor)))

function toggleNode(anchor: string): void {
  const node = findNode(scoped.value, anchor)?.node
  if (node) folded.set(anchor, !isCollapsed(node))
}

function collapseAll(): void {
  for (const node of allNodes(scoped.value)) folded.set(node.anchor, true)
}

function expandAll(): void {
  for (const node of allNodes(scoped.value)) folded.set(node.anchor, false)
}

function unfold(nodes: readonly SuiteNode[]): void {
  for (const node of nodes) folded.set(node.anchor, false)
}

/** Zoom into a node, keeping the filter; null zooms out to the whole run. */
function zoomTo(anchor: string | null): Promise<unknown> {
  zoom.value = anchor
  return writeUrl('push')
}

/**
 * The page's sections: one per node the reader can see, parents before children, each with the
 * scenarios directly under it — narrowed by the filter, none at all for a folded node — joined to
 * their scenario, which is null for a specification the command named that has not reported.
 */
const sections = computed(() =>
  flattenTree(filterTree(scoped.value, filter.value).features, isCollapsed).map(({ node, depth, collapsed: folded }) => ({
    ...node,
    depth,
    folded,
    zoomable: node.anchor !== zoom.value,
    items: folded ? [] : node.scenarios.map((item) => ({ node: item, scenario: byUid.value.get(item.uid) ?? null })),
  })),
)

function toggleFilter(status: TocStatus): void {
  filter.value = filter.value === status ? null : status
}

// The DOM, typed by shape: the vitest tsconfig has no DOM lib, and this component is checked under it.
type Scrollable = { scrollIntoView?: (options: { block: 'start' | 'nearest'; behavior: 'smooth' }) => void }
type Doc = { getElementById(id: string): Scrollable | null }

/** Scroll the page to an anchor — a feature's section or a scenario's block — once it is rendered. */
async function jump(anchor: string, block: 'start' | 'nearest' = 'start'): Promise<void> {
  await nextTick()
  const doc = (globalThis as { document?: Doc }).document
  const target = doc?.getElementById(anchor)
  if (target && typeof target.scrollIntoView === 'function') target.scrollIntoView({ block, behavior: 'smooth' })
}

/**
 * Make an anchor reachable before jumping to it: zoom out when it lies outside the zoomed node, and
 * unfold every node above it. A scenario's anchor unfolds the nodes it sits in; a node's, the ones
 * above it.
 */
async function reveal(anchor: string): Promise<void> {
  const uid = anchor.startsWith('spec:') ? anchor.slice('spec:'.length) : null
  const above = uid !== null ? pathToScenario(tree.value, uid) : findNode(tree.value, anchor)?.ancestors ?? null
  if (above === null) return
  if (zoom.value) {
    const zoomed = findNode(tree.value, zoom.value)
    const inside = zoomed && (uid !== null ? uidsUnder(zoomed.node).has(uid) : !!findNode({ features: [zoomed.node] }, anchor))
    if (!inside) await zoomTo(null)
  }
  unfold(above)
}

/** "Go to running": the scenario in flight, shown whatever the filter, a fold or a zoom hides. */
async function goToRunning(): Promise<void> {
  const current = running.value
  if (!current) return
  if (filter.value !== null && filter.value !== 'running') filter.value = null
  await reveal(scenarioAnchor(current.uid))
  void jump(scenarioAnchor(current.uid))
}

/** A jump from the rail, or a link into a section: unfold and unzoom whatever hides it, then go. */
async function jumpTo(anchor: string): Promise<void> {
  await reveal(anchor)
  void jump(anchor)
}

// Follow: whenever the scenario in flight changes, or grows a step, keep it in view. Turning follow
// on goes there at once.
watch(
  [() => follow.value, () => running.value?.uid ?? null, () => running.value?.steps.length ?? 0],
  ([following, uid]) => {
    if (following && uid) void reveal(scenarioAnchor(uid)).then(() => jump(scenarioAnchor(uid), 'start'))
  },
)

// A link into a feature (`#feature:Wallet`, the spec page's crumb) lands on its section once the
// run's events are on the page, and `#running` (the board's and the strip's "Go to running",
// bobcat#786) is the rail's own button pressed on arrival.
watch(
  () => [run.value?.eventsLoaded ?? false, route.hash] as const,
  ([loaded, hash]) => {
    if (!loaded || !hash) return
    if (hash === '#running') void goToRunning()
    else void jumpTo(decodeURIComponent(hash.slice(1)))
  },
  { immediate: true },
)

// --- Expanded or folded, per scenario: a passed one is a line, a failed or running one is open.

/** The reader's own toggles, over the default; forgotten when the scenario's status changes. */
const opened = reactive(new Map<string, boolean>())
const lastStatus = new Map<string, string>()

watch(
  scenarios,
  (list) => {
    for (const s of list) {
      const previous = lastStatus.get(s.uid)
      if (previous !== undefined && previous !== s.status) opened.delete(s.uid)
      lastStatus.set(s.uid, s.status)
    }
  },
  { immediate: true },
)

function expanded(scenario: ScenarioState): boolean {
  return opened.get(scenario.uid) ?? startsExpanded(scenario.status)
}

function onToggle(uid: string, event: Event): void {
  const target = event.target as { open?: boolean } | null
  if (typeof target?.open === 'boolean') opened.set(uid, target.open)
}

const GLYPHS: Record<string, string> = {
  running: '▶',
  'retry-scheduled': '↻',
  passed: '✓',
  'passed-on-retry': '✓',
  failed: '✗',
  aborted: '✗',
  'acceptance-failing': '◌',
}

function glyphOf(status: string): string {
  return GLYPHS[status] ?? '•'
}

function durationOf(scenario: ScenarioState): string | null {
  const ms = scenario.durationMs
  if (ms === null) return null
  return ms < 1000 ? `${ms}ms` : `${(ms / 1000).toFixed(1)}s`
}
</script>

<template>
  <div v-if="!run">
    <MissingRun :run-id="runId" />
  </div>
  <div v-else>
    <Breadcrumbs :crumbs="crumbs" />

    <h2 class="bm-run-heading">
      {{ run.suite }}
      <RunButton v-if="failed.length > 0" :target="{ specs: failed }" :label="`Re-run failed (${failed.length})`" :suite="run.suite" :checkout="run.repository" />
      <RunButton
        v-if="selection.length > 0"
        :target="{ specs: selection }"
        :label="`Run again (${selection.length})`"
        :suite="run.suite" :checkout="run.repository"
      />
    </h2>

    <!-- The run's identity (bobcat#787): one line a reader can tell this run from the last by. -->
    <dl class="bm-run-identity" data-testid="run-identity">
      <div v-if="startedAt" class="bm-run-fact">
        <dt>started</dt>
        <dd :title="run.startedAt" data-testid="run-started">{{ startedAt }}<span v-if="startedAgo" class="bm-run-ago"> · {{ startedAgo }}</span></dd>
      </div>
      <div v-if="clock" class="bm-run-fact">
        <dt>clock</dt>
        <dd data-testid="run-clock">{{ clock }}</dd>
      </div>
      <div v-if="run.tag" class="bm-run-fact">
        <dt>tag</dt>
        <dd data-testid="run-tag">{{ run.tag }}</dd>
      </div>
      <div class="bm-run-fact">
        <dt>checkout</dt>
        <dd :title="run.repository" data-testid="run-checkout">
          <span v-if="repositoryName">{{ repositoryName }}</span><span v-else class="bm-run-path">{{ run.repository }}</span>
          <span v-if="run.branch"> @ {{ run.branch }}</span>
        </dd>
      </div>
      <div class="bm-run-fact">
        <dt>mode</dt>
        <dd data-testid="run-mode">{{ modeLine }}</dd>
      </div>
      <div v-if="run.session" class="bm-run-fact">
        <dt>ran</dt>
        <dd><RunSession :session="run.session" /></dd>
      </div>
      <el-tag v-if="stale" size="small" type="warning" data-testid="before-rebuild" :title="`Rebuilt ${stale.builtAt}`">
        from before the last rebuild
      </el-tag>
      <el-tag v-if="run.orphaned" size="small" type="warning" title="The publisher went away and the run never finished.">orphaned</el-tag>
    </dl>

    <el-alert
      v-if="brokenBuild"
      :type="brokenBuild.failed ? 'error' : 'info'"
      :closable="false"
      show-icon
      class="bm-run-build"
      data-testid="run-build"
      :title="brokenBuild.failed
        ? `${run.suite} does not build right now (${brokenBuild.source}) — this run is of the code before the break`
        : `${run.suite} is rebuilding (${brokenBuild.source})`"
    >
      <pre v-if="brokenBuild.failed && brokenBuild.detail" class="bm-run-build-errors">{{ brokenBuild.detail }}</pre>
    </el-alert>

    <el-alert
      v-if="empty"
      :type="run.exitCode === 0 || run.exitCode === null ? 'warning' : 'error'"
      :closable="false"
      show-icon
      class="bm-run-build"
      data-testid="run-empty"
      :title="`${empty[0]!.toUpperCase()}${empty.slice(1)} — this run proves nothing`"
    >
      The run finished{{ run.exitCode !== null ? ` with exit code ${run.exitCode}` : '' }}, but no test passed or failed.
      A test filter that matched nothing reads like this.
    </el-alert>

    <!-- Summary tiles: the run in five numbers. A tile is also the rail's filter. -->
    <div v-if="summary" class="bm-run-tiles" data-testid="run-tiles">
      <button type="button" class="bm-tile" :data-status="empty ? 'pending' : 'passed'" data-testid="tile-passed" :data-active="filter === 'passed' || undefined" @click="toggleFilter('passed')">
        <span class="bm-tile-count">{{ summary.passed }}</span><span class="bm-tile-label">passed</span>
      </button>
      <button type="button" class="bm-tile" data-status="failed" data-testid="tile-failed" :data-active="filter === 'failed' || undefined" @click="toggleFilter('failed')">
        <span class="bm-tile-count">{{ summary.failed }}</span><span class="bm-tile-label">failed</span>
      </button>
      <button type="button" class="bm-tile" data-status="running" data-testid="tile-running" :data-active="filter === 'running' || undefined" @click="toggleFilter('running')">
        <span class="bm-tile-count">{{ summary.running }}</span><span class="bm-tile-label">running</span>
      </button>
      <button type="button" class="bm-tile" data-status="pending" data-testid="tile-pending" :data-active="filter === 'pending' || undefined" @click="toggleFilter('pending')">
        <span class="bm-tile-count">{{ summary.pending }}</span><span class="bm-tile-label">no result yet</span>
      </button>
      <div v-if="summary.passedOnRetry > 0" class="bm-tile" data-status="retried" data-testid="tile-retried">
        <span class="bm-tile-count">{{ summary.passedOnRetry }}</span><span class="bm-tile-label">passed on retry</span>
      </div>
      <button v-if="summary.acceptanceFailing > 0" type="button" class="bm-tile" data-status="retried" data-testid="tile-acceptance" :data-active="filter === 'acceptance' || undefined" @click="toggleFilter('acceptance')">
        <span class="bm-tile-count">{{ summary.acceptanceFailing }}</span><span class="bm-tile-label">acceptance not yet passing</span>
      </button>
    </div>
    <LiveRunProgress
      v-if="live"
      class="bm-run-live"
      :run="run"
      :planned-hint="plannedHint"
      :command="commandLine"
      :previous="previousRuns"
    />

    <SupervisorTopology :run="run" />

    <div class="bm-run-layout">
      <aside class="bm-run-rail">
        <RunToc
          v-model:filter="filter"
          v-model:follow="follow"
          :suite="run.suite"
          :tree="scoped"
          :collapsed="collapsed"
          :zoom="zoom"
          :running="running?.uid ?? null"
          @jump="(anchor) => jumpTo(anchor)"
          @toggle="toggleNode"
          @zoom="zoomTo"
          @collapse-all="collapseAll"
          @expand-all="expandAll"
          @go-to-running="goToRunning"
        />
      </aside>

      <div class="bm-run-body">
        <p v-if="scenarios.length === 0 && expected.length === 0" class="bm-run-empty" data-testid="no-scenarios">
          {{ run.eventsLoaded ? 'No scenario has reported yet.' : 'Loading the run…' }}
        </p>

        <p v-if="sections.length === 0 && filter && tree.features.length > 0" class="bm-run-empty" data-testid="nothing-filtered">
          Nothing {{ filter === 'pending' ? 'without a result' : filter === 'acceptance' ? 'waiting on acceptance' : filter }} {{ zoom ? 'in this part of the run' : 'in this run' }}.
        </p>

        <section
          v-for="feature in sections"
          :id="feature.anchor"
          :key="feature.anchor"
          class="bm-feature"
          :style="{ '--bm-depth': feature.depth }"
          :data-status="feature.status"
          :data-depth="feature.depth"
          :data-folded="feature.folded ? 'true' : undefined"
          data-testid="feature"
        >
          <h3 class="bm-feature-heading">
            <button
              type="button"
              class="bm-feature-fold"
              :aria-expanded="!feature.folded"
              :title="feature.folded ? `Unfold ${feature.name || '(no feature)'}` : `Fold ${feature.name || '(no feature)'}`"
              data-testid="section-toggle"
              @click="toggleNode(feature.anchor)"
            >
              {{ feature.folded ? '▸' : '▾' }}
            </button>
            <span class="bm-feature-name" :title="feature.anchor" data-testid="feature-name"
              ><template v-for="(piece, i) in wrapPiecesOf(feature.name || '(no feature)')" :key="i">{{ piece }}<wbr /></template
            ></span>
            <button
              v-if="feature.zoomable"
              type="button"
              class="bm-feature-zoom"
              :title="`Show only ${feature.name || '(no feature)'}`"
              data-testid="section-zoom"
              @click="zoomTo(feature.anchor)"
            >
              ⤢
            </button>
            <span class="bm-feature-counts">
              <span v-if="feature.counts.failed" class="bm-count-failed">{{ feature.counts.failed }} failed</span>
              <span v-if="feature.counts.acceptance" class="bm-count-acceptance">{{ feature.counts.acceptance }} acceptance not yet passing</span>
              <span v-if="feature.counts.running" class="bm-count-running">{{ feature.counts.running }} running</span>
              <span v-if="feature.counts.pending" class="bm-count-pending">{{ feature.counts.pending }} to go</span>
              <span v-if="feature.counts.passed" class="bm-count-passed">{{ feature.counts.passed }} passed</span>
            </span>
          </h3>

          <template v-for="{ node, scenario } in feature.items" :key="node.uid">
            <!-- A specification the command named that the run has not reached (bobcat#787). bobcat#944: laid
                 out as a reached scenario's line is (a flex row with a gap), and a space between the parts,
                 because the template's line breaks between them compile to nothing and the three ran together. -->
            <div v-if="!scenario" :id="scenarioAnchor(node.uid)" class="bm-scenario bm-scenario-pending" data-status="pending" data-testid="pending-scenario">
              <span class="bm-scenario-glyph" aria-hidden="true">○</span>{{ ' ' }}<span
                class="bm-scenario-name"
                :title="node.uid"
                data-testid="scenario-name"
                ><template v-for="(piece, i) in wrapPiecesOf(node.title)" :key="i">{{ piece }}<wbr /></template
              ></span>{{ ' ' }}<span class="bm-scenario-muted">no result yet</span>
            </div>
            <details
              v-else
              :id="scenarioAnchor(node.uid)"
              class="bm-scenario"
              :data-status="scenario.status"
              :data-uid="node.uid"
              :open="expanded(scenario)"
              data-testid="scenario"
              @toggle="onToggle(node.uid, $event)"
            >
              <summary class="bm-scenario-title">
                <span class="bm-scenario-glyph" aria-hidden="true">{{ glyphOf(scenario.status) }}</span>
                <!-- A supervised foreign test (issue #195) has no feature — it is a test name, not a
                     spec — so nothing invents one for it. bobcat#927: its own name, the part after its
                     class, since the group heading above and the rail already say the rest; the whole
                     name is the tooltip. A long one wraps after a `.` or `_` rather than mid-word. -->
                <router-link
                  :to="specHref(run.runId, node.uid)"
                  :title="fullNameOf(scenario)"
                  class="bm-spec-link"
                  data-testid="spec-link"
                  @click.stop
                  ><template v-for="(piece, i) in wrapPiecesOf(node.title)" :key="i">{{ piece }}<wbr /></template
                ></router-link>
                <el-tag v-if="scenario.state" size="small">{{ scenario.state }}</el-tag>
                <!-- A press on the button must not fold the scenario: the summary's own toggle is its
                     default action, cancelled here; the button's handler has already run. -->
                <span v-if="isFailed(scenario.status) && scenario.feature" @click.prevent>
                  <RunButton :target="{ specs: [node.uid] }" label="Re-run" text :suite="run.suite" :checkout="run.repository" />
                </span>
                <el-tag v-if="scenario.attempt > 1" size="small" type="warning">attempt {{ scenario.attempt }}</el-tag>
                <el-tag v-if="scenario.status === 'retry-scheduled'" size="small" type="warning">
                  retrying — {{ scenario.retryReason }}
                </el-tag>
                <router-link
                  v-if="sliceOf(node.uid)"
                  :to="sliceHref(sliceOf(node.uid)!.name, node.uid, run.runId)"
                  :title="sliceLinkTooltip(sliceOf(node.uid)!)"
                  class="bm-slice-link"
                  data-testid="slice-link"
                  @click.stop
                >
                  slice {{ sliceTitleOf(sliceOf(node.uid)!) }}
                </router-link>
                <span v-if="durationOf(scenario)" class="bm-scenario-duration">{{ durationOf(scenario) }}</span>
              </summary>
              <template v-if="expanded(scenario)">
                <ScenarioProgress :scenario="scenario" />
                <!-- stoat#61 — the one specification renderer, the same one the spec page and the Event
                     Model drill-down use. -->
                <SpecificationView :scenario="scenario" />
              </template>
            </details>
          </template>
        </section>
      </div>
    </div>
  </div>
</template>

<style scoped>
.bm-run-heading {
  display: flex;
  align-items: center;
  gap: 12px;
  margin: 0 0 8px;
}

.bm-run-identity {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 18px;
  margin: 0 0 12px;
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-run-fact {
  display: flex;
  gap: 6px;
  min-width: 0;
}

.bm-run-fact dt {
  color: var(--bc-neutral-500);
}

.bm-run-fact dd {
  margin: 0;
  color: var(--bc-neutral-300);
  max-width: 48ch;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-run-ago {
  color: var(--bc-neutral-500);
}

.bm-run-tiles {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.bm-tile {
  display: flex;
  flex-direction: column;
  min-width: 96px;
  padding: 6px 12px;
  border: 1px solid var(--bc-neutral-800);
  border-radius: 6px;
  background: transparent;
  color: inherit;
  font: inherit;
  text-align: left;
}

button.bm-tile {
  cursor: pointer;
}

button.bm-tile:hover,
.bm-tile[data-active='true'] {
  border-color: var(--bc-neutral-600);
}

.bm-tile-count {
  font-size: 20px;
  line-height: 1.1;
}

.bm-tile-label {
  font-size: 11px;
  color: var(--bm-menu-text);
}

.bm-tile[data-status='passed'] .bm-tile-count {
  color: var(--bm-state-passed);
}

.bm-tile[data-status='failed'] .bm-tile-count {
  color: var(--bm-state-failed);
}

.bm-tile[data-status='running'] .bm-tile-count {
  color: var(--bm-state-running);
}

.bm-tile[data-status='pending'] .bm-tile-count {
  color: var(--bm-state-unreached);
}

.bm-tile[data-status='retried'] .bm-tile-count {
  color: var(--bm-state-retrying);
}

.bm-run-live {
  margin-top: 10px;
}

.bm-run-layout {
  display: grid;
  grid-template-columns: 260px minmax(0, 1fr);
  gap: 20px;
  align-items: start;
  margin-top: 16px;
}

.bm-run-rail {
  position: sticky;
  top: 12px;
  max-height: calc(100vh - 24px);
  overflow: auto;
  padding-right: 6px;
}

.bm-run-empty {
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-feature {
  margin-bottom: 18px;
  margin-left: calc(var(--bm-depth, 0) * 16px);
  scroll-margin-top: 12px;
}

.bm-feature[data-folded='true'] {
  margin-bottom: 6px;
}

.bm-feature-fold,
.bm-feature-zoom {
  padding: 0 4px;
  border: 0;
  background: transparent;
  color: var(--bm-menu-text);
  font: inherit;
  cursor: pointer;
}

.bm-feature-fold:hover,
.bm-feature-zoom:hover {
  color: var(--bc-coat);
}

.bm-feature-zoom {
  font-size: 13px;
}

.bm-feature-name {
  min-width: 0;
  overflow-wrap: anywhere;
}

.bm-feature-heading {
  display: flex;
  align-items: baseline;
  gap: 12px;
  margin: 0 0 6px;
  font-size: 15px;
}

.bm-feature-counts {
  display: inline-flex;
  gap: 10px;
  font-size: 12px;
}

.bm-count-acceptance {
  color: var(--bm-state-retrying);
}

.bm-count-failed {
  color: var(--bm-state-failed);
}

.bm-count-running {
  color: var(--bm-state-running);
}

.bm-count-pending {
  color: var(--bm-state-unreached);
}

.bm-count-passed {
  color: var(--bm-state-passed);
}

.bm-scenario {
  border-left: 3px solid var(--bm-state-running);
  padding: 6px 12px;
  margin-bottom: 8px;
  scroll-margin-top: 12px;
}

.bm-scenario[data-status='passed'] {
  border-color: var(--bm-state-passed);
}

.bm-scenario[data-status='passed-on-retry'],
.bm-scenario[data-status='retry-scheduled'],
.bm-scenario[data-status='acceptance-failing'] {
  border-color: var(--bm-state-retrying);
}

.bm-scenario[data-status='failed'],
.bm-scenario[data-status='aborted'] {
  border-color: var(--bm-state-failed);
}

.bm-scenario[data-status='pending'] {
  border-color: var(--bm-state-unreached);
  font-size: 13px;
}

/* bobcat#944: the same line as a reached scenario's summary, so its glyph, name and "no result yet" are apart. */
.bm-scenario-pending {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}

/* bobcat#927: body size, below the 15px group heading the test sits under, not above it. */
.bm-scenario-title {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  font-size: 14px;
  font-weight: 500;
  cursor: pointer;
  list-style: none;
}

.bm-scenario-title::-webkit-details-marker {
  display: none;
}

.bm-scenario-glyph {
  width: 1em;
  text-align: center;
}

.bm-scenario[data-status='passed'] .bm-scenario-glyph,
.bm-scenario[data-status='passed-on-retry'] .bm-scenario-glyph {
  color: var(--bm-state-passed);
}

.bm-scenario[data-status='failed'] .bm-scenario-glyph,
.bm-scenario[data-status='aborted'] .bm-scenario-glyph {
  color: var(--bm-state-failed);
}

.bm-scenario[data-status='running'] .bm-scenario-glyph {
  color: var(--bm-state-running);
}

.bm-scenario-duration,
.bm-scenario-muted {
  font-size: 12px;
  font-weight: 400;
  color: var(--bm-menu-text);
}

.bm-scenario-duration {
  margin-left: auto;
}

.bm-spec-link {
  color: inherit;
  text-decoration: none;
}

/* The <wbr> after each separator is where a long name wraps; `anywhere` is only for a piece longer than
   the line, and lets the name shrink inside the summary's flex row rather than push the page sideways. */
.bm-spec-link,
.bm-scenario-name {
  min-width: 0;
  overflow-wrap: anywhere;
}

/* At most the row less the glyph and its gap, so a long name wraps beside its glyph rather than leaving
   the glyph alone on a line above it. */
.bm-spec-link {
  max-width: calc(100% - 1em - 8px);
}

.bm-spec-link:hover {
  text-decoration: underline;
}

.bm-slice-link {
  font-size: 12px;
  font-weight: 400;
  color: var(--bm-link);
}
.bm-run-build {
  margin: 8px 0 12px;
}
.bm-run-build-errors {
  margin: 6px 0 0;
  white-space: pre-wrap;
  font-size: 12px;
}
</style>
