import { beforeEach, describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { useRunsStore } from '@/stores/runs-store'
import SupervisorTopology from '../SupervisorTopology.vue'
import LaneStrip from '../LaneStrip.vue'

/**
 * Issue #84 — the two topology views render what the store folded: lanes with what they are
 * on, the recycle timeline, and worker faults with exit code and last standard error. Fed
 * through the store, as the real views are, rather than through hand-built props.
 */
const RUN = '9a1f1a1e-0000-0000-0000-000000000086'

function seed() {
  const store = useRunsStore()
  store.handleRunStarted({
    runId: RUN,
    suite: 'Supervised Suite',
    repository: '/repo',
    branch: 'main',
    mode: 'supervised',
    startedAt: '2026-08-21T10:00:00Z',
    totalScenarios: 2,
  })
  store.handleLaneStarted({ runId: RUN, lane: 0, uids: ['Orders/places an order'], at: '2026-08-21T10:00:01Z' })
  store.handleLaneStarted({ runId: RUN, lane: 1, uids: ['Payments/charges'], at: '2026-08-21T10:00:01Z' })
  store.handleScenarioStarted({
    runId: RUN,
    uid: 'Orders/places an order',
    feature: 'Orders',
    scenario: 'places an order',
    attempt: 1,
    at: '2026-08-21T10:00:02Z',
  })
  store.handleLaneFinished({ runId: RUN, lane: 1, outcomes: 0, crashed: true, at: '2026-08-21T10:00:03Z' })
  store.handleWorkerFaulted({
    runId: RUN,
    lane: 1,
    fault: 'the worker exited with code 139',
    exitCode: 139,
    standardError: 'Segmentation fault (core dumped)',
    at: '2026-08-21T10:00:03Z',
  })
  store.handleResourceRecycled({ runId: RUN, resource: 'rabbit', at: '2026-08-21T10:00:04Z' })
  return store.runById(RUN)!
}

describe('SupervisorTopology', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('renders the progress heartbeat, per-lane pids, and stalled tests', () => {
    // The observability cluster (issues #145/#146/#148/#149) reaching the eyeball.
    const store = useRunsStore()
    const run = seed()

    store.handleWorkerStarted({ runId: RUN, lane: 0, purpose: 'Lane', processId: 4321, at: '2026-08-21T10:00:01Z' })
    store.handleTestStalled({
      runId: RUN,
      uid: 'Orders/places an order',
      displayName: 'Orders: places an order',
      inFlightMs: 94_000,
      lane: 0,
      processId: 4321,
      at: '2026-08-21T10:01:36Z',
    })
    store.handleRunProgress({
      runId: RUN,
      elapsedMs: 252_000,
      completed: 143,
      total: 275,
      inFlight: 1,
      longestRunningUid: 'Orders/places an order',
      longestRunningDisplayName: 'Orders: places an order',
      longestRunningMs: 94_000,
      peakWorkerRssBytes: 9334 * 1024 * 1024,
      at: '2026-08-21T10:04:12Z',
    })

    const wrapper = mount(SupervisorTopology, { props: { run } })

    const progress = wrapper.find('[data-testid="run-progress"]')
    expect(progress.text()).toBe(
      '4m12s — 143/275 done, 1 in flight, longest running: Orders: places an order (94s), peak worker RSS 9334 MB',
    )

    expect(wrapper.find('tr[data-lane="0"] .bm-lane-pid').text()).toBe('4321')
    expect(wrapper.find('tr[data-lane="1"] .bm-lane-pid').text()).toBe('—')

    const stalls = wrapper.find('[data-testid="stalls"]')
    expect(stalls.text()).toContain('Orders: places an order')
    expect(stalls.text()).toContain('94s in flight on lane 0')
  })

  it('says how the workers ended once the run has finished, from its final counts (bobcat#918)', () => {
    const store = useRunsStore()
    const run = seed()
    store.handleRunProgress({
      runId: RUN,
      elapsedMs: 52_000,
      completed: 369,
      total: 399,
      inFlight: 1,
      longestRunningUid: 'Orders/places an order',
      longestRunningDisplayName: 'Orders: places an order',
      longestRunningMs: 0,
      peakWorkerRssBytes: 512 * 1024 * 1024,
      at: '2026-08-21T10:00:52Z',
    })
    store.handleLaneFinished({ runId: RUN, lane: 0, outcomes: 397, crashed: false, at: '2026-08-21T10:00:53Z' })
    store.handleRunFinished({
      runId: RUN,
      exitCode: 1,
      passed: 397,
      failed: 2,
      passedOnRetry: 0,
      indeterminate: 0,
      skipped: null,
      finishedAt: '2026-08-21T10:00:53.600Z',
    } as Parameters<typeof store.handleRunFinished>[0])

    const wrapper = mount(SupervisorTopology, { props: { run } })

    const progress = wrapper.find('[data-testid="run-progress"]')
    expect(progress.attributes('data-state')).toBe('finished')
    expect(progress.text()).toBe(
      'Finished — took 53.6s · 399 tests: 397 passed, 2 failed · 2 lanes, 1 crashed · peak worker RSS 512 MB',
    )
    expect(progress.text()).not.toContain('in flight')
    expect(progress.text()).not.toContain('longest running')

    // The lane table stays, without the column that only means something while the run runs
    expect(wrapper.findAll('thead th').map((th) => th.text())).not.toContain('Running now')
    expect(wrapper.find('.bm-lane-running').exists()).toBe(false)
    expect(wrapper.find('tr[data-lane="0"]').text()).toContain('397')
  })

  it('keeps an orphaned run\'s last sample, said as what was last heard', () => {
    const store = useRunsStore()
    const run = seed()
    store.handleRunProgress({
      runId: RUN,
      elapsedMs: 12_000,
      completed: 1,
      total: 2,
      inFlight: 1,
      longestRunningUid: null,
      longestRunningDisplayName: null,
      longestRunningMs: null,
      peakWorkerRssBytes: null,
      at: '2026-08-21T10:00:12Z',
    } as Parameters<typeof store.handleRunProgress>[0])
    run.orphaned = true

    const wrapper = mount(SupervisorTopology, { props: { run } })
    const progress = wrapper.find('[data-testid="run-progress"]')
    expect(progress.attributes('data-state')).toBe('orphaned')
    expect(progress.text()).toBe('Last heard from: 12s — 1/2 done, 1 in flight')
  })

  it('renders nothing for a run with no topology', () => {
    const store = useRunsStore()
    store.handleRunStarted({
      runId: RUN,
      suite: 'In-process',
      repository: '/repo',
      branch: null,
      mode: 'in-process',
      startedAt: '2026-08-21T10:00:00Z',
      totalScenarios: 1,
    })

    const wrapper = mount(SupervisorTopology, { props: { run: store.runById(RUN)! } })
    expect(wrapper.find('[data-testid="supervisor-topology"]').exists()).toBe(false)
  })

  it('renders every lane with its status and current scenario, the recycle, and the fault with exit code and stderr', () => {
    const run = seed()
    const wrapper = mount(SupervisorTopology, { props: { run } })

    const rows = wrapper.findAll('tbody tr')
    expect(rows).toHaveLength(2)
    expect(rows[0]!.attributes('data-status')).toBe('running')
    expect(rows[0]!.text()).toContain('places an order')
    expect(rows[1]!.attributes('data-status')).toBe('crashed')

    expect(wrapper.find('[data-testid="recycles"]').text()).toContain('rabbit')

    const faults = wrapper.find('[data-testid="worker-faults"]')
    expect(faults.text()).toContain('lane 1')
    expect(faults.text()).toContain('exit code 139')
    expect(faults.text()).toContain('the worker exited with code 139')
    expect(faults.find('pre').text()).toBe('Segmentation fault (core dumped)')
  })
})

describe('LaneStrip', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('shows a chip per lane naming what it is on, plus recycle and fault counts', () => {
    const run = seed()
    const wrapper = mount(LaneStrip, { props: { run } })

    const chips = wrapper.findAll('.bm-lane-chip')
    expect(chips).toHaveLength(2)
    expect(chips[0]!.attributes('data-status')).toBe('running')
    expect(chips[0]!.text()).toContain('places an order')
    expect(chips[1]!.attributes('data-status')).toBe('crashed')
    expect(chips[1]!.text()).toContain('crashed')

    expect(wrapper.find('[data-testid="recycle-count"]').text()).toBe('1 recycle')
    expect(wrapper.find('[data-testid="fault-count"]').text()).toBe('1 worker fault')
  })

  it('marks a lane on its second pass', () => {
    const run = seed()
    useRunsStore().handleLaneStarted({
      runId: RUN,
      lane: 0,
      uids: ['Orders/places an order'],
      at: '2026-08-21T10:00:10Z',
    })

    const wrapper = mount(LaneStrip, { props: { run } })
    expect(wrapper.find('[data-lane="0"] .bm-lane-pass').text()).toBe('×2')
  })
})
