<script setup lang="ts">
import { computed } from 'vue'
import { formatDuration } from '@/composables/time'
import { useRunsStore, type LaneState, type RunProgressState, type RunState } from '@/stores/runs-store'

/**
 * The run detail's view of a supervised run's topology (issue #84): every lane with what it
 * was handed and what it is on now, the recycle timeline, and each worker death with the exit
 * code and last standard error the supervisor captured — plus the observability cluster
 * (issues #145/#146/#148/#149): the live progress heartbeat, per-lane worker pids, and the
 * stalled-test list. Renders nothing for an in-process run.
 *
 * Once the run has finished (bobcat#918) the heartbeat is history: the block says how the workers
 * ended, from the run's final counts rather than the last progress sample, and drops the "in
 * flight", "longest running" and "Running now" that only mean something while it runs. An orphaned
 * run keeps its last sample, said as what was last heard, since that is the last thing known.
 */
const props = defineProps<{ run: RunState }>()

const runs = useRunsStore()

function runningNames(lane: LaneState): string {
  return runs
    .runningIn(props.run, lane)
    .map((s) => s.scenario || s.uid)
    .join(', ')
}

function clock(at: string): string {
  const date = new Date(at)
  return Number.isNaN(date.getTime()) ? at : date.toLocaleTimeString()
}

function elapsed(ms: number): string {
  const seconds = Math.floor(ms / 1000)
  if (seconds >= 3600) return `${Math.floor(seconds / 3600)}h${String(Math.floor((seconds % 3600) / 60)).padStart(2, '0')}m`
  if (seconds >= 60) return `${Math.floor(seconds / 60)}m${String(seconds % 60).padStart(2, '0')}s`
  return `${seconds}s`
}

function megabytes(bytes: number): string {
  return `${Math.round(bytes / (1024 * 1024))} MB`
}

/**
 * How the workers ended (bobcat#918): how long the run took, its final counts, the lanes and how
 * many of them crashed, and the peak worker RSS when it was sampled.
 */
function finishedLine(run: RunState): string {
  const took =
    formatDuration(run.startedAt, run.finishedAt) ?? (run.progress ? elapsed(run.progress.elapsedMs) : null)
  const parts: string[] = []
  if (took) parts.push(`took ${took}`)

  const counts = run.counts
  if (counts) {
    const total =
      counts.passed + counts.failed + counts.passedOnRetry + counts.indeterminate + (counts.skipped ?? 0)
    const outcomes = [
      [counts.passed, 'passed'],
      [counts.passedOnRetry, 'passed on retry'],
      [counts.failed, 'failed'],
      [counts.indeterminate, 'indeterminate'],
      [counts.skipped ?? 0, 'skipped'],
    ]
      .filter(([count]) => (count as number) > 0)
      .map(([count, word]) => `${count} ${word}`)
    parts.push(`${total} ${total === 1 ? 'test' : 'tests'}${outcomes.length ? `: ${outcomes.join(', ')}` : ''}`)
  }

  const lanes = run.lanes.length
  if (lanes > 0) {
    const crashed = run.lanes.filter((lane) => lane.status === 'crashed').length
    parts.push(`${lanes} ${lanes === 1 ? 'lane' : 'lanes'}${crashed ? `, ${crashed} crashed` : ''}`)
  }

  if (run.progress?.peakWorkerRssBytes != null) {
    parts.push(`peak worker RSS ${megabytes(run.progress.peakWorkerRssBytes)}`)
  }

  return `Finished — ${parts.join(' · ')}`
}

const finished = computed(() => props.run.finished)

/** The supervisor's own heartbeat line, one line however many lanes are running. */
function progressLine(progress: RunProgressState): string {
  let line = `${elapsed(progress.elapsedMs)} — ${progress.completed}/${progress.total} done, ${progress.inFlight} in flight`
  if (progress.longestRunningDisplayName && progress.longestRunningMs !== null) {
    line += `, longest running: ${progress.longestRunningDisplayName} (${Math.floor(progress.longestRunningMs / 1000)}s)`
  }
  if (progress.peakWorkerRssBytes !== null) {
    line += `, peak worker RSS ${megabytes(progress.peakWorkerRssBytes)}`
  }
  return line
}
</script>

