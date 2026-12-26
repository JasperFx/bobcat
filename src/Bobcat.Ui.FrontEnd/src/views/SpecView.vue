<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import ScenarioProgress from '@/components/ScenarioProgress.vue'
import SpecificationView from '@/components/SpecificationView.vue'
import RunButton from '@/components/RunButton.vue'
import MissingRun from '@/components/MissingRun.vue'
import Breadcrumbs from '@/components/Breadcrumbs.vue'
import { titleMark, usePageTitle } from '@/composables/pageTitle'
import { ensureRunEvents } from '@/messages/hydrate'
import { useRunsStore, visibleScenarios, type ScenarioStatus } from '@/stores/runs-store'
import { sliceFor, sliceLinkTooltip, sliceTitleOf, useEventModelStore } from '@/stores/event-model-store'
import { sliceHref, specHref } from '@/lib/specLinks'
import { placeCrumb, runCrumb, runsCrumb, scenarioCrumb, suiteCrumb, type Crumb } from '@/lib/crumbs'
import { useShortcuts } from '@/composables/shortcuts'
import { formatRelative, useNow } from '@/composables/time'
import { samePath } from '@/lib/runners'
import { buildRunTree, failuresAround, parentAnchorOf, parentLabelOf } from '@/lib/runTree'

/**
 * One specification from one run, on a page of its own (stoat#61) — the target a slice's
 * drill-down links to, and a URL that can be pasted into a PR. Renders through the same
 * SpecificationView the run page uses, so the two can never show the same spec differently.
 */
const props = defineProps<{ runId: string; uid: string }>()

const WORDS: Record<ScenarioStatus, string> = {
  running: 'running now',
  'retry-scheduled': 'running now',
  passed: 'passed',
  'passed-on-retry': 'passed on retry',
  failed: 'failed',
  aborted: 'failed',
  'acceptance-failing': 'acceptance not yet passing',
}

const runs = useRunsStore()
const model = useEventModelStore()

onMounted(() => {
  // The slice link needs the model; a page reached by a hard navigation has not loaded it yet.
  if (model.status === 'idle') void model.load()
})

// bobcat#784: the run's events are loaded when a page wants them, and this page does.
watch(() => props.runId, (runId) => void ensureRunEvents(runId), { immediate: true })

const run = computed(() => runs.runById(props.runId))
const scenario = computed(() => run.value?.scenarios[props.uid])
const slice = computed(() => sliceFor(model.descriptor, props.uid))

/**
 * bobcat#787: `Runs › Suite › run (time · tag · branch) › Feature › Scenario`. The run segment names
 * the run, not just its suite, and the feature segment lands on that feature's section of the run
 * page. A scenario the run does not have is still placed under its run.
 */
const crumbs = computed<Crumb[]>(() => {
  const r = run.value
  if (!r) return [runsCrumb()]
  const trail = [runsCrumb(), suiteCrumb(r.suite), runCrumb(r, false)]
  const s = scenario.value
  if (!s) return trail
  return [...trail, placeCrumb(r.runId, parentAnchorOf(s), parentLabelOf(s), false), scenarioCrumb(s.scenario)]
})

const verdictType = computed<'success' | 'danger' | 'warning' | 'info'>(() => {
  const status = scenario.value?.status
  if (status === 'passed') return 'success'
  if (status === 'failed' || status === 'aborted') return 'danger'
  if (status === 'passed-on-retry' || status === 'retry-scheduled' || status === 'acceptance-failing') return 'warning'
  return 'info'
})

// --- The next failure, without going back to the run page for it: links, and n / p.

const router = useRouter()
const around = computed(() => (run.value ? failuresAround(buildRunTree(visibleScenarios(run.value)), props.uid) : null))

function go(uid: string | null | undefined): void {
  if (uid) void router.push(specHref(props.runId, uid))
}

useShortcuts({ n: () => go(around.value?.next), p: () => go(around.value?.previous) })

// --- What this specification did since. A page of one run went on showing its failure however many
// times the specification had passed after it.

const now = useNow()

/** This suite's later runs in this checkout, newest first; another worktree's result is of other code. */
const later = computed(() => {
  const r = run.value
  if (!r) return []
  const started = Date.parse(r.startedAt)
  return runs.runsNewestFirst.filter(
    (other) => other.suite === r.suite && samePath(other.repository, r.repository) && Date.parse(other.startedAt) > started,
  )
})

watch(later, (list) => list.forEach((other) => void ensureRunEvents(other.runId)), { immediate: true })

const newer = computed(() => {
  const found = later.value.find((other) => other.scenarios[props.uid])
  if (!found) return null
  const result = found.scenarios[props.uid]!
  return { runId: found.runId, status: result.status, words: WORDS[result.status], age: formatRelative(found.finishedAt ?? found.startedAt, now.value) }
})

