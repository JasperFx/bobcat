import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { useRunsStore } from '@/stores/runs-store'
import { resetRunners } from '@/composables/useRunners'
import DashboardView from '../DashboardView.vue'

/**
 * bobcat#915 — a push gate of many suites showed as that many unrelated rows. The runs it publishes
 * share a tag prefix ({RunTagPrefix}/{project}.{framework}), and the board now gathers them into one row.
 */
const routerLinkStub = { template: '<a><slot /></a>', props: ['to'] }
const stubs = { RouterLink: routerLinkStub, teleport: true, ElSelect: true, ElOption: true, ElDropdown: true, ElDropdownMenu: true, ElDropdownItem: true }

type Store = ReturnType<typeof useRunsStore>

function unit(store: Store, runId: string, suite: string, tag: string | null, startedAt: string, outcome: 'passed' | 'failed' | 'live') {
  store.handleRunStarted({ runId, suite, repository: '/repo', branch: 'main', mode: 'supervised', startedAt, totalScenarios: 2, tag })
  if (outcome === 'live') return
  store.handleRunFinished({
    runId, exitCode: outcome === 'failed' ? 1 : 0, passed: 1, failed: outcome === 'failed' ? 1 : 0, passedOnRetry: 0, indeterminate: 0,
    finishedAt: new Date(Date.parse(startedAt) + 120_000).toISOString(),
  })
}

describe('DashboardView: a gate is one row (bobcat#915)', () => {
  let store: Store

  beforeEach(() => {
    setActivePinia(createPinia())
    useRunsStore().markBoardLoaded()
    store = useRunsStore()
    resetRunners()
    localStorage.clear()
    vi.useFakeTimers()
    vi.setSystemTime(Date.parse('2026-09-01T12:00:00Z'))
    vi.stubGlobal('fetch', (url: string) =>
      Promise.resolve({ ok: url === '/api/runners', json: () => Promise.resolve([]) } as Response),
    )
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    resetRunners()
  })

  it('gathers the units under their prefix, says how far the gate is, and opens to the unit runs', async () => {
    unit(store, 'u1', 'Bobcat.Tests', 'push-9/Bobcat.Tests.net10.0', '2026-09-01T11:50:00Z', 'passed')
    unit(store, 'u2', 'Bobcat.Supervisor.Tests', 'push-9/Bobcat.Supervisor.Tests.net10.0', '2026-09-01T11:50:02Z', 'failed')
    unit(store, 'u3', 'Bobcat.Ui.Tests', 'push-9/Bobcat.Ui.Tests.net10.0', '2026-09-01T11:51:00Z', 'live')
    // Not a gate unit: stays a suite row of its own.
    unit(store, 'p1', 'Plain.Tests', null, '2026-09-01T11:40:00Z', 'passed')

    const page = mount(DashboardView, { global: { stubs } })
    await flushPromises()

    const gates = page.findAll('[data-testid="gate-row"]')
    expect(gates).toHaveLength(1)
    expect(page.find('[data-testid="gate-name"]').text()).toBe('push-9')
    expect(page.find('[data-testid="gate-progress"]').text()).toBe('2 of 3 units done · 1 failed')
    expect(page.find('[data-testid="gate-verdict"]').text()).toBe('failed')
    // First start to now, while a unit still runs.
    expect(page.find('[data-testid="gate-elapsed"]').text()).toBe('10m00s')

    // The units left the suite rows; the plain run did not.
    expect(page.findAll('[data-testid="suite-name"]').map((s) => s.text())).toEqual(['Plain.Tests'])

    expect(page.find('[data-testid="gate-units"]').exists()).toBe(false)
    await page.find('[data-testid="gate-toggle"]').trigger('click')
    await flushPromises()
    expect(page.findAll('[data-testid="gate-unit-name"]').map((u) => u.text())).toEqual([
      'Bobcat.Supervisor.Tests.net10.0',
      'Bobcat.Tests.net10.0',
      'Bobcat.Ui.Tests.net10.0',
    ])
  })

  it('leaves a board with no gate units exactly as it was', async () => {
    unit(store, 'p1', 'Plain.Tests', 'TICKET-42', '2026-09-01T11:40:00Z', 'passed')
    unit(store, 'p2', 'Node.Tests', 'plan/node-a', '2026-09-01T11:41:00Z', 'passed')
    const page = mount(DashboardView, { global: { stubs } })
    await flushPromises()
    expect(page.findAll('[data-testid="gate-row"]')).toHaveLength(0)
    expect(page.findAll('[data-testid="suite-row"]')).toHaveLength(2)
  })
})
