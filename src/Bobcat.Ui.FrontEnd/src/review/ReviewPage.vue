<script setup lang="ts">
import { computed, ref } from 'vue'
import ReviewList from '@/components/ReviewList.vue'
import { allSpecs, matching, tally, type SpecificationsPayload } from '@/lib/specReview'

/**
 * bobcat#967: the review page `bobcat preview --html` writes. The Specifications tab without the console: the same
 * grouping and the same steps, read from the build, with nothing run.
 */
const props = defineProps<{ data: SpecificationsPayload; error: string | null }>()

const search = ref('')
const specs = computed(() => matching(allSpecs(props.data), search.value))
const counts = computed(() => tally(specs.value))
const share = computed(() =>
  counts.value.steps === 0 ? 100 : Math.round(((counts.value.steps - counts.value.unreadableSteps) * 1000) / counts.value.steps) / 10,
)
const projects = computed(() => props.data.suites.map((x) => x.review.assembly).join(', '))
const built = computed(() => {
  const times = props.data.suites.map((x) => x.builtAt).filter((x): x is string => !!x)
  return times.length ? new Date(times.sort().at(-1)!).toLocaleString() : null
})
</script>

<template>
  <div class="bm-review-page" data-testid="review-page">
    <header class="bm-review-page-header">
      <h1>Specifications</h1>
      <p class="bm-lede">
        {{ projects }}<template v-if="built">, built {{ built }}</template>. Read from the build; nothing was run.
      </p>
      <input v-model="search" type="search" placeholder="Find a spec, a rule or a step" aria-label="Find" class="bm-find" />
      <p class="bm-lede" data-testid="review-tally">
        {{ counts.specifications }} specification(s), {{ counts.steps }} step(s): {{ counts.steps - counts.unreadableSteps }} read from source ({{ share }}%),
        {{ counts.unreadableSteps }} with an expression shown as written<template v-if="counts.pending">, {{ counts.pending }} pending</template>
      </p>
    </header>

    <p v-if="error" class="bm-lede" data-testid="review-error">{{ error }}</p>
    <ReviewList v-else :specs="specs" />
  </div>
</template>

<style>
body {
  margin: 0;
  background: var(--bc-ground);
  color: var(--bc-coat);
  font-family: Inter, system-ui, -apple-system, 'Segoe UI', sans-serif;
}
</style>

<style scoped>
.bm-review-page {
  max-width: 1100px;
  margin: 0 auto;
  padding: 16px 20px 40px;
}

.bm-review-page h1 {
  margin: 0;
}

.bm-lede {
  margin: 4px 0;
  color: var(--bc-neutral-400);
}

.bm-find {
  margin: 8px 0 4px;
  min-width: 300px;
  font: inherit;
  padding: 4px 8px;
  border: 1px solid var(--bm-divider);
  border-radius: 4px;
  background: var(--bc-surface);
  color: inherit;
}

@media print {
  .bm-find {
    display: none;
  }
}
</style>
