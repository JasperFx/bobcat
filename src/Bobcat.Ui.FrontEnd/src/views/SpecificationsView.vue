<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { storeToRefs } from 'pinia'
import ReviewList from '@/components/ReviewList.vue'
import RunButton from '@/components/RunButton.vue'
import SpecOutline from '@/components/SpecOutline.vue'
import { jumpTo } from '@/composables/jump'
import { usePageTitle } from '@/composables/pageTitle'
import { useQueryState } from '@/composables/queryState'
import { formatRelative, useNow } from '@/composables/time'
import { START_A_RUNNER } from '@/lib/runners'
import { sliceHref, specHref } from '@/lib/specLinks'
import { describeResults, latestResults, runsOf, sameCheckout, STATUS_WORDS, toneOf, type SpecResult } from '@/lib/specResults'
import {
  allSpecs,
  grouped,
  matching,
  sliceAnchor,
  specAnchor,
  tally,
  type ReviewedSpec,
  type SpecificationsPayload,
  type SpecificationSuite,
} from '@/lib/specReview'
import { ensureRunEvents } from '@/messages/hydrate'
import { sliceFor, useEventModelStore } from '@/stores/event-model-store'
import { useRunnersStore } from '@/stores/runners-store'
import { useRunsStore } from '@/stores/runs-store'

/**
 * bobcat#967: the Specifications tab. Every specification of the spec projects the console was pointed at, read
 * from their builds with nothing run. As it opens it is for reading and reviewing, and it prints: no verdicts, no
 * timings, no run buttons. Results are a switch, off unless asked for: how each specification last ran, a link to
 * it, and a button to run it.
 */
const payload = ref<SpecificationsPayload | null>(null)
const failed = ref<string | null>(null)
/** The search, spec project, results switch and linked specification, all in the URL. */
const page = useQueryState('q', 'suite', 'results', 'spec')

async function load() {
  failed.value = null
  try {
    const response = await fetch('/api/specifications')
    if (!response.ok) throw new Error(`GET /api/specifications answered ${response.status}`)
    payload.value = (await response.json()) as SpecificationsPayload
  } catch (e) {
    failed.value = e instanceof Error ? e.message : String(e)
  }
}

onMounted(async () => {
  await load()
  if (page.spec) await jumpTo(specAnchor(page.spec))
})

// Reached by shape: the test build type-checks this page without the DOM library
function print() {
  ;(globalThis as { print?: () => void }).print?.()
}

const suites = computed(() => payload.value?.suites.map((x) => x.review.assembly) ?? [])
const specs = computed(() => {
  if (!payload.value) return []
  const all = allSpecs(payload.value).filter((x) => !page.suite || x.suite.review.assembly === page.suite)
  return matching(all, page.q)
})
const counts = computed(() => tally(specs.value))
const share = computed(() =>
  counts.value.steps === 0 ? 100 : Math.round(((counts.value.steps - counts.value.unreadableSteps) * 1000) / counts.value.steps) / 10,
)

// --- Results, when asked for.

const runs = useRunsStore()
const model = useEventModelStore()
const { runners } = storeToRefs(useRunnersStore())
const now = useNow()

const results = computed({
  get: () => page.results === '1',
  set: (on: boolean) => (page.results = on ? '1' : ''),
})

const suiteRuns = computed(() =>
  results.value ? (payload.value?.suites ?? []).flatMap((suite) => runsOf(suite, runs.runsNewestFirst).map((run) => run.runId)) : [],
)
watch(suiteRuns, (ids) => ids.forEach((id) => void ensureRunEvents(id)), { immediate: true })
watch(results, (on) => void (on && !model.descriptor && model.load()), { immediate: true })

const latest = computed(
  () =>
    new Map<SpecificationSuite, Map<string, SpecResult>>(
      results.value ? (payload.value?.suites ?? []).map((suite) => [suite, latestResults(suite, runs.runsNewestFirst)]) : [],
    ),
)
function resultOf(item: ReviewedSpec): SpecResult | undefined {
  return latest.value.get(item.suite)?.get(item.spec.id)
}

