<script setup lang="ts">
import { computed } from 'vue'
import ReviewStep from '@/components/ReviewStep.vue'
import { examplesByTable, sourceLinkOf, specAnchor, type ReviewedSpec } from '@/lib/specReview'

/**
 * bobcat#967: one specification as a reviewer reads it, from the build. Its title, whether it is pending, where
 * it is (an editor link), a theory's examples, and its steps. When a step could not be read from source and the
 * spec has run before, the last run's steps sit under it, marked current or stale against the source as it is now.
 */
const props = defineProps<{ item: ReviewedSpec; showRule?: boolean; bare?: boolean; linked?: boolean }>()

const spec = computed(() => props.item.spec)
const link = computed(() => sourceLinkOf(props.item))
const lastRunAt = computed(() => (props.item.lastRun ? new Date(props.item.lastRun.at).toLocaleString() : ''))
</script>

<template>
  <article :id="specAnchor(spec.id)" class="bm-review-spec" :data-linked="linked || undefined" :data-pending="spec.pending || undefined" data-testid="review-spec" :data-spec="spec.id">
    <header class="bm-review-title">
      <h4 v-if="!bare">{{ spec.scenario }}</h4>
      <span v-if="spec.pending" class="bm-pending" data-testid="review-pending">pending</span>
      <span v-if="showRule && spec.rule" class="bm-rule-tag">Rule: {{ spec.rule }}</span>
      <slot />
      <a v-if="link" class="bm-source" :href="link" :title="`Open ${spec.file}:${spec.line} in your editor`" data-testid="review-source">{{ spec.file }}:{{ spec.line }}</a>
      <span v-else-if="spec.file" class="bm-source">{{ spec.file }}:{{ spec.line }}</span>
    </header>

    <p v-if="spec.description" class="bm-quiet" data-testid="review-description">{{ spec.description }}</p>

    <template v-for="(group, i) in examplesByTable(spec)" :key="i">
      <p v-if="group.table" class="bm-quiet" data-testid="review-examples-name">Examples: {{ group.table }}</p>
      <ul class="bm-examples" data-testid="review-examples">
        <li v-for="example in group.examples" :key="example"><code>{{ example }}</code></li>
      </ul>
    </template>

    <ol class="bm-review-steps">
      <ReviewStep v-for="(step, i) in spec.steps" :key="i" :step="step" />
    </ol>

    <p v-if="!spec.steps.length && spec.pending" class="bm-quiet">Pending: no steps written yet.</p>
    <p v-else-if="!spec.steps.length" class="bm-quiet">No steps could be read from this specification.</p>

    <section v-if="item.lastRun" class="bm-last-run" :data-current="item.lastRunCurrent" data-testid="review-last-run">
      <p v-if="item.lastRunCurrent" class="bm-last-run-note">As it last ran, {{ lastRunAt }}. The source has not changed since.</p>
      <p v-else class="bm-last-run-note is-stale" data-testid="review-stale">As it last ran, {{ lastRunAt }}. <strong>Stale:</strong> the source has changed since.</p>
      <ol class="bm-review-steps">
        <ReviewStep v-for="(step, i) in item.lastRun.steps" :key="i" :step="step" dim />
      </ol>
    </section>
  </article>
</template>

<style scoped>
.bm-review-spec {
  padding: 10px 14px;
  margin: 8px 0;
  border: 1px solid var(--bm-divider);
  border-radius: 6px;
  background: var(--bc-surface);
  break-inside: avoid;
}

.bm-review-spec[data-pending] {
  border-style: dashed;
}

/* The specification a link named. */
.bm-review-spec[data-linked] {
  border-color: var(--bm-link);
}

.bm-review-title {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 8px;
}

.bm-review-title h4 {
  margin: 0;
  font-size: 1em;
}

.bm-pending {
  font-size: 0.78em;
  padding: 1px 6px;
  border-radius: 8px;
  background: var(--bm-state-retrying-bg);
  color: var(--bm-state-retrying);
}

.bm-rule-tag {
  font-size: 0.82em;
  color: var(--bc-neutral-400);
}

.bm-source {
  margin-left: auto;
  font-size: 0.8em;
  color: var(--bc-neutral-500);
  font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
}

a.bm-source {
  color: var(--bm-link);
  text-decoration: none;
}

a.bm-source:hover {
  text-decoration: underline;
}

.bm-review-steps {
  margin: 6px 0 0;
  padding: 0;
}

.bm-examples {
  margin: 4px 0;
  padding-left: 18px;
  font-size: 0.85em;
  color: var(--bc-neutral-400);
}

.bm-quiet {
  margin: 6px 0 0;
  color: var(--bc-neutral-500);
  font-style: italic;
}

.bm-last-run {
  margin-top: 8px;
  padding: 6px 10px;
  border-left: 3px solid var(--bm-divider);
  background: var(--bc-surface-soft);
}

.bm-last-run-note {
  margin: 0 0 4px;
  font-size: 0.85em;
  color: var(--bc-neutral-400);
}

.bm-last-run-note.is-stale {
  color: var(--bm-state-retrying);
}

@media print {
  .bm-review-spec {
    border-color: #999;
    background: none;
  }

  a.bm-source {
    color: inherit;
  }
}
</style>
