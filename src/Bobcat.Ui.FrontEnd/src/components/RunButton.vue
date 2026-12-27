<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { storeToRefs } from 'pinia'
import {
  askRunner,
  commandProgress,
  describeTarget,
  findRunners,
  loadRunners,
  runnerForSuite,
  samePath,
  modeFor,
  runnerState,
  START_A_RUNNER,
  type RunnerView,
  type RunTarget,
} from '@/lib/runners'
import { useRunnersStore } from '@/stores/runners-store'
import { useRunsStore } from '@/stores/runs-store'
import { verdictTextOf, verdictToneOf } from '@/lib/runBoard'
import { specHref } from '@/lib/specLinks'
import { useRunMode } from '@/composables/runMode'

/**
 * One run button (stoat#78): a spec, a set of failed specs, a feature, or a slice's bound specs.
 * With one runner that can run the target it is one click: the command goes, and the button's own line
 * follows it to its result. With several, or with one in another checkout than the page's run
 * (`checkout`), it opens a picker showing repository, branch and path, because running in the wrong
 * worktree tests the wrong code. ▾ always opens the picker: it is where the mode is chosen. No runner is said plainly, with the command that starts one,
 * rather than a dead button.
 *
 * The button says which mode it will send (bobcat#787) — `▶ Run again · warm` — from the viewer's
 * remembered choice, which the dialog's Cold / Warm switch changes for every button at once. A
 * runner that offers no warm host gets cold whatever is remembered, and the dialog says so.
 */
const props = withDefaults(
  defineProps<{
    target: RunTarget
    label: string
    text?: boolean
    suite?: string | null
    /** The modes the runner this button is for offers, when known: the chip then says what will be sent. */
    modes?: string[] | null
    /** The checkout the page's run was of: a runner elsewhere is a choice to make, not one to make silently. */
    checkout?: string | null
  }>(),
  { text: false, suite: null, modes: null, checkout: null },
)

const emit = defineEmits<{
  /** The run this button caused, as soon as it is known. */
  started: [runId: string]
}>()

const open = ref(false)
const runners = ref<RunnerView[] | null>(null)
const failedToLoad = ref(false)
/** bobcat#652: the suite's own runner is attached, but no longer has what this button names. */
const renamedAway = ref(false)
const selectedId = ref<string | undefined>(undefined)
const { mode: remembered, choose } = useRunMode()
const sending = ref(false)
const error = ref<string | null>(null)
const notice = ref<string | null>(null)
const asked = ref<{ runnerId: string; commandId: string } | null>(null)

// Following the command (bobcat#784): the console pushes the runner list on every change a command
// makes — sent, accepted, rejected, and the run it caused once that run starts — so the command is
// read off the latest push, from whichever runner holds it now (a restarted runner takes over its
// predecessor's queue). Nothing polls.
const runnersStore = useRunnersStore()
const { runners: pushedRunners } = storeToRefs(runnersStore)
const command = computed(() => {
  const commandId = asked.value?.commandId
  if (!commandId) return undefined
  for (const runner of pushedRunners.value ?? []) {
    const found = runner.commands.find((c) => c.commandId === commandId)
    if (found) return found
  }
  return undefined
})

const selected = computed(() => runners.value?.find((r) => r.runnerId === selectedId.value) ?? null)
const mode = computed(() => (selected.value ? modeFor(selected.value, remembered.value) : 'cold'))
const offersWarm = computed(() => selected.value?.modes.includes('warm') ?? false)

/** The run's own result, pushed like everything else about it: the dialog said "running" long after it had ended. */
const runsStore = useRunsStore()
const runTone = computed(() => {
  const run = command.value?.runId ? runsStore.runById(command.value.runId) : undefined
  return run ? verdictToneOf(run) : 'live'
})
const progress = computed(() => {
  const run = command.value?.runId ? runsStore.runById(command.value.runId) : undefined
  const ended = run && runTone.value !== 'live'
  return commandProgress(command.value, ended ? { label: verdictTextOf(run), failed: runTone.value === 'failed' } : null)
})

const what = computed(() => describeTarget(props.target))

const looking = ref(false)
/** A command on its way: another press would only queue a second one behind it. ▾ still opens the picker. */
const busy = computed(() => asked.value !== null && !(progress.value.done && (progress.value.failed || runTone.value !== 'live')))

/** Whether this press needs no decision: one runner, able to take it, in the checkout the page is about. */
function decided(found: RunnerView[]): boolean {
  const only = found.length === 1 ? found[0]! : null
  return !!only && runnerState(only).tone !== 'bad' && (!props.checkout || samePath(only.repository, props.checkout))
}

