import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import SpecificationsView from '../SpecificationsView.vue'
import type { SpecificationsPayload } from '@/lib/specReview'
import { useEventModelStore } from '@/stores/event-model-store'
import { useRunnersStore } from '@/stores/runners-store'
import { useRunsStore } from '@/stores/runs-store'

/** bobcat#967: the Specifications tab, read from the build: grouped, searchable, and no verdicts or run buttons until results are asked for. */
const payload: SpecificationsPayload = {
  searched: ['/src/ShoppingCart.Specs'],
  suites: [
    {
      review: {
        version: 1, assembly: 'ShoppingCart.Specs', framework: 'xunit', projectDirectory: '/src/ShoppingCart.Specs',
        specs: [
          {
            id: 'AddItem/a fourth item is refused', feature: 'AddItem', scenario: 'a fourth item is refused', class: 'C', method: 'm',
            file: 'Carts/AddItem.cs', line: 46, sourceHash: 'h', slice: 'AddItem', pattern: 'Command', rule: 'A cart holds at most 3 items',
            pending: false, examples: [],
            steps: [
              { keyword: 'Given', kind: 'Given', origin: 'template', text: 'Cart #theCart has already recorded CartCreated, ItemAdded',
                grid: { columns: ['event', 'values'], rows: [['CartCreated', 'CartId: #theCart'], ['ItemAdded', 'Price: 10']] } },
              { keyword: 'Then', kind: 'Then', origin: 'template', text: 'refused with "The cart already holds 3 items"' },
            ],
          },
          {
            id: 'ClearCart/an empty cart is cleared', feature: 'ClearCart', scenario: 'an empty cart is cleared', class: 'C', method: 'n',
            file: 'Carts/ClearCart.cs', line: 9, sourceHash: 'h', slice: 'ClearCart', pending: true, examples: [], steps: [],
          },
        ],
      },
      snapshots: {},
    },
  ],
}

function stub(body: unknown, ok = true) {
  vi.stubGlobal('fetch', () => Promise.resolve({ ok, status: ok ? 200 : 500, json: () => Promise.resolve(body) } as Response))
}

let router: Router

async function render(query = '') {
  router = createRouter({
    history: createMemoryHistory(),
    routes: ['/specifications', '/runs/:runId/specs/:uid(.*)', '/event-model'].map((path) => ({ path, component: SpecificationsView })),
  })
  await router.push(`/specifications${query}`)
  return mount(SpecificationsView, { global: { plugins: [router], stubs: { teleport: true } } })
}

