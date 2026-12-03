<script setup lang="ts">
import { toRef } from 'vue'
import { useSessionDisplay } from '@/composables/sessionLinks'

/**
 * Who ran a run (bobcat#906): the agent session's label and link when the composing host supplies
 * them (`AddBobcatUi`'s `DescribeSession`), else the shortened session id. Nothing at all for a run
 * no session started — a person at a terminal, or CI.
 */
const props = defineProps<{ session: string | null | undefined }>()
const display = useSessionDisplay(toRef(props, 'session'))
</script>

<template>
  <span v-if="display" class="bm-run-session" data-testid="run-session">
    <span class="bm-run-session-by">by</span>
    <a v-if="display.url" :href="display.url" :title="display.title" data-testid="run-session-link">{{ display.text }}</a>
    <span v-else :title="display.title" data-testid="run-session-text">{{ display.text }}</span>
  </span>
</template>

<style scoped>
.bm-run-session {
  font-size: 12px;
  color: var(--bm-menu-text);
  white-space: nowrap;
}

.bm-run-session-by {
  margin-right: 4px;
}

.bm-run-session a {
  color: var(--bm-link);
}
</style>