async function press(): Promise<void> {
  looking.value = true
  await look()
  looking.value = false
  if (runners.value && decided(runners.value)) await run()
  else open.value = true
  // A refusal is shown with the runner it came from, and what else there is to choose.
  if (error.value) open.value = true
}

async function choosePress(): Promise<void> {
  open.value = true
  await look()
}

async function look(): Promise<void> {
  error.value = null
  notice.value = null
  asked.value = null
  runners.value = null
  failedToLoad.value = false

  const found = await findRunners(props.target)
  failedToLoad.value = found === null
  runners.value = found ?? []
  selectedId.value = runners.value[0]?.runnerId
  renamedAway.value = runners.value.length === 0 && 'specs' in props.target && !!runnerForSuite(await loadRunners(), props.suite)
}

function chooseMode(next: string | number | boolean | undefined): void {
  choose(next === 'warm' ? 'warm' : 'cold')
}

/** The chip: the remembered mode, or — for a button beside a known runner — the one that runner gets. */
const chip = computed(() => (props.modes ? modeFor({ modes: props.modes } as RunnerView, remembered.value) : remembered.value))

/** Warm was asked for, and this runner cannot give it: the run goes cold, and the dialog says so. */
const fellBackToCold = computed(() => remembered.value === 'warm' && selected.value !== null && !offersWarm.value)

async function run(): Promise<void> {
  if (!selected.value) return
  sending.value = true
  error.value = null
  const result = await askRunner(selected.value.runnerId, { ...props.target, mode: mode.value })
  sending.value = false

  if (!result.ok) {
    error.value = result.error
    return
  }

  asked.value = { runnerId: selected.value.runnerId, commandId: result.commandId }
  // A page that mounted no runner list yet has no snapshot for the pushes to update.
  if (runnersStore.runners === null) void runnersStore.load()
}

watch(
  () => command.value?.runId,
  (runId) => {
    if (runId) emit('started', runId)
  },
)

/** Where the result is: the one spec asked for, once its run has it, else the run. */
const resultHref = computed(() => {
  const runId = command.value?.runId
  if (!runId) return null
  const only = 'specs' in props.target && props.target.specs.length === 1 ? props.target.specs[0]! : null
  return only && runsStore.runById(runId)?.scenarios[only] ? specHref(runId, only) : `/runs/${runId}`
})

async function forceNewRunner(): Promise<void> {
  if (!selected.value) return
  const result = await askRunner(selected.value.runnerId, { restart: true })
  notice.value = result.ok ? 'Asked for a new runner — its parent relaunches it.' : null
  error.value = result.ok ? null : result.error
}

function close(): void {
  open.value = false
}

function where(runner: RunnerView): string {
  return [runner.repositorySlug ?? runner.repository, runner.branch ? `@ ${runner.branch}` : null].filter(Boolean).join(' ')
}
</script>