describe('SpecificationsView', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.unstubAllGlobals())

  it('groups the build\'s specs by slice and rule, with their grids and a tally, and nothing to run', async () => {
    stub(payload)
    const wrapper = await render()
    await flushPromises()

    expect(wrapper.findAll('[data-testid="review-slice"]').map((x) => x.attributes('data-slice'))).toEqual(['AddItem', 'ClearCart'])
    expect(wrapper.find('[data-testid="review-rule"]').text()).toContain('A cart holds at most 3 items')
    expect(wrapper.find('[data-testid="review-grid"]').findAll('tbody tr')).toHaveLength(2)
    expect(wrapper.find('[data-testid="specs-tally"]').text()).toContain('2 specification(s), 2 step(s): 2 read from source (100%)')
    expect(wrapper.find('[data-testid="specs-tally"]').text()).toContain('1 pending')
    expect(wrapper.text()).not.toMatch(/\bRun\b/)
  })

  it('narrows to what the search finds', async () => {
    stub(payload)
    const wrapper = await render()
    await flushPromises()

    await wrapper.find('[data-testid="specs-search"]').setValue('empty cart')
    expect(wrapper.findAll('[data-testid="review-spec"]').map((x) => x.attributes('data-spec'))).toEqual(['ClearCart/an empty cart is cleared'])
  })

  it('says where it looked when no spec project has a review', async () => {
    stub({ suites: [], searched: ['/code/nothing-here'] })
    const wrapper = await render()
    await flushPromises()

    expect(wrapper.find('[data-testid="specs-none"]').text()).toContain('/code/nothing-here')
  })

  it('says what went wrong when the console does not answer', async () => {
    stub({}, false)
    const wrapper = await render()
    await flushPromises()

    expect(wrapper.find('[data-testid="specs-error"]').text()).toContain('500')
  })

  it('opens as a link left it: searched, and at the specification the link names', async () => {
    stub(payload)
    const wrapper = await render('?q=cart&spec=ClearCart%2Fan%20empty%20cart%20is%20cleared')
    await flushPromises()
    expect((wrapper.find('[data-testid="specs-search"]').element as unknown as { value: string }).value).toBe('cart')
    expect(wrapper.find('[data-linked]').attributes('data-spec')).toBe('ClearCart/an empty cart is cleared')

    await wrapper.findAll('[data-testid="outline-spec"]')[0]!.trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query).toEqual({ q: 'cart', spec: 'AddItem/a fourth item is refused' })
  })

  describe('with results on', () => {
    const REFUSED = 'AddItem/a fourth item is refused'

    function ran(runId: string, repository: string, outcome: string, at: string) {
      const runs = useRunsStore()
      runs.handleRunStarted({ runId, suite: 'ShoppingCart.Specs', repository, branch: 'main', mode: 'xunit', startedAt: at, totalScenarios: 1 })
      runs.handleScenarioStarted({ runId, uid: REFUSED, feature: 'AddItem', scenario: 'a fourth item is refused', attempt: 1, at })
      runs.handleScenarioFinished({ runId, uid: REFUSED, outcome, attempts: 1, durationMs: 1, errorMessage: null, at })
    }

    beforeEach(() => {
      stub(payload)
      useEventModelStore().descriptor = { name: 'Cart', slices: [{ name: 'AddItem', specifications: [{ identity: REFUSED }] }] } as never
      ran('old', '/src', 'Failed', '2026-09-01T10:00:00Z')
      ran('new', '/src', 'CleanPass', '2026-09-01T11:00:00Z')
      ran('elsewhere', '/src-worktree', 'Failed', '2026-09-01T12:00:00Z')
    })

    it('shows how each specification last ran in this checkout, linked to it and to its slice', async () => {
      const wrapper = await render()
      await flushPromises()
      expect(wrapper.find('[data-testid="review-result"]').exists()).toBe(false)

      await wrapper.find('[data-testid="specs-results"]').setValue(true)
      await flushPromises()
      expect(router.currentRoute.value.query).toEqual({ results: '1' })
      expect(wrapper.find('[data-testid="review-result"]').text()).toContain('passed')
      expect(router.resolve(wrapper.find('[data-testid="review-result-link"]').attributes('href')!).params).toEqual({ runId: 'new', uid: REFUSED })
      expect(wrapper.findAll('[data-testid="review-not-run"]')).toHaveLength(1)
      expect(wrapper.find('[data-testid="specs-standing"]').text()).toContain('1 passed, 1 not run')
      expect(router.resolve(wrapper.find('[data-testid="review-model-link"]').attributes('href')!).query).toEqual({ focus: 'slice:AddItem', spec: REFUSED, run: 'new' })
    })

    it('offers to run what can run once a runner of the suite is attached, and says how to attach one before', async () => {
      const wrapper = await render('?results=1')
      await flushPromises()
      expect(wrapper.find('[data-testid="run-button"]').exists()).toBe(false)
      expect(wrapper.find('[data-testid="specs-standing"]').text()).toContain('bobcat resident')

      useRunnersStore().runners = [{ runnerId: 'r1', suite: 'ShoppingCart.Specs', repository: '/src', modes: ['cold'], commands: [], connected: true } as never]
      await flushPromises()
      // The slice and its one specification; the pending one has nothing to run.
      expect(wrapper.findAll('[data-testid="run-button"]').map((b) => b.text())).toEqual(['▶ Run 1 · cold', '▶ Run · cold'])
    })
  })
})
