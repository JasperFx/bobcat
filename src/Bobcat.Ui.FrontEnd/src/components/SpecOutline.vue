<script setup lang="ts">
import { reactive } from 'vue'
import type { ResultTone } from '@/lib/specResults'

/**
 * A page of specifications as a table of contents, for the Specifications tab and a runner's page. Clicking a
 * section or a specification asks the page to go there; a long suite starts folded, so its sections fit a screen.
 */
export interface OutlineSection {
  /** The id of the section's element on the page. */
  anchor: string
  label: string
  specs: { id: string; title: string; tone?: ResultTone }[]
}

const props = defineProps<{ sections: OutlineSection[]; selected?: string | null }>()
const emit = defineEmits<{ section: [anchor: string]; spec: [id: string] }>()

/** More specifications than this and the sections start folded. */
const FOLD_OVER = 40
const GLYPHS: Record<ResultTone, string> = { passed: '✓', failed: '✗', running: '▶', acceptance: '◌' }

/** The reader's own folds, over the default. */
const own = reactive(new Map<string, boolean>())

function isOpen(section: OutlineSection): boolean {
  const total = props.sections.reduce((sum, s) => sum + s.specs.length, 0)
  return own.get(section.anchor) ?? (total <= FOLD_OVER || section.specs.some((s) => s.id === props.selected))
}

function failures(section: OutlineSection): number {
  return section.specs.filter((s) => s.tone === 'failed').length
}
</script>

<template>
  <nav class="bm-outline" aria-label="Specifications on this page" data-testid="spec-outline">
    <ul>
      <li v-for="section in sections" :key="section.anchor" data-testid="outline-section">
        <div class="bm-outline-row">
          <button
            type="button"
            class="bm-outline-fold"
            :aria-expanded="isOpen(section)"
            :aria-label="`${isOpen(section) ? 'Fold' : 'Unfold'} ${section.label}`"
            data-testid="outline-fold"
            @click="own.set(section.anchor, !isOpen(section))"
          >{{ isOpen(section) ? '▾' : '▸' }}</button>
          <button type="button" class="bm-outline-section" :title="section.label" @click="emit('section', section.anchor)">
            <span class="bm-outline-name">{{ section.label }}</span>
            <span v-if="failures(section)" class="bm-outline-glyph" data-tone="failed" data-testid="outline-failures">✗{{ failures(section) }}</span>
            <span class="bm-outline-count">{{ section.specs.length }}</span>
          </button>
        </div>
        <ul v-if="isOpen(section)" class="bm-outline-specs">
          <li v-for="spec in section.specs" :key="spec.id">
            <button
              type="button"
              class="bm-outline-spec"
              :title="spec.title"
              :aria-current="spec.id === selected || undefined"
              data-testid="outline-spec"
              @click="emit('spec', spec.id)"
            >
              <span v-if="spec.tone" class="bm-outline-glyph" :data-tone="spec.tone">{{ GLYPHS[spec.tone] }}</span>
              <span class="bm-outline-name">{{ spec.title }}</span>
            </button>
          </li>
        </ul>
      </li>
    </ul>
  </nav>
</template>

<style scoped>
.bm-outline {
  position: sticky;
  top: 12px;
  max-height: calc(100vh - 24px);
  overflow: auto;
  padding-right: 6px;
  font-size: 12px;
}

.bm-outline ul {
  list-style: none;
  margin: 0;
  padding: 0;
}

.bm-outline .bm-outline-specs {
  padding-left: 18px;
}

.bm-outline-row {
  display: flex;
  align-items: center;
}

.bm-outline button {
  border: 0;
  border-radius: 4px;
  background: transparent;
  color: var(--bc-neutral-300);
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.bm-outline button:hover {
  background: var(--bm-menu-hover);
  color: var(--bc-coat);
}

.bm-outline-section,
.bm-outline-spec {
  display: flex;
  align-items: center;
  gap: 6px;
  width: 100%;
  min-width: 0;
  padding: 2px 4px;
}

.bm-outline .bm-outline-section {
  font-weight: 600;
}

.bm-outline button[aria-current] {
  background: var(--bm-menu-hover);
  color: var(--bc-coat);
}

.bm-outline-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-outline-count {
  font-weight: 400;
  color: var(--bm-menu-text);
}

.bm-outline-glyph[data-tone='passed'] {
  color: var(--bm-state-passed);
}

.bm-outline-glyph[data-tone='failed'] {
  color: var(--bm-state-failed);
}

.bm-outline-glyph[data-tone='running'] {
  color: var(--bm-state-running);
}

.bm-outline-glyph[data-tone='acceptance'] {
  color: var(--bm-state-retrying);
}

@media print {
  .bm-outline {
    display: none;
  }
}
</style>
