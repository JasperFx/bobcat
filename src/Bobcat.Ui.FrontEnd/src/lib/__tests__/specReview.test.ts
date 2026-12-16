import { describe, expect, it } from 'vitest'
import {
  allSpecs,
  grouped,
  matching,
  reviewed,
  segmentsOf,
  sourceLinkOf,
  specsForSlice,
  tally,
  type SpecReviewSpec,
  type SpecificationSuite,
} from '../specReview'

/** bobcat#967: the review read from the build, as the Specifications tab and the slice drawer use it. */
function spec(partial: Partial<SpecReviewSpec>): SpecReviewSpec {
  return {
    id: 'AddItem/a fourth item is refused', feature: 'AddItem', scenario: 'a fourth item is refused', class: 'C', method: 'm',
    file: 'Carts/AddItem.cs', line: 46, sourceHash: 'abc', slice: 'AddItem', chapter: null, domain: null,
    pattern: 'Command', rule: null, pending: false, examples: [], steps: [], ...partial,
  }
}

function suite(specs: SpecReviewSpec[], snapshots: SpecificationSuite['snapshots'] = {}): SpecificationSuite {
  return {
    review: { version: 1, assembly: 'ShoppingCart.Specs', framework: 'xunit', projectDirectory: '/src/ShoppingCart.Specs', specs },
    builtAt: '2026-12-16T10:00:00Z', assemblyPath: '/src/x.dll', snapshots,
  }
}

describe('segmentsOf', () => {
  it('sets a step\'s values apart, and marks only the expression shown as written', () => {
    const text = 'Invoice INV-1 is due on DateOnly.Today().AddDays(5)'
    const segments = segmentsOf({
      keyword: 'Given', kind: 'Given', origin: 'template', text,
      values: [[8, 5], [24, text.length - 24]],
      unreadable: ['DateOnly.Today().AddDays(5)'],
    })

    expect(segments.map((s) => [s.text, s.value, s.unreadable])).toEqual([
      ['Invoice ', false, false],
      ['INV-1', true, false],
      [' is due on ', false, false],
      ['DateOnly.Today().AddDays(5)', true, true],
    ])
  })

  it('ignores a span that does not fit the text', () => {
    expect(segmentsOf({ keyword: '', kind: '', origin: 'step', text: 'abc', values: [[2, 9]] })).toEqual([
      { text: 'abc', value: false, unreadable: false },
    ])
  })
})

describe('grouped', () => {
  it('reads by chapter, slice and rule, a spec with no rule first, then in file order', () => {
    const specs = [
      spec({ id: 'a', scenario: 'later', line: 90, rule: 'A cart holds at most 3 items' }),
      spec({ id: 'b', scenario: 'first', line: 20 }),
      spec({ id: 'c', scenario: 'elsewhere', slice: null, feature: 'Inventories', chapter: 'Stock' }),
    ]
    const groups = grouped(allSpecs({ suites: [suite(specs)], searched: [] }))

    expect(groups.map((g) => g.chapter)).toEqual(['Stock', null])
    expect(groups[1]!.slices[0]!.name).toBe('AddItem')
    expect(groups[1]!.slices[0]!.rules.map((r) => r.rule)).toEqual([null, 'A cart holds at most 3 items'])
    expect(groups[0]!.slices[0]!.name).toBe('Inventories')
  })
})

describe('reviewed', () => {
  const unreadable = spec({ steps: [{ keyword: 'Given', kind: 'Given', origin: 'template', text: 'x', unreadable: ['x'] }] })
  const run = { id: unreadable.id, sourceHash: 'abc', at: '2026-12-16T09:00:00Z', outcome: 'passed', steps: [] }

  it('shows the last run only when a step could not be read, current while the source is unchanged', () => {
    expect(reviewed(suite([unreadable], { [unreadable.id]: run }), unreadable)).toMatchObject({ lastRunCurrent: true })
    expect(reviewed(suite([unreadable], { [unreadable.id]: { ...run, sourceHash: 'edited' } }), unreadable)).toMatchObject({ lastRunCurrent: false })

    const readable = spec({ steps: [{ keyword: 'Given', kind: 'Given', origin: 'template', text: 'x' }] })
    expect(reviewed(suite([readable], { [readable.id]: run }), readable).lastRun).toBeNull()
  })
})

describe('the rest', () => {
  const specs = allSpecs({ suites: [suite([spec({ id: 'x', slice: 'AddItem' }), spec({ id: 'y', slice: 'ClearCart', rule: 'Only an open cart' })])], searched: [] })

  it('finds a spec by its rule, title or a step', () => {
    expect(matching(specs, 'open CART').map((x) => x.spec.id)).toEqual(['y'])
    expect(matching(specs, '  ').length).toBe(2)
  })

  it('gives a slice the specs bound to it by name or listed on it by identity', () => {
    expect(specsForSlice(specs, 'AddItem').map((x) => x.spec.id)).toEqual(['x'])
    expect(specsForSlice(specs, 'Other', ['y']).map((x) => x.spec.id)).toEqual(['y'])
  })

  it('counts steps shown as written', () => {
    const counted = tally(allSpecs({ suites: [suite([spec({ pending: true, steps: [{ keyword: 'When', kind: 'When', origin: 'inferred', text: 'z', unreadable: ['z'] }] })])], searched: [] }))
    expect(counted).toEqual({ specifications: 1, pending: 1, steps: 1, unreadableSteps: 1 })
  })

  it('links a spec into the editor at its line', () => {
    expect(sourceLinkOf(specs[0]!)).toBe('vscode://file//src/ShoppingCart.Specs/Carts/AddItem.cs:46')
  })
})
