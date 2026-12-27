<script setup lang="ts">
import { computed } from 'vue'
import ReviewSpec from '@/components/ReviewSpec.vue'
import { grouped, sliceAnchor, type ReviewedSpec } from '@/lib/specReview'

/**
 * bobcat#967: specifications grouped as an Event Model reads them, chapter, slice, then rule, each spec in
 * the order it sits in its file. The Specifications tab and the static review page (`bobcat preview --html`)
 * both render through this, so the two cannot disagree.
 */
const props = defineProps<{ specs: ReviewedSpec[]; linked?: string | null }>()

/** What the console puts beside a slice or a specification: results, run buttons, links. The static page puts nothing. */
defineSlots<{ slice?(props: { specs: ReviewedSpec[] }): unknown; spec?(props: { item: ReviewedSpec }): unknown }>()

const chapters = computed(() => grouped(props.specs))
</script>

<template>
  <div class="bm-review-list" data-testid="review-list">
    <section v-for="chapter in chapters" :key="chapter.chapter ?? ''" class="bm-review-chapter" data-testid="review-chapter">
      <h2 v-if="chapter.chapter">Chapter: {{ chapter.chapter }}</h2>
      <section v-for="slice in chapter.slices" :key="slice.name" class="bm-review-slice" :id="sliceAnchor(chapter.chapter, slice.name)" data-testid="review-slice" :data-slice="slice.name">
        <h3>
          {{ slice.name }}
          <span v-if="slice.pattern" class="bm-pattern">{{ slice.pattern }}</span>
          <slot name="slice" :specs="slice.rules.flatMap((x) => x.specs)" />
        </h3>
        <p v-if="slice.rules[0]?.specs[0]?.spec.featureDescription" class="bm-feature-description" data-testid="review-feature-description">{{ slice.rules[0].specs[0].spec.featureDescription }}</p>
        <div v-for="rule in slice.rules" :key="rule.rule ?? ''" class="bm-review-rule" data-testid="review-rule">
          <p v-if="rule.rule" class="bm-rule"><strong>Rule:</strong> {{ rule.rule }}</p>
          <ReviewSpec v-for="item in rule.specs" :key="item.spec.id" :item="item" :linked="item.spec.id === linked">
            <slot name="spec" :item="item" />
          </ReviewSpec>
        </div>
      </section>
    </section>
  </div>
</template>

<style scoped>
.bm-feature-description {
  margin: 2px 0 6px;
  color: var(--bc-neutral-400);
}

.bm-review-chapter h2 {
  margin: 22px 0 6px;
  font-size: 1.25em;
}

.bm-review-slice {
  margin: 14px 0 18px;
  break-inside: avoid-page;
}

.bm-review-slice h3 {
  margin: 0 0 4px;
  font-size: 1.08em;
  display: flex;
  align-items: baseline;
  gap: 8px;
}

.bm-pattern {
  font-size: 0.72em;
  font-weight: 500;
  padding: 1px 7px;
  border-radius: 8px;
  background: var(--bc-section);
  color: var(--bc-neutral-300);
}

.bm-rule {
  margin: 10px 0 2px;
  color: var(--bc-neutral-300);
}
</style>