/** The checkout a run of this suite would be of, or null when no runner of the suite is attached. */
function checkoutOf(suite: SpecificationSuite): string | null {
  const forSuite = (runners.value ?? []).filter((r) => r.suite === suite.review.assembly)
  if (!forSuite.length) return null
  const directory = suite.review.projectDirectory
  // None in this checkout: the button is given the directory itself, matches no runner, and asks.
  return forSuite.find((r) => !directory || sameCheckout(r.repository, directory))?.repository ?? directory ?? null
}
const checkouts = computed(() => new Map((payload.value?.suites ?? []).map((suite) => [suite, checkoutOf(suite)])))
const withoutRunner = computed(() => [...checkouts.value].filter(([, checkout]) => !checkout).map(([suite]) => suite.review.assembly))

/** What a slice's button runs: its specifications that can run, when one project has them all. */
function runnable(items: ReviewedSpec[]): { specs: string[]; suite: string; checkout: string } | null {
  const suite = items[0]?.suite
  const checkout = suite && checkouts.value.get(suite)
  const ids = items.filter((x) => !x.spec.pending).map((x) => x.spec.id)
  return suite && checkout && ids.length && items.every((x) => x.suite === suite)
    ? { specs: ids, suite: suite.review.assembly, checkout }
    : null
}

/** The slice on the Event Model these specifications are evidence for, when the model has it. */
function modelLink(items: ReviewedSpec[]) {
  const bound = items.map((x) => ({ x, slice: sliceFor(model.descriptor, x.spec.id) })).find((b) => b.slice)
  return bound ? sliceHref(bound.slice!.name, bound.x.spec.id, resultOf(bound.x)?.runId) : null
}

// --- The outline.

const outline = computed(() =>
  grouped(specs.value).flatMap((chapter) =>
    chapter.slices.map((slice) => ({
      anchor: sliceAnchor(chapter.chapter, slice.name),
      label: slice.name,
      specs: slice.rules
        .flatMap((rule) => rule.specs)
        .map((item) => {
          const result = resultOf(item)
          return { id: item.spec.id, title: item.spec.scenario, tone: result && toneOf(result.status) }
        }),
    })),
  ),
)

function goTo(id: string): void {
  page.spec = id
  void jumpTo(specAnchor(id))
}

usePageTitle(() => 'Specifications')
</script>

<template>
  <div class="bm-specifications" data-testid="specifications-view">
    <header class="bm-specs-header">
      <div>
        <h1>Specifications</h1>
        <p v-if="results" class="bm-specs-lede">Read from the build, each with how it last ran.</p>
        <p v-else class="bm-specs-lede">Read from the build. Nothing was run: no verdicts, no timings.</p>
      </div>
      <div class="bm-specs-tools">
        <input v-model="page.q" type="search" placeholder="Find a spec, a rule or a step" aria-label="Find" data-testid="specs-search" />
        <select v-if="suites.length > 1" v-model="page.suite" aria-label="Spec project" data-testid="specs-suite">
          <option value="">Every spec project</option>
          <option v-for="name in suites" :key="name" :value="name">{{ name }}</option>
        </select>
        <label class="bm-specs-switch"><input v-model="results" type="checkbox" data-testid="specs-results" /> Results</label>
        <button type="button" @click="load">Reload</button>
        <button type="button" @click="print">Print</button>
      </div>
    </header>

    <p v-if="failed" class="bm-specs-empty" data-testid="specs-error">{{ failed }}</p>

    <template v-else-if="payload">
      <p class="bm-specs-tally" data-testid="specs-tally">
        {{ counts.specifications }} specification(s), {{ counts.steps }} step(s): {{ counts.steps - counts.unreadableSteps }} read from source ({{ share }}%),
        {{ counts.unreadableSteps }} with an expression shown as written<template v-if="counts.pending">, {{ counts.pending }} pending</template>
      </p>

      <p v-if="results && specs.length" class="bm-specs-tally" data-testid="specs-standing">
        Last results: {{ describeResults(specs.map(resultOf)) }}.
        <template v-if="withoutRunner.length">
          To run them from here, attach a runner for {{ withoutRunner.join(', ') }}: <code>{{ START_A_RUNNER }}</code>
        </template>
      </p>

      <div v-if="!payload.suites.length" class="bm-specs-empty" data-testid="specs-none">
        <p>No spec project with a review was found. Build one with a Bobcat generator that writes it, then reload.</p>
        <p v-if="payload.searched.length">Looked in:</p>
        <ul>
          <li v-for="place in payload.searched" :key="place"><code>{{ place }}</code></li>
        </ul>
        <p>Start the console with <code>bobcat ui --specs &lt;project&gt;</code> to name one.</p>
      </div>

      <p v-else-if="!specs.length" class="bm-specs-empty" data-testid="specs-no-match">No specification matches.</p>

      <div v-else class="bm-specs-layout">
        <SpecOutline :sections="outline" :selected="page.spec" @section="jumpTo" @spec="goTo" />
        <ReviewList :specs="specs" :linked="page.spec">
          <template v-if="results" #slice="{ specs: items }">
            <RunButton
              v-if="runnable(items)"
              :target="{ specs: runnable(items)!.specs }"
              :label="`Run ${runnable(items)!.specs.length}`"
              :suite="runnable(items)!.suite"
              :checkout="runnable(items)!.checkout"
              text
            />
            <router-link v-if="modelLink(items)" :to="modelLink(items)!" class="bm-specs-link" data-testid="review-model-link">Event Model</router-link>
          </template>
          <template #spec="{ item }">
            <router-link
              :to="{ query: { spec: item.spec.id } }"
              class="bm-specs-permalink"
              title="A link to this specification"
              :aria-label="`Link to ${item.spec.scenario}`"
              data-testid="review-permalink"
              >#</router-link
            >
            <template v-if="results">
              <span v-if="resultOf(item)" class="bm-specs-result" :data-tone="toneOf(resultOf(item)!.status)" data-testid="review-result">
                {{ STATUS_WORDS[resultOf(item)!.status] }}
                <span class="bm-specs-age">{{ formatRelative(resultOf(item)!.at, now) }}<template v-if="resultOf(item)!.beforeBuild">, before the last build</template></span>
                <router-link :to="specHref(resultOf(item)!.runId, resultOf(item)!.uid)" class="bm-specs-link" data-testid="review-result-link">open</router-link>
              </span>
              <span v-else class="bm-specs-age" data-testid="review-not-run">not run</span>
              <RunButton
                v-if="runnable([item])"
                :target="{ specs: [item.spec.id] }"
                label="Run"
                :suite="runnable([item])!.suite"
                :checkout="runnable([item])!.checkout"
                text
              />
            </template>
          </template>
        </ReviewList>
      </div>
    </template>
  </div>