/**
 * Run again, pressed here, moves this page to the new run's result as soon as it has one: the steps
 * fill in as they happen, and Back is the result it was pressed on.
 */
const following = ref<{ runId: string; uid: string } | null>(null)

watch(
  () => {
    const f = following.value
    return !!f && !!runs.runById(f.runId)?.scenarios[f.uid]
  },
  (arrived) => {
    const f = following.value
    if (!arrived || !f) return
    following.value = null
    if (f.uid === props.uid) void router.push(specHref(f.runId, f.uid))
  },
)

usePageTitle(() => {
  const s = scenario.value
  if (!s) return 'Specification'
  const type = verdictType.value
  return `${titleMark(type === 'danger' ? 'failed' : type === 'success' || s.status === 'passed-on-retry' ? 'passed' : 'unknown')}${s.scenario} · ${run.value!.suite}`
})
</script>

<template>
  <div>
    <Breadcrumbs :crumbs="crumbs" />

    <MissingRun v-if="!run" :run-id="runId" />
    <el-empty v-else-if="!scenario" description="This run has no such specification" data-testid="unknown-spec" />
    <template v-else>
      <h2 class="bm-spec-title">
        <span v-if="scenario.feature" class="bm-spec-feature">{{ scenario.feature }}: </span>{{ scenario.scenario }}
        <el-tag size="small" :type="verdictType" data-testid="spec-verdict">
          {{ scenario.outcome ?? scenario.status }}
        </el-tag>
        <el-tag v-if="scenario.attempt > 1" size="small" type="warning">attempt {{ scenario.attempt }}</el-tag>
        <router-link
          v-if="slice"
          :to="sliceHref(slice.name, uid, runId)"
          :title="sliceLinkTooltip(slice)"
          class="bm-slice-link"
          data-testid="slice-link"
        >
          slice {{ sliceTitleOf(slice) }}
        </router-link>
      </h2>
      <!-- stoat#78: run it again, or its whole feature, on a resident runner. -->
      <div class="bm-spec-actions">
        <RunButton
          :key="uid"
          :target="{ specs: [uid] }"
          label="Run again"
          :suite="run.suite"
          :checkout="run.repository"
          @started="(started) => (following = { runId: started, uid })"
        />
        <RunButton v-if="scenario.feature" :target="{ feature: scenario.feature }" :label="`Run ${scenario.feature}`" :checkout="run.repository" />
        <nav v-if="around && around.total > (around.position === null ? 0 : 1)" class="bm-spec-failures" aria-label="Failures in this run" data-testid="failure-nav">
          <router-link v-if="around.previous" :to="specHref(runId, around.previous)" title="Previous failure (p)" data-testid="previous-failure">‹ previous failure</router-link>
          <span data-testid="failure-position">{{ around.position === null ? `${around.total} failed` : `failure ${around.position} of ${around.total}` }}</span>
          <router-link v-if="around.next" :to="specHref(runId, around.next)" title="Next failure (n)" data-testid="next-failure">next failure ›</router-link>
        </nav>
      </div>
      <p v-if="newer" class="bm-spec-newer" :data-status="newer.status" data-testid="newer-result">
        Newer result: <strong>{{ newer.words }}</strong><template v-if="newer.age"> · {{ newer.age }}</template>
        <router-link :to="specHref(newer.runId, uid)" data-testid="newer-link">open it</router-link>
      </p>
      <ScenarioProgress :scenario="scenario" />
      <SpecificationView :scenario="scenario" />
    </template>
  </div>
</template>

<style scoped>
.bm-slice-link {
  font-size: 12px;
  font-weight: 400;
  color: var(--bm-link);
}

/* Which way it went is in the words; the bar only makes it findable. */
.bm-spec-newer {
  margin: 0 0 12px;
  padding: 6px 10px;
  border-left: 3px solid var(--bm-state-running);
  font-size: 13px;
}

.bm-spec-newer[data-status='passed'],
.bm-spec-newer[data-status='passed-on-retry'] {
  border-color: var(--bm-state-passed);
}

.bm-spec-newer[data-status='failed'],
.bm-spec-newer[data-status='aborted'] {
  border-color: var(--bm-state-failed);
}

.bm-spec-newer a,
.bm-spec-failures a {
  color: var(--bm-link);
}

.bm-spec-newer a {
  margin-left: 6px;
}

.bm-spec-failures {
  display: flex;
  gap: 10px;
  margin-left: auto;
  font-size: 13px;
}

.bm-spec-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-bottom: 12px;
}

.bm-spec-feature {
  color: var(--bm-menu-text);
  font-weight: 400;
}

.bm-spec-title {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}
</style>
