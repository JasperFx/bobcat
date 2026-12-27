<script setup lang="ts">
import { computed } from 'vue'
import { cellSegmentsOf, isUnreadable, segmentsOf, type SpecReviewStep } from '@/lib/specReview'
import { blockOf } from '@/lib/stepText'
import { valueLines } from '@/lib/valueLines'

/**
 * bobcat#967: one step of a specification read from source. Values set apart as the run board sets them
 * (italic), and an expression the generator could not follow marked, so a reviewer never mistakes source
 * code for a value. No verdict and no timing: nothing ran.
 */
const props = defineProps<{ step: SpecReviewStep; dim?: boolean }>()

const segments = computed(() => segmentsOf(props.step))
const block = computed(() => blockOf(props.step.text))
const keyword = computed(() => props.step.keyword || props.step.kind)
const tableLines = computed(() =>
  (props.step.table ?? '')
    .split('\n')
    .map((x) => x.trim())
    .filter((x) => x.length > 0),
)
</script>

<template>
  <li
    class="bm-review-step"
    :class="{ 'is-marker': step.origin === 'marker', 'is-dim': dim }"
    :data-kind="step.kind"
    :data-origin="step.origin"
    :style="{ paddingLeft: `${(step.depth ?? 0) * 18}px` }"
    data-testid="review-step"
  >
    <!-- One line on purpose: Vue drops whitespace that spans a newline between elements. -->
    <div class="bm-review-head"><strong v-if="keyword" class="bm-keyword" data-testid="review-keyword">{{ keyword }}</strong> <span class="bm-sentence" data-testid="review-sentence"><template v-for="(segment, i) in segments" :key="i"><code v-if="segment.unreadable" class="bm-unreadable" title="Shown as written: the generator could not follow this expression" data-testid="review-unreadable">{{ segment.text }}</code><em v-else-if="segment.value" class="bm-value">{{ segment.text }}</em><template v-else>{{ segment.text }}</template></template></span> <span v-if="isUnreadable(step) && !dim" class="bm-unreadable-note" data-testid="review-unreadable-note">shown as written</span></div>

    <pre v-if="block !== null" class="bm-review-table" data-testid="review-block">{{ block }}</pre>

    <table v-if="step.grid" class="bm-cell-grid" data-testid="review-grid">
      <thead>
        <tr>
          <th v-for="column in step.grid.columns" :key="column">{{ column }}</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="(row, i) in step.grid.rows" :key="i">
          <!-- bobcat#979: a long values cell reads one member per line, an expression shown as written marked in it -->
          <td v-for="(cell, j) in row" :key="j"><div v-for="(line, k) in valueLines(cell)" :key="k" class="bm-cell-line"><template v-for="(segment, m) in cellSegmentsOf(line, step.unreadable)" :key="m"><code v-if="segment.unreadable" class="bm-unreadable" title="Shown as written: the generator could not follow this expression">{{ segment.text }}</code><template v-else>{{ segment.text }}</template></template></div></td>
        </tr>
      </tbody>
    </table>

    <pre v-if="tableLines.length" class="bm-review-table" data-testid="review-table">{{ tableLines.join('\n') }}</pre>
  </li>
</template>

<style scoped>
.bm-review-step {
  list-style: none;
  margin: 3px 0;
  line-height: 1.5;
}

.bm-keyword {
  display: inline-block;
  min-width: 3.4em;
  color: var(--bc-accent-300);
  font-weight: 600;
}

.is-marker .bm-sentence {
  font-style: italic;
  color: var(--bc-neutral-400);
}

.is-dim {
  opacity: 0.75;
}

.bm-value {
  font-style: italic;
  color: var(--bc-neutral-200);
}

.bm-unreadable {
  font-family: var(--bm-font-mono, ui-monospace, SFMono-Regular, Menlo, monospace);
  font-size: 0.92em;
  padding: 0 3px;
  border-radius: 3px;
  background: var(--bm-state-retrying-bg);
  color: var(--bm-state-retrying);
}

.bm-unreadable-note {
  font-size: 0.8em;
  color: var(--bm-state-retrying);
}

.bm-cell-grid {
  margin: 4px 0 6px 3.6em;
  border-collapse: collapse;
  font-size: 0.92em;
}

.bm-cell-grid th,
.bm-cell-grid td {
  border: 1px solid var(--bm-divider);
  padding: 2px 8px;
  text-align: left;
  vertical-align: top;
}

.bm-cell-grid th {
  background: var(--bc-surface-soft);
  font-weight: 600;
}

.bm-review-table {
  margin: 4px 0 6px 3.6em;
  font-size: 0.9em;
  color: var(--bc-neutral-400);
}
</style>
