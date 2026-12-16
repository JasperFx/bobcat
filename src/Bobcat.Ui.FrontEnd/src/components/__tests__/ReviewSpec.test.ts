import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import ReviewSpec from '../ReviewSpec.vue'
import { reviewed, type SpecReviewSpec, type SpecificationSuite } from '@/lib/specReview'

/** bobcat#967: one specification read from the build, with nothing run. */
const unreadable: SpecReviewSpec = {
  id: 'Currying/currying', feature: 'Currying', scenario: 'currying', class: 'C', method: 'currying',
  file: 'Specs/SentenceVariationSpecs.cs', line: 74, sourceHash: 'abc', pending: false, examples: ['(amount: 100, tier: Gold)'],
  steps: [
    { keyword: 'Given', kind: 'Given', origin: 'step', text: 'Invoice INV-1 is due on DateTime.Today', values: [[8, 5], [24, 14]], unreadable: ['DateTime.Today'] },
    { keyword: 'Then', kind: 'Then', origin: 'step', text: 'Invoice INV-1 should be open', values: [[8, 5]] },
  ],
}

function suite(sourceHash: string): SpecificationSuite {
  return {
    review: { version: 1, assembly: 'Samples', framework: 'xunit', projectDirectory: '/src/Samples', specs: [unreadable] },
    snapshots: {
      [unreadable.id]: {
        id: unreadable.id, sourceHash, at: '2026-12-16T09:00:00Z', outcome: 'passed',
        steps: [{ keyword: 'Given', kind: 'Given', origin: 'recorded', text: 'Invoice INV-1 is due on 2026-12-21' }],
      },
    },
  }
}

describe('ReviewSpec', () => {
  it('reads a spec: its steps with values, an expression shown as written, its examples and an editor link', () => {
    const wrapper = mount(ReviewSpec, { props: { item: reviewed(suite('abc'), unreadable) } })

    const steps = wrapper.findAll('[data-testid="review-step"]')
    expect(steps[0]!.find('[data-testid="review-keyword"]').text()).toBe('Given')
    expect(steps[0]!.find('em.bm-value').text()).toBe('INV-1')
    expect(steps[0]!.find('[data-testid="review-unreadable"]').text()).toBe('DateTime.Today')
    expect(wrapper.find('[data-testid="review-examples"]').text()).toContain('(amount: 100, tier: Gold)')
    expect(wrapper.find('[data-testid="review-source"]').attributes('href')).toBe('vscode://file//src/Samples/Specs/SentenceVariationSpecs.cs:74')
  })

  it('shows the last run under it, current while the source is unchanged and stale once edited', () => {
    const current = mount(ReviewSpec, { props: { item: reviewed(suite('abc'), unreadable) } })
    expect(current.find('[data-testid="review-last-run"]').text()).toContain('2026-12-21')
    expect(current.find('[data-testid="review-stale"]').exists()).toBe(false)

    const stale = mount(ReviewSpec, { props: { item: reviewed(suite('edited'), unreadable) } })
    expect(stale.find('[data-testid="review-stale"]').text()).toContain('Stale')
  })

  it('marks a pending spec as pending', () => {
    const pending = { ...unreadable, pending: true, steps: [] }
    const wrapper = mount(ReviewSpec, { props: { item: reviewed(suite('abc'), pending) } })
    expect(wrapper.find('[data-testid="review-pending"]').text()).toBe('pending')
    expect(wrapper.text()).toContain('no steps written yet')
  })
})
