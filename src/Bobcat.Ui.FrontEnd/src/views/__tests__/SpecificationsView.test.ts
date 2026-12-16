import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import SpecificationsView from '../SpecificationsView.vue'
import type { SpecificationsPayload } from '@/lib/specReview'

/** bobcat#967: the Specifications tab, read from the build: grouped, searchable, no verdicts and no run buttons. */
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

describe('SpecificationsView', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('groups the build\'s specs by slice and rule, with their grids and a tally, and nothing to run', async () => {
    stub(payload)
    const wrapper = mount(SpecificationsView)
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
    const wrapper = mount(SpecificationsView)
    await flushPromises()

    await wrapper.find('[data-testid="specs-search"]').setValue('empty cart')
    expect(wrapper.findAll('[data-testid="review-spec"]').map((x) => x.attributes('data-spec'))).toEqual(['ClearCart/an empty cart is cleared'])
  })

  it('says where it looked when no spec project has a review', async () => {
    stub({ suites: [], searched: ['/code/nothing-here'] })
    const wrapper = mount(SpecificationsView)
    await flushPromises()

    expect(wrapper.find('[data-testid="specs-none"]').text()).toContain('/code/nothing-here')
  })

  it('says what went wrong when the console does not answer', async () => {
    stub({}, false)
    const wrapper = mount(SpecificationsView)
    await flushPromises()

    expect(wrapper.find('[data-testid="specs-error"]').text()).toContain('500')
  })
})
