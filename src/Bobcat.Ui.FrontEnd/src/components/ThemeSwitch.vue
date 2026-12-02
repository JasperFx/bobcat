<script setup lang="ts">
import { THEME_CHOICES, useTheme, type ThemeChoice } from '@/lib/theme'

/**
 * Light / Dark / System (bobcat#899): three plain buttons, no Element Plus, so the results page —
 * which carries none — shows the same switch as the board.
 */
const { choice, setChoice } = useTheme()

const LABELS: Record<ThemeChoice, string> = { light: 'Light', dark: 'Dark', system: 'System' }
const TITLES: Record<ThemeChoice, string> = {
  light: 'Light theme',
  dark: 'Dark theme',
  system: 'Follow the operating system',
}
</script>

<template>
  <div class="bm-theme-switch" role="group" aria-label="Theme" data-testid="theme-switch">
    <button
      v-for="option in THEME_CHOICES"
      :key="option"
      type="button"
      class="bm-theme-option"
      :class="{ 'is-active': choice === option }"
      :aria-pressed="choice === option"
      :title="TITLES[option]"
      :data-theme-choice="option"
      @click="setChoice(option)"
    >
      {{ LABELS[option] }}
    </button>
  </div>
</template>

<style scoped>
.bm-theme-switch {
  display: inline-flex;
  align-items: center;
  border: 1px solid var(--bc-neutral-800);
  border-radius: 6px;
  overflow: hidden;
}

.bm-theme-option {
  padding: 3px 9px;
  font: inherit;
  font-size: 12px;
  line-height: 18px;
  color: var(--bm-menu-text);
  background: transparent;
  border: none;
  cursor: pointer;
}

.bm-theme-option + .bm-theme-option {
  border-left: 1px solid var(--bc-neutral-800);
}

.bm-theme-option:hover {
  color: var(--bc-coat);
  background: var(--bm-menu-hover);
}

.bm-theme-option.is-active {
  color: var(--bm-menu-active-text);
  box-shadow: inset 0 -2px 0 var(--bc-accent);
}
</style>
