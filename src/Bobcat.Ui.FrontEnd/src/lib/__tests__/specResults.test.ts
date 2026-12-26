import { describe, expect, it } from 'vitest'
import { describeResults, latestResults, sameCheckout } from '../specResults'
import type { SpecificationSuite } from '../specReview'
import type { RunState } from '@/stores/runs-store'

const suite = {
  builtAt: '2026-09-01T10:30:00Z', snapshots: {},
  review: { version: 1, assembly: 'S', framework: 'xunit', projectDirectory: '/code/s/src/S', specs: [] },
} as SpecificationSuite

const run = (runId: string, startedAt: string, scenarios: object[]) =>
  ({
    runId, suite: 'S', repository: '/code/s', startedAt, finishedAt: null,
    scenarios: Object.fromEntries(scenarios.map((s) => [(s as { uid: string }).uid, s])),
  }) as unknown as RunState

describe('latestResults', () => {
  it('takes the newest run that has the specification, and says when that run was of an older build', () => {
    const results = latestResults(suite, [
      run('new', '2026-09-01T11:00:00Z', [{ uid: 'F/a', status: 'passed' }]),
      run('old', '2026-09-01T10:00:00Z', [{ uid: 'F/a', status: 'failed' }, { uid: 'F/b', status: 'failed' }]),
    ])
    expect(results.get('F/a')).toMatchObject({ runId: 'new', status: 'passed', beforeBuild: false })
    expect(results.get('F/b')).toMatchObject({ runId: 'old', status: 'failed', beforeBuild: true })
    expect(describeResults([results.get('F/a'), results.get('F/b'), undefined])).toBe('1 failed, 1 passed, 1 not run')
  })

  it('reads a theory as its worst row, and opens that row', () => {
    const rows = [1, 2, 3].map((n) => ({ uid: `F/t (n: ${n})`, parentSpecId: 'F/t', status: n === 2 ? 'failed' : 'passed' }))
    expect(latestResults(suite, [run('r', '2026-09-01T11:00:00Z', rows)]).get('F/t')).toMatchObject({ status: 'failed', uid: 'F/t (n: 2)' })
  })
})

it('a worktree beside a checkout is not that checkout', () => {
  expect(sameCheckout('/code/s', '/code/s/src/S')).toBe(true)
  expect(sameCheckout('/code/s-wt', '/code/s/src/S')).toBe(false)
})