<template>
  <span class="bm-run-control">
  <el-button size="small" :text="text" class="bm-run-button" data-testid="run-button" :data-mode="chip" :loading="looking || sending" :disabled="busy" @click.stop="press">
    ▶ {{ label }} <span class="bm-run-mode-chip" data-testid="run-button-mode">· {{ chip }}</span>
  </el-button>
  <button type="button" class="bm-run-options" title="Choose the runner, or cold or warm" aria-label="Choose the runner, or cold or warm" data-testid="run-options" @click.stop="choosePress">▾</button>
  <span
    v-if="asked && !open"
    class="bm-run-progress bm-run-inline"
    role="status"
    :title="selected ? where(selected) : undefined"
    :data-failed="progress.failed"
    :data-tone="runTone"
    data-testid="run-inline"
    >{{ progress.label }}<template v-if="fellBackToCold"> (cold: no warm host)</template
    ><router-link v-if="resultHref" :to="resultHref" data-testid="run-inline-link" @click.stop>open</router-link></span
  >

  <el-dialog :model-value="open" :title="`Run ${what}`" width="560px" append-to-body @close="close">
    <div v-if="runners === null" class="bm-run-muted">Looking for runners…</div>

    <div v-else-if="runners.length === 0" data-testid="no-runner">
      <p v-if="failedToLoad">The Bobcat UI could not say which runners are there.</p>
      <p v-else-if="renamedAway" data-testid="renamed-away">
        {{ suite }}'s runner no longer has {{ what }}: it was renamed or removed since this run. Run its feature, or
        find it under its new name on the runner's page.
      </p>
      <p v-else>No runner can run this. Start one in the checkout you want it to test:</p>
      <pre v-if="!renamedAway" class="bm-run-command">{{ START_A_RUNNER }}</pre>
    </div>

    <template v-else>
      <el-radio-group v-model="selectedId" class="bm-run-runners" :disabled="asked !== null">
        <el-radio v-for="runner in runners" :key="runner.runnerId" :value="runner.runnerId" class="bm-run-runner" data-testid="runner-choice">
          <span class="bm-run-where">{{ where(runner) }}</span>
          <span class="bm-run-state" :data-tone="runnerState(runner).tone">{{ runnerState(runner).label }}</span>
          <!-- The path is the line under a resolved repository; without one, it already IS the name. -->
          <span class="bm-run-path" :title="runner.statusDetail ?? undefined">{{ [runner.repositorySlug ? runner.repository : null, runner.suite].filter(Boolean).join(' · ') }}</span>
        </el-radio>
      </el-radio-group>

      <div v-if="selected && offersWarm" class="bm-run-mode">
        <el-radio-group :model-value="mode" size="small" :disabled="asked !== null" @update:model-value="chooseMode">
          <el-radio-button value="cold">Cold</el-radio-button>
          <el-radio-button value="warm">Warm</el-radio-button>
        </el-radio-group>
        <span class="bm-run-muted">Cold is a fresh run of the current code; warm reuses a booted host.</span>
      </div>
      <div v-else-if="fellBackToCold" class="bm-run-mode bm-run-muted" data-testid="cold-only">
        This runner offers no warm host, so this run is cold.
      </div>

      <div v-if="asked" class="bm-run-progress" data-testid="run-progress" :data-failed="progress.failed" :data-tone="runTone">
        {{ progress.label }}
        <router-link v-if="command?.runId" :to="`/runs/${command.runId}`" data-testid="run-link" @click="close">open the run</router-link>
      </div>
    </template>

    <el-alert v-if="error" type="error" :title="error" :closable="false" class="bm-run-alert" data-testid="run-error" />
    <el-alert v-if="notice" type="info" :title="notice" :closable="false" class="bm-run-alert" />

    <template #footer>
      <el-button v-if="selected && !asked" text data-testid="force-new-runner" @click="forceNewRunner">Force a new runner</el-button>
      <el-button @click="close">{{ asked ? 'Close' : 'Cancel' }}</el-button>
      <el-button v-if="!asked" type="primary" :disabled="!selected" :loading="sending" data-testid="run-send" @click="run">
        Run
      </el-button>
    </template>
  </el-dialog>
  </span>
</template>

<style scoped>
.bm-run-control {
  display: inline-flex;
  align-items: center;
  gap: 2px;
}

.bm-run-options {
  padding: 2px 5px;
  border: 0;
  background: none;
  color: var(--bc-neutral-500);
  cursor: pointer;
}

.bm-run-options:hover {
  color: var(--bm-link);
}

.bm-run-mode-chip {
  margin-left: 2px;
  font-weight: 400;
  opacity: 0.75;
}

.bm-run-runners {
  display: flex;
  flex-direction: column;
  align-items: stretch;
  gap: 6px;
}

.bm-run-runner {
  height: auto;
  margin-right: 0;
  padding: 4px 0;
  white-space: normal;
}

.bm-run-where {
  font-weight: 600;
}

.bm-run-state {
  margin-left: 8px;
  font-size: 12px;
}

.bm-run-state[data-tone='ok'] {
  color: var(--bm-state-passed);
}

.bm-run-state[data-tone='wait'] {
  color: var(--bm-state-retrying);
}

.bm-run-state[data-tone='bad'] {
  color: var(--bm-state-failed);
}

.bm-run-path {
  display: block;
  font-size: 12px;
  color: var(--bc-neutral-500);
}

.bm-run-mode {
  display: flex;
  align-items: center;
  gap: 10px;
  margin-top: 12px;
}

.bm-run-muted {
  font-size: 12px;
  color: var(--bc-neutral-500);
}

.bm-run-command {
  padding: 8px 10px;
  border-radius: 6px;
  background: var(--bm-state-unreached);
}

.bm-run-progress {
  margin-top: 12px;
  font-size: 13px;
}

.bm-run-inline {
  margin: 0 0 0 4px;
  font-size: 12px;
  font-weight: 400;
}

.bm-run-progress[data-failed='true'] {
  color: var(--bm-state-failed);
}

.bm-run-progress[data-tone='passed'] {
  color: var(--bm-state-passed);
}

.bm-run-progress[data-tone='retried'],
.bm-run-progress[data-tone='acceptance'],
.bm-run-progress[data-tone='empty'],
.bm-run-progress[data-tone='orphaned'] {
  color: var(--bm-state-retrying);
}

.bm-run-progress a {
  margin-left: 8px;
  color: var(--bm-link);
}

.bm-run-alert {
  margin-top: 12px;
}
</style>
