import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import ResultsPage from '../ResultsPage.vue'
import type { BobcatResults } from '@/messages/results-file'

/** Rules, descriptions, named examples and text of several lines on the results page (bobcat#1007 to #1010). */
const scenario = (title: string, extra: object) => ({
  id: `Suggestions/${title}`, feature: 'Suggestions', title, succeeded: true, verdict: 'passed', durationMs: 1,
  counts: { rights: 1, wrongs: 0, errors: 0, succeeded: true }, steps: [], ...extra,
})

const results = {
  schemaVersion: '1.0',
  scenarios: [
    scenario('b', { rule: 'Words are matched', featureDescription: 'Avoids a duplicate.' }),
    scenario('a', { rule: 'Words are matched', description: 'Case is ignored.', examples: 'Titles' }),
    scenario('z', { steps: [{ stepId: 's', kind: 'Given', keyword: 'Given', text: 'the list:\nmilk\nbread', status: 'success' }] }),
  ],
} as unknown as BobcatResults

describe('ResultsPage', () => {
  it('groups a feature by rule, and says what each specification says about itself', () => {
    const wrapper = mount(ResultsPage, { props: { data: { files: [{ attachmentBase: null, results }] }, error: null } })

    expect(wrapper.get('[data-testid="feature-description"]').text()).toBe('Avoids a duplicate.')
    expect(wrapper.findAll('[data-testid="rule"]').map((x) => x.text())).toEqual(['Rule: Words are matched'])
    expect(wrapper.findAll('[data-testid="scenario"]').map((x) => x.attributes('id'))).toEqual(['Suggestions/z', 'Suggestions/a', 'Suggestions/b'])
    expect(wrapper.get('[data-testid="scenario-description"]').text()).toBe('Case is ignored.')
    expect(wrapper.get('[data-testid="scenario-examples"]').text()).toBe('Examples: Titles')
    expect(wrapper.get('[data-testid="line-sentence"]').text()).toBe('the list:')
    expect(wrapper.get('[data-testid="line-block"]').element.textContent).toBe('milk\nbread')
  })
})