<template>
  <section v-if="runs.hasTopology(run)" class="bm-topology" data-testid="supervisor-topology">
    <h3>Workers</h3>

    <div v-if="finished" class="bm-progress" data-testid="run-progress" data-state="finished">
      {{ finishedLine(run) }}
    </div>
    <div v-else-if="run.progress" class="bm-progress" data-testid="run-progress" :data-state="run.orphaned ? 'orphaned' : 'running'">
      {{ run.orphaned ? `Last heard from: ${progressLine(run.progress)}` : progressLine(run.progress) }}
    </div>

    <table v-if="run.lanes.length > 0" class="bm-lanes">
      <thead>
        <tr>
          <th>Lane</th>
          <th>Status</th>
          <th>Pid</th>
          <th>Pass</th>
          <th>Handed</th>
          <th v-if="!finished">Running now</th>
          <th>Outcomes</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="lane in run.lanes" :key="lane.lane" :data-status="lane.status" :data-lane="lane.lane">
          <td>lane {{ lane.lane }}</td>
          <td class="bm-lane-status">{{ lane.status }}</td>
          <td class="bm-lane-pid">{{ lane.processId ?? '—' }}</td>
          <td>{{ lane.passes }}</td>
          <td :title="lane.uids.join('\n')">{{ lane.uids.length }}</td>
          <td v-if="!finished" class="bm-lane-running">{{ runningNames(lane) || '—' }}</td>
          <td>{{ lane.outcomes ?? '—' }}</td>
        </tr>
      </tbody>
    </table>

    <div v-if="run.stalls.length > 0" class="bm-stalls" data-testid="stalls">
      <h4>Stalled</h4>
      <div v-for="(stall, i) in run.stalls" :key="i" class="bm-stall">
        <span class="bm-clock">{{ clock(stall.at) }}</span>
        <span class="bm-stall-name">{{ stall.displayName }}</span>
        <span class="bm-stall-detail">
          {{ Math.floor(stall.inFlightMs / 1000) }}s in flight{{ stall.lane !== null ? ` on lane ${stall.lane}` : '' }}
        </span>
      </div>
    </div>

    <div v-if="run.recycles.length > 0" class="bm-recycles" data-testid="recycles">
      <h4>Recycled</h4>
      <ul>
        <li v-for="(recycle, i) in run.recycles" :key="i">
          <span class="bm-clock">{{ clock(recycle.at) }}</span> {{ recycle.resource }}
        </li>
      </ul>
    </div>

    <div v-if="run.faults.length > 0" class="bm-faults" data-testid="worker-faults">
      <h4>Worker faults</h4>
      <div v-for="(fault, i) in run.faults" :key="i" class="bm-fault">
        <div class="bm-fault-head">
          <span class="bm-clock">{{ clock(fault.at) }}</span>
          <span v-if="fault.lane !== null" class="bm-fault-lane">lane {{ fault.lane }}</span>
          <span v-else class="bm-fault-lane">isolated process</span>
          <span v-if="fault.exitCode !== null" class="bm-fault-exit">exit code {{ fault.exitCode }}</span>
          <span v-else class="bm-fault-exit">still running</span>
        </div>
        <div class="bm-fault-text">{{ fault.fault }}</div>
        <pre v-if="fault.standardError" class="bm-fault-stderr">{{ fault.standardError }}</pre>
      </div>
    </div>
  </section>
</template>

<style scoped>
.bm-topology {
  margin: 0 0 16px;
  font-size: 13px;
}

.bm-topology h3 {
  margin: 0 0 6px;
  font-size: 14px;
}

.bm-topology h4 {
  margin: 10px 0 4px;
  font-size: 13px;
  color: var(--bm-menu-text);
}

.bm-lanes {
  border-collapse: collapse;
}

.bm-lanes th,
.bm-lanes td {
  text-align: left;
  padding: 2px 12px 2px 0;
}

.bm-lanes th {
  font-weight: 600;
  color: var(--bm-menu-text);
}

.bm-lanes tr[data-status='running'] .bm-lane-status {
  color: var(--bm-state-running);
}

.bm-lanes tr[data-status='finished'] .bm-lane-status {
  color: var(--bm-state-passed);
}

.bm-lanes tr[data-status='crashed'] .bm-lane-status {
  color: var(--bm-state-failed);
  font-weight: 600;
}

.bm-lane-running {
  font-style: italic;
}

.bm-lane-pid {
  font-variant-numeric: tabular-nums;
  color: var(--bm-menu-text);
}

.bm-progress {
  margin: 0 0 8px;
  color: var(--bm-menu-text);
  font-variant-numeric: tabular-nums;
}

.bm-stall {
  border-left: 3px solid var(--bm-state-running);
  padding: 4px 10px;
  margin-bottom: 6px;
}

.bm-stall-name {
  font-weight: 600;
  margin-right: 8px;
}

.bm-stall-detail {
  color: var(--bm-menu-text);
}

.bm-recycles ul {
  margin: 0;
  padding-left: 16px;
}

.bm-clock {
  color: var(--bm-menu-text);
  font-size: 12px;
  margin-right: 6px;
}

.bm-fault {
  border-left: 3px solid var(--bm-state-failed);
  background: var(--bm-state-failed-bg);
  padding: 6px 10px;
  margin-bottom: 8px;
}

.bm-fault-head {
  display: flex;
  gap: 10px;
  align-items: baseline;
}

.bm-fault-lane,
.bm-fault-exit {
  font-weight: 600;
  color: var(--bm-state-failed);
}

.bm-fault-text {
  margin-top: 2px;
}

.bm-fault-stderr {
  margin: 6px 0 0;
  font-size: 12px;
  white-space: pre-wrap;
  max-height: 200px;
  overflow: auto;
}
</style>