</template>

<style scoped>
.bm-specifications {
  max-width: 1360px;
  margin: 0 auto;
  padding: 12px 20px 40px;
}

.bm-specs-header {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: flex-end;
  gap: 12px;
}

.bm-specs-header h1 {
  margin: 0;
  font-size: 1.5em;
}

.bm-specs-lede,
.bm-specs-tally {
  margin: 4px 0;
  color: var(--bc-neutral-400);
}

.bm-specs-layout {
  display: grid;
  grid-template-columns: 240px minmax(0, 1fr);
  gap: 20px;
  align-items: start;
  margin-top: 14px;
}

.bm-specs-switch {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  cursor: pointer;
}

.bm-specs-permalink {
  color: var(--bc-neutral-500);
  text-decoration: none;
}

.bm-specs-link {
  color: var(--bm-link);
  font-size: 12px;
  font-weight: 400;
}

.bm-specs-result {
  display: inline-flex;
  align-items: baseline;
  gap: 6px;
}

.bm-specs-result,
.bm-specs-age {
  font-size: 12px;
}

.bm-specs-age {
  color: var(--bc-neutral-500);
}

.bm-specs-result[data-tone='passed'] {
  color: var(--bm-state-passed);
}

.bm-specs-result[data-tone='failed'] {
  color: var(--bm-state-failed);
}

.bm-specs-result[data-tone='running'] {
  color: var(--bm-state-running);
}

.bm-specs-result[data-tone='acceptance'] {
  color: var(--bm-state-retrying);
}

.bm-specs-tools {
  display: flex;
  gap: 8px;
  align-items: center;
}

.bm-specs-tools input[type='search'] {
  min-width: 260px;
}

.bm-specs-tools input,
.bm-specs-tools select,
.bm-specs-tools button {
  font: inherit;
  padding: 4px 8px;
  border: 1px solid var(--bm-divider);
  border-radius: 4px;
  background: var(--bc-surface);
  color: inherit;
}

.bm-specs-tools button {
  cursor: pointer;
}

.bm-specs-empty {
  margin: 18px 0;
  color: var(--bc-neutral-400);
}

@media print {
  .bm-specs-tools,
  .bm-specs-permalink,
  .bm-specifications :deep(.bm-run-control) {
    display: none;
  }

  .bm-specs-layout {
    display: block;
  }

  .bm-specifications {
    max-width: none;
    padding: 0;
  }
}
</style>
