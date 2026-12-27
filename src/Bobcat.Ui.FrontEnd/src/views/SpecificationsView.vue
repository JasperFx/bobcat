<script setup lang="ts">
import { usePageTitle } from '@/composables/pageTitle'
import { computed, onMounted, ref } from 'vue'
import ReviewList from '@/components/ReviewList.vue'
import { allSpecs, matching, tally, type SpecificationsPayload } from '@/lib/specReview'

/**
 * bobcat#967: the Specifications tab. Every specification of the spec projects the console was pointed at, read
 * from their builds with nothing run: no verdicts, no timings, no run buttons. It is for reading and reviewing,
 * and it prints.
 */
const payload = ref<SpecificationsPayload | null>(null)
const failed = ref<string | null>(null)
const search = ref('')
const suite = ref('')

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

onMounted(load)

// Reached by shape: the test build type-checks this page without the DOM library
function print() {
  ;(globalThis as { print?: () => void }).print?.()
}

const suites = computed(() => payload.value?.suites.map((x) => x.review.assembly) ?? [])
const specs = computed(() => {
  if (!payload.value) return []
  const all = allSpecs(payload.value).filter((x) => !suite.value || x.suite.review.assembly === suite.value)
  return matching(all, search.value)
})
const counts = computed(() => tally(specs.value))
const share = computed(() =>
  counts.value.steps === 0 ? 100 : Math.round(((counts.value.steps - counts.value.unreadableSteps) * 1000) / counts.value.steps) / 10,
)

usePageTitle(() => 'Specifications')
</script>

<template>
  <div class="bm-specifications" data-testid="specifications-view">
    <header class="bm-specs-header">
      <div>
        <h1>Specifications</h1>
        <p class="bm-specs-lede">Read from the build. Nothing was run: no verdicts, no timings.</p>
      </div>
      <div class="bm-specs-tools">
        <input v-model="search" type="search" placeholder="Find a spec, a rule or a step" aria-label="Find" data-testid="specs-search" />
        <select v-if="suites.length > 1" v-model="suite" aria-label="Spec project" data-testid="specs-suite">
          <option value="">Every spec project</option>
          <option v-for="name in suites" :key="name" :value="name">{{ name }}</option>
        </select>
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

      <div v-if="!payload.suites.length" class="bm-specs-empty" data-testid="specs-none">
        <p>No spec project with a review was found. Build one with a Bobcat generator that writes it, then reload.</p>
        <p v-if="payload.searched.length">Looked in:</p>
        <ul>
          <li v-for="place in payload.searched" :key="place"><code>{{ place }}</code></li>
        </ul>
        <p>Start the console with <code>bobcat ui --specs &lt;project&gt;</code> to name one.</p>
      </div>

      <ReviewList v-else :specs="specs" />
    </template>
  </div>
</template>

<style scoped>
.bm-specifications {
  max-width: 1100px;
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

.bm-specs-tools {
  display: flex;
  gap: 8px;
  align-items: center;
}

.bm-specs-tools input {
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
  .bm-specs-tools {
    display: none;
  }

  .bm-specifications {
    max-width: none;
    padding: 0;
  }
}
</style>
