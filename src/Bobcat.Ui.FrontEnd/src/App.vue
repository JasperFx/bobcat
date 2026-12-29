<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { useRoute } from 'vue-router'
import { useSignalR } from '@/composables/useSignalR'
import StatusStrip from '@/components/StatusStrip.vue'
import ThemeSwitch from '@/components/ThemeSwitch.vue'

const route = useRoute()
const { connect } = useSignalR()

onMounted(() => {
  void connect()
})

const onEventModel = computed(() => route.path.startsWith('/event-model'))
const onSpecifications = computed(() => route.path.startsWith('/specifications'))
const onFlakiness = computed(() => route.path.startsWith('/flakiness'))
const onRuns = computed(() => !onEventModel.value && !onSpecifications.value && !onFlakiness.value)
</script>

<template>
  <div class="bm-app">
    <header class="bm-topbar">
      <div class="bm-brand">
        <img src="/bobcat-mark.svg" alt="" class="bm-brand-mark" />
        <span class="bm-brand-word">Bobcat</span>
      </div>
      <nav class="bm-tabs">
        <router-link to="/runs" class="bm-tab" :class="{ 'is-active': onRuns }">Runs</router-link>
        <router-link to="/event-model" class="bm-tab" :class="{ 'is-active': onEventModel }">Event Model</router-link>
        <!-- bobcat#967: every specification read from the build, for review; nothing runs from here -->
        <router-link to="/specifications" class="bm-tab" :class="{ 'is-active': onSpecifications }" data-testid="tab-specifications">Specifications</router-link>
        <!-- bobcat#1029: each test's retries beside its newest bobcat soak -->
        <router-link to="/flakiness" class="bm-tab" :class="{ 'is-active': onFlakiness }" data-testid="tab-flakiness">Flakiness</router-link>
      </nav>
      <!-- bobcat#899: Light / Dark / System, remembered per browser; ?theme= or bobcat ui --theme forces it. -->
      <ThemeSwitch class="bm-theme" />
      <a
        class="bm-company"
        href="https://jasperfx.net"
        target="_blank"
        rel="noopener noreferrer"
        title="JasperFx"
      >
        <img src="/jasperfx-logo-128.png" alt="JasperFx" class="bm-company-logo" />
      </a>
    </header>
    <!-- bobcat#786: one status line on every page — the runner, a broken build, the live run,
         bobcat watch and the connection — in place of the header's "connected" text. -->
    <StatusStrip class="bm-status-strip" />
    <main class="bm-main">
      <router-view />
    </main>
  </div>
</template>

<style scoped>
.bm-app {
  min-height: 100vh;
  display: flex;
  flex-direction: column;
}

.bm-topbar {
  display: flex;
  align-items: stretch;
  gap: 24px;
  height: 52px;
  padding: 0 20px;
  border-bottom: 1px solid var(--bm-divider);
}

.bm-brand {
  display: flex;
  align-items: center;
  gap: 10px;
}

.bm-brand-mark {
  width: 26px;
  height: 26px;
}

.bm-brand-word {
  font-size: 16px;
  font-weight: 600;
  letter-spacing: -0.01em;
  color: var(--bc-coat);
}

.bm-tabs {
  display: flex;
  align-items: stretch;
}

.bm-tab {
  display: inline-flex;
  align-items: center;
  padding: 0 14px;
  font-size: 13px;
  color: var(--bm-menu-text);
  text-decoration: none;
}

.bm-tab:hover {
  color: var(--bc-coat);
  background: var(--bm-menu-hover);
}

/* Active is accent text over an accent underline. */
.bm-tab.is-active {
  color: var(--bm-menu-active-text);
  box-shadow: inset 0 -2px 0 var(--bc-accent);
}

.bm-theme {
  margin-left: auto;
  align-self: center;
}

.bm-company {
  display: flex;
  align-items: center;
}

.bm-company-logo {
  width: 24px;
  height: 24px;
  object-fit: contain;
  opacity: 0.8;
}

.bm-company:hover .bm-company-logo {
  opacity: 1;
}

.bm-main {
  flex: 1;
  padding: 20px;
}

/* bobcat#967: a page printed (the Specifications tab, mostly) is the page, not the console around it */
@media print {
  .bm-topbar,
  .bm-status-strip {
    display: none;
  }
}
</style>
