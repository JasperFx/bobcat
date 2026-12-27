<script setup lang="ts">
import { computed } from 'vue'
import type { RunState } from '@/stores/runs-store'
import { gateProgressText, type GateGroup } from '@/lib/gateRuns'
import RunCard from '@/components/RunCard.vue'
import { formatDuration, formatRelative, useNow } from '@/composables/time'

/**
 * One gate on the board (bobcat#915): the runs a gate published for its units, under the tag prefix they
 * share. The row says how far the gate is (units done and failed out of the units seen so far), its worst
 * verdict, and its time from the first unit's start to the last one's finish. Expanding lists the unit
 * runs, each under its unit name, since a run card leaves its suite name to the row above it.
 */
const props = defineProps<{ gate: GateGroup<RunState>; expanded: boolean }>()

const emit = defineEmits<{
  toggle: []
  eject: [run: RunState]
  ejectOlder: [run: RunState]
  ejectOthers: [run: RunState]
}>()

const now = useNow()

const progress = computed(() => gateProgressText(props.gate))

/** First start to last finish; while a unit is live, first start to now. */
const elapsed = computed(() =>
  formatDuration(props.gate.startedAt, props.gate.finishedAt ?? new Date(now.value).toISOString()),
)

const age = computed(() => formatRelative(props.gate.finishedAt ?? props.gate.startedAt, now.value))

/** The worst verdict in a word, as the suite rows say it. */
const VERDICT_TEXT: Record<GateGroup<RunState>['tone'], string> = {
  live: 'running',
  passed: 'passed',
  retried: 'passed on retry',
  acceptance: 'acceptance not yet passing',
  failed: 'failed',
  empty: 'a unit ran no tests',
  orphaned: 'a unit was orphaned',
  unknown: 'no verdict',
}
const verdict = computed(() => VERDICT_TEXT[props.gate.tone])
</script>

<template>
  <section class="bm-gate" :data-live="gate.live.length > 0" :data-expanded="expanded" data-testid="gate-row">
    <div class="bm-gate-row">
      <button
        type="button"
        class="bm-gate-toggle"
        :aria-expanded="expanded"
        :aria-label="`${expanded ? 'Collapse' : 'Expand'} gate ${gate.prefix}`"
        data-testid="gate-toggle"
        @click="emit('toggle')"
      >
        {{ expanded ? '▾' : '▸' }}
      </button>
      <span class="bm-gate-kind">gate</span>
      <span class="bm-gate-name" :title="gate.prefix" data-testid="gate-name">{{ gate.prefix }}</span>
      <span class="bm-gate-progress" :data-tone="gate.tone" data-testid="gate-progress">{{ progress }}</span>
      <span class="bm-gate-verdict" :data-tone="gate.tone" data-testid="gate-verdict">{{ verdict }}</span>
      <span v-if="elapsed" class="bm-gate-time" data-testid="gate-elapsed" :title="age ?? undefined">{{ elapsed }}</span>
    </div>

    <div v-if="expanded" class="bm-gate-units" data-testid="gate-units">
      <div v-for="entry in gate.units" :key="entry.run.runId" class="bm-gate-unit" data-testid="gate-unit">
        <span class="bm-gate-unit-name" data-testid="gate-unit-name">{{ entry.unit }}</span>
        <RunCard
          :run="entry.run"
          :latest="false"
          @eject="emit('eject', $event)"
          @eject-older="emit('ejectOlder', $event)"
          @eject-others="emit('ejectOthers', $event)"
        />
      </div>
    </div>
  </section>
</template>

<style scoped>
.bm-gate {
  padding: 6px 10px;
  margin-bottom: 6px;
  border: 1px solid var(--bc-neutral-800);
  border-radius: 6px;
}

.bm-gate[data-live='true'] {
  border-color: var(--bm-state-running);
}

.bm-gate-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px 12px;
  min-width: 0;
}

.bm-gate-toggle {
  width: 22px;
  height: 22px;
  padding: 0;
  border: 0;
  border-radius: 4px;
  background: transparent;
  color: var(--bm-menu-text);
  cursor: pointer;
  font-size: 12px;
}

.bm-gate-toggle:hover {
  background: var(--bm-menu-hover);
  color: var(--bc-coat);
}

.bm-gate-kind {
  flex: none;
  padding: 0 7px;
  border: 1px solid var(--bc-neutral-800);
  border-radius: 999px;
  font-size: 11px;
  line-height: 18px;
  color: var(--bc-neutral-300);
}

.bm-gate-name {
  font-weight: 500;
  color: var(--bc-coat);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  max-width: 360px;
}

.bm-gate-progress {
  flex: 1;
  min-width: 0;
  font-size: 13px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.bm-gate-verdict {
  font-size: 12px;
  white-space: nowrap;
}

.bm-gate-time {
  font-size: 12px;
  color: var(--bm-menu-text);
  white-space: nowrap;
}

[data-tone='passed'] {
  color: var(--bm-state-passed);
}

[data-tone='retried'],
[data-tone='acceptance'],
[data-tone='empty'],
[data-tone='orphaned'] {
  color: var(--bm-state-retrying);
}

[data-tone='failed'] {
  color: var(--bm-state-failed);
}

[data-tone='live'] {
  color: var(--bm-state-running);
}

.bm-gate-units {
  margin: 8px 0 2px 34px;
}

.bm-gate-unit + .bm-gate-unit {
  margin-top: 6px;
}

.bm-gate-unit-name {
  display: block;
  font-size: 12px;
  font-weight: 500;
  color: var(--bc-neutral-300);
  margin-bottom: 2px;
}
</style>
