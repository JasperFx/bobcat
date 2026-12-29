<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { usePageTitle } from '@/composables/pageTitle'
import { formatRelative, useNow } from '@/composables/time'
import { soakConditions, soakRate, type FlakinessLine } from '@/lib/flakiness'

/**
 * bobcat#1029: each test's retry history beside its newest soak. A soak says how often a test fails and how
 * sure that figure is; the retries say how often a run needed one. A soak is never a run, so nothing here
 * counts in the run board.
 */
const lines = ref<FlakinessLine[] | null>(null)
const failed = ref<string | null>(null)
const now = useNow()

usePageTitle(() => 'Flakiness · Bobcat')

async function load() {
  failed.value = null
  try {
    const response = await fetch('/api/flakiness')
    if (!response.ok) throw new Error(`GET /api/flakiness answered ${response.status}`)
    lines.value = (await response.json()) as FlakinessLine[]
  } catch (e) {
    failed.value = e instanceof Error ? e.message : String(e)
  }
}

onMounted(load)
</script>

<template>
  <div class="bm-flakiness" data-testid="flakiness-view">
    <header class="bm-flakiness-header">
      <div>
        <h1>Flakiness</h1>
        <p class="bm-flakiness-lede">Each test's retries across the runs this console holds, beside its newest <code>bobcat soak</code>.</p>
      </div>
      <button type="button" @click="load">Reload</button>
    </header>

    <p v-if="failed" class="bm-flakiness-empty" data-testid="flakiness-error">{{ failed }}</p>
    <p v-else-if="lines && lines.length === 0" class="bm-flakiness-empty" data-testid="flakiness-empty">
      No test was retried in a run this console holds, and none has been soaked. <code>bobcat soak --failed</code> measures what the last run left red.
    </p>

    <table v-else-if="lines" class="bm-flakiness-table">
      <thead>
        <tr>
          <th scope="col">Test</th>
          <th scope="col">Retries</th>
          <th scope="col">Newest soak</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="line in lines" :key="line.uid" data-testid="flakiness-line">
          <th scope="row">
            <span class="bm-flakiness-name">{{ line.displayName }}</span>
            <span v-if="line.suite" class="bm-flakiness-suite">{{ line.suite }}</span>
          </th>
          <td data-testid="flakiness-retries">
            <template v-if="line.retriedRuns > 0">
              retried in {{ line.retriedRuns }} run(s)<template v-if="line.failedAfterRetry">, failed anyway in {{ line.failedAfterRetry }}</template>
              <span v-if="line.lastRetryReason" class="bm-flakiness-detail">last: {{ line.lastRetryReason }}</span>
            </template>
            <span v-else class="bm-flakiness-none">never retried</span>
          </td>
          <td data-testid="flakiness-soak">
            <template v-if="line.latestSoak">
              <span :class="line.latestSoak.test.failed > 0 ? 'bm-flakiness-bad' : 'bm-flakiness-good'">{{ soakRate(line.latestSoak.test) }}</span>
              <span class="bm-flakiness-detail">
                {{ soakConditions(line.latestSoak.test) }}, {{ formatRelative(line.latestSoak.startedAt, now) }}<template v-if="line.latestSoak.commit"> at {{ line.latestSoak.commit }}</template>
              </span>
              <ul v-if="line.latestSoak.test.causes.length" class="bm-flakiness-causes">
                <li v-for="cause in line.latestSoak.test.causes" :key="`${cause.type}:${cause.shape}`">
                  ×{{ cause.count }} <template v-if="cause.type">{{ cause.type }}: </template>{{ cause.shape }}
                </li>
              </ul>
              <ul v-if="line.latestSoak.test.captures?.length" class="bm-flakiness-captures" data-testid="flakiness-captures">
                <li v-for="capture in line.latestSoak.test.captures" :key="`${capture.repetition}:${capture.source}`">
                  repetition {{ capture.repetition }} ({{ capture.source }}): <code>{{ capture.path }}</code>
                  <span v-if="capture.error" class="bm-flakiness-bad"> — {{ capture.error }}</span>
                </li>
              </ul>
            </template>
            <span v-else class="bm-flakiness-none">not soaked</span>
          </td>
        </tr>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.bm-flakiness {
  padding: 1rem 1.5rem;
}

.bm-flakiness-header {
  display: flex;
  justify-content: space-between;
  align-items: flex-start;
  gap: 1rem;
}

.bm-flakiness-lede,
.bm-flakiness-empty,
.bm-flakiness-detail,
.bm-flakiness-suite,
.bm-flakiness-none {
  color: var(--bm-text-muted, #6b7280);
}

.bm-flakiness-table {
  width: 100%;
  border-collapse: collapse;
  margin-top: 1rem;
}

.bm-flakiness-table th,
.bm-flakiness-table td {
  text-align: left;
  vertical-align: top;
  padding: 0.5rem 0.75rem;
  border-bottom: 1px solid var(--bm-border, #e5e7eb);
}

.bm-flakiness-name,
.bm-flakiness-suite,
.bm-flakiness-detail {
  display: block;
}

.bm-flakiness-suite,
.bm-flakiness-detail {
  font-size: 0.85em;
  font-weight: normal;
}

.bm-flakiness-causes,
.bm-flakiness-captures {
  margin: 0.25rem 0 0;
  padding-left: 1.1rem;
  font-size: 0.85em;
}

.bm-flakiness-bad {
  color: var(--bm-failed, #b91c1c);
}

.bm-flakiness-good {
  color: var(--bm-passed, #15803d);
}
</style>
