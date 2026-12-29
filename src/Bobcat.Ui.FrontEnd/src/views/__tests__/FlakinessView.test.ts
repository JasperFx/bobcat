import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import FlakinessView from '../FlakinessView.vue'
import type { FlakinessLine } from '@/lib/flakiness'

/** bobcat#1029: a test's retries beside its newest soak, and a soaked test nobody retried. */
const lines: FlakinessLine[] = [
  {
    uid: 'Alpha/one',
    displayName: 'Alpha/one',
    suite: 'Bank.Tests',
    retriedRuns: 2,
    failedAfterRetry: 1,
    lastRetryReason: 'TimeoutException',
    runs: ['r1', 'r2'],
    latestSoak: {
      soakId: 's1',
      startedAt: new Date().toISOString(),
      commit: 'abc123',
      test: {
        key: 'Ns.Alpha.one', displayName: 'Ns.Alpha.one', identity: 'Alpha/one', mode: 'serial', workers: 1, runs: 100, failed: 3,
        rangeLow: 0.0103, rangeHigh: 0.0845,
        causes: [{ type: 'System.TimeoutException', shape: 'timed out after {n}s', count: 3 }],
        captures: [{ repetition: 4, source: 'suite', path: 'ledger.captures/s1/one/0004-suite' }],
      },
    },
  },
  {
    uid: 'Gamma/three', displayName: 'three', suite: null, retriedRuns: 0, failedAfterRetry: 0, lastRetryReason: null, runs: [],
    latestSoak: {
      soakId: 's2', startedAt: new Date().toISOString(), commit: null,
      test: { key: 'three', displayName: 'three', identity: 'Gamma/three', mode: 'parallel', workers: 4, runs: 50, failed: 0, rangeLow: 0, rangeHigh: 0.0713, causes: [] },
    },
  },
  { uid: 'Beta/two', displayName: 'Beta/two', suite: 'Bank.Tests', retriedRuns: 1, failedAfterRetry: 0, lastRetryReason: null, runs: ['r1'], latestSoak: null },
]

function stub(body: unknown, ok = true) {
  vi.stubGlobal('fetch', () => Promise.resolve({ ok, status: ok ? 200 : 500, json: () => Promise.resolve(body) } as Response))
}

describe('FlakinessView', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('puts each test\'s newest soak beside its retries, with its causes and captures', async () => {
    stub(lines)
    const wrapper = mount(FlakinessView)
    await flushPromises()

    const rows = wrapper.findAll('[data-testid="flakiness-line"]')
    expect(rows).toHaveLength(3)

    expect(rows[0]!.find('[data-testid="flakiness-retries"]').text()).toContain('retried in 2 run(s), failed anyway in 1')
    const soak = rows[0]!.find('[data-testid="flakiness-soak"]').text()
    expect(soak).toContain('3 of 100 runs failed (3%, 95% range 1% to 8.5%)')
    expect(soak).toContain('serial in one process')
    expect(soak).toContain('at abc123')
    expect(soak).toContain('×3 System.TimeoutException: timed out after {n}s')
    expect(rows[0]!.find('[data-testid="flakiness-captures"]').text()).toContain('repetition 4 (suite): ledger.captures/s1/one/0004-suite')

    expect(rows[1]!.find('[data-testid="flakiness-retries"]').text()).toBe('never retried')
    expect(rows[1]!.find('[data-testid="flakiness-soak"]').text()).toContain('parallel on 4 workers')
    expect(rows[2]!.find('[data-testid="flakiness-soak"]').text()).toBe('not soaked')
  })

  it('says how to start when there is nothing to show', async () => {
    stub([])
    const wrapper = mount(FlakinessView)
    await flushPromises()

    expect(wrapper.find('[data-testid="flakiness-empty"]').text()).toContain('bobcat soak --failed')
  })

  it('says what went wrong when the console does not answer', async () => {
    stub({}, false)
    const wrapper = mount(FlakinessView)
    await flushPromises()

    expect(wrapper.find('[data-testid="flakiness-error"]').text()).toBe('GET /api/flakiness answered 500')
  })
})
