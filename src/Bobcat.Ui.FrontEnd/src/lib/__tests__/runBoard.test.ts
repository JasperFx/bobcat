import { afterEach, describe, expect, it } from 'vitest'
import {
  describeRetention,
  groupBySuite,
  loadExpandedSuites,
  saveExpandedSuites,
  suiteKey,
  verdictToneOf,
  ranNothing,
  nothingRanText,
  folderNameOf,
  type GroupableRun,
  type GroupableRunner, partialRunOf, verdictTextOf
} from '../runBoard'

/**
 * bobcat#786 — the board is grouped by suite identity (repository + suite), live suites first and
 * then by most recent run. The observed case: six identical cards of one busy suite pushed every
 * other suite off the page, told apart only by their durations.
 */
type Run = GroupableRun & { live?: boolean }

const run = (runId: string, suite: string, repository: string, startedAt: string, live = false): Run => ({
  runId, suite, repository, startedAt, live,
})
const runner = (runnerId: string, suite: string, repository: string, repositorySlug: string | null = null): GroupableRunner => ({
  runnerId, suite, repository, repositorySlug,
})

const slugs: Record<string, string | null> = {
  '/code/bobcat': 'JasperFx/bobcat',
  '/code/bobcat-wt': 'JasperFx/bobcat',
  '/code/stoat': 'JasperFx/stoat',
  '/tmp/scratch': null,
}
const repositoryOf = (r: Run) => slugs[r.repository]
const isLive = (r: Run) => r.live === true

function group(runs: Run[], runners: GroupableRunner[] | null = null) {
  return groupBySuite(runs, runners, repositoryOf, isLive)
}

describe('groupBySuite', () => {
  it('puts two worktrees of one repository under one suite, and keeps the branch to the run', () => {
    const groups = group([
      run('a', 'Bobcat.Tests', '/code/bobcat', '2026-10-26T10:00:00Z'),
      run('b', 'Bobcat.Tests', '/code/bobcat-wt', '2026-10-26T11:00:00Z'),
    ])
    expect(groups).toHaveLength(1)
    expect(groups[0]!.repository).toBe('JasperFx/bobcat')
    expect(groups[0]!.runs.map((r) => r.runId)).toEqual(['b', 'a'])
    expect(groups[0]!.latest?.runId).toBe('b')
  })

  it('tells the same suite name in two repositories apart, and a run nothing resolved keeps its path', () => {
    const groups = group([
      run('a', 'Specs', '/code/bobcat', '2026-10-26T10:00:00Z'),
      run('b', 'Specs', '/code/stoat', '2026-10-26T10:00:00Z'),
      run('c', 'Specs', '/tmp/scratch', '2026-10-26T10:00:00Z'),
    ])
    expect(groups.map((g) => g.repository).sort()).toEqual(['/tmp/scratch', 'JasperFx/bobcat', 'JasperFx/stoat'])
    expect(groups.find((g) => g.repository === '/tmp/scratch')!.key).toBe(suiteKey('/tmp/scratch', 'Specs'))
  })

  it('sorts live suites first, then the rest by their most recent run', () => {
    const groups = group([
      run('old-live', 'Slow.Gate', '/code/bobcat', '2026-10-26T08:00:00Z', true),
      run('newest', 'Quick.Tests', '/code/bobcat', '2026-10-26T12:00:00Z'),
      run('middle', 'Other.Tests', '/code/stoat', '2026-10-26T11:00:00Z'),
      run('older', 'Quick.Tests', '/code/bobcat', '2026-10-26T09:00:00Z'),
    ])
    expect(groups.map((g) => g.suite)).toEqual(['Slow.Gate', 'Quick.Tests', 'Other.Tests'])
    expect(groups[0]!.live.map((r) => r.runId)).toEqual(['old-live'])
    expect(groups[1]!.runs.map((r) => r.runId)).toEqual(['newest', 'older'])
  })

  it('makes a row for a runner whose suite has not run yet, after the suites that have', () => {
    const groups = group(
      [run('a', 'Bobcat.Tests', '/code/bobcat', '2026-10-26T10:00:00Z')],
      [runner('r1', 'Bank.Specs', '/code/bank', 'JasperFx/bank'), runner('r2', 'Bobcat.Tests', '/code/bobcat-wt', 'JasperFx/bobcat')],
    )
    expect(groups.map((g) => g.suite)).toEqual(['Bobcat.Tests', 'Bank.Specs'])
    expect(groups[0]!.runner?.runnerId).toBe('r2')
    expect(groups[1]!.runs).toEqual([])
    expect(groups[1]!.latest).toBeUndefined()
    expect(groups[1]!.runner?.runnerId).toBe('r1')
  })

  it('attaches a runner by its slug, or by its path when it has none', () => {
    const groups = group(
      [run('a', 'Scratch', '/tmp/scratch', '2026-10-26T10:00:00Z')],
      [runner('r1', 'Scratch', '/tmp/scratch/')],
    )
    expect(groups).toHaveLength(1)
    expect(groups[0]!.runner?.runnerId).toBe('r1')
  })

  it('ignores a runner that registered no suite', () => {
    const groups = group([], [{ runnerId: 'r', suite: null, repository: '/x', repositorySlug: null }])
    expect(groups).toEqual([])
  })
})

describe('verdictToneOf', () => {
  const finished = { finished: true, orphaned: false, exitCode: 0 }
  const counts = (c: Partial<{ passed: number; failed: number; indeterminate: number; passedOnRetry: number; skipped: number | null }>) => ({
    passed: 3, failed: 0, indeterminate: 0, passedOnRetry: 0, skipped: null, ...c,
  })
  it('reads a run the way its history segment is coloured', () => {
    expect(verdictToneOf({ ...finished, counts: counts({}) })).toBe('passed')
    expect(verdictToneOf({ ...finished, counts: counts({ passedOnRetry: 2 }) })).toBe('retried')
    expect(verdictToneOf({ ...finished, counts: counts({ failed: 1, passedOnRetry: 2 }) })).toBe('failed')
    // An indeterminate outcome is a failure, as it is in the supervisor's exit code.
    expect(verdictToneOf({ ...finished, counts: counts({ indeterminate: 1 }) })).toBe('failed')
    expect(verdictToneOf({ finished: false, orphaned: false, exitCode: null, counts: null })).toBe('live')
    expect(verdictToneOf({ finished: false, orphaned: true, exitCode: null, counts: null })).toBe('orphaned')
    expect(verdictToneOf({ ...finished, exitCode: 1, counts: null })).toBe('failed')
  })

  it('never reads a run that ran no tests as green (bobcat#906)', () => {
    // A test filter that matched nothing: exit 0, 0 passed, 0 failed. It looks like proof and is not.
    const nothing = { ...finished, counts: counts({ passed: 0 }) }
    expect(ranNothing(nothing)).toBe(true)
    expect(verdictToneOf(nothing)).toBe('empty')
    expect(nothingRanText(nothing)).toBe('no tests ran')

    // Everything found was skipped: still nothing ran.
    const skipped = { ...finished, counts: counts({ passed: 0, skipped: 4 }) }
    expect(verdictToneOf(skipped)).toBe('empty')
    expect(nothingRanText(skipped)).toBe('no tests ran (4 skipped)')

    // Nothing ran and the exit says the host failed: red says that better than amber.
    expect(verdictToneOf({ ...finished, exitCode: 1, counts: counts({ passed: 0 }) })).toBe('failed')

    // A pass on retry is a test that ran.
    expect(verdictToneOf({ ...finished, counts: counts({ passed: 0, passedOnRetry: 1 }) })).toBe('retried')
    // A live or orphaned run has not said yet.
    expect(ranNothing({ ...finished, finished: false, counts: counts({ passed: 0 }) })).toBe(false)
    expect(ranNothing({ ...finished, orphaned: true, counts: counts({ passed: 0 }) })).toBe(false)
  })
})

describe('folderNameOf', () => {
  it('names a checkout with no remote by its folder (bobcat#906)', () => {
    expect(folderNameOf('/Users/someone/code/demos/crittercrush-live')).toBe('crittercrush-live')
    expect(folderNameOf('/Users/someone/code/demos/crittercrush-live/')).toBe('crittercrush-live')
    expect(folderNameOf('C:\\code\\bank')).toBe('bank')
    expect(folderNameOf('bank')).toBe('bank')
  })
})

describe('the remembered expansions', () => {
  afterEach(() => localStorage.clear())

  it('remembers which suites are open, under a bobcat key', () => {
    saveExpandedSuites(new Set(['JasperFx/bobcat::Bobcat.Tests']))
    expect(localStorage.getItem('bobcat.board.expanded')).toBe('["JasperFx/bobcat::Bobcat.Tests"]')
    expect([...loadExpandedSuites()]).toEqual(['JasperFx/bobcat::Bobcat.Tests'])
  })

  it('removes the pre-#524 "Show N" key, whose setting no longer exists', () => {
    localStorage.setItem('stoat.runs.limit', '10')
    expect([...loadExpandedSuites()]).toEqual([])
    expect(localStorage.getItem('stoat.runs.limit')).toBeNull()
  })

  it('ignores a stored value that is not a list of keys', () => {
    localStorage.setItem('bobcat.board.expanded', '{"not":"a list"}')
    expect([...loadExpandedSuites()]).toEqual([])
  })
})

describe('describeRetention', () => {
  it('states what the console keeps, and says when a bound is off', () => {
    expect(describeRetention({ runs: 5, days: 14 })).toBe('keeps 5 runs per suite · 14 days of archive')
    expect(describeRetention({ runs: 1, days: 1 })).toBe('keeps 1 run per suite · 1 day of archive')
    expect(describeRetention({ runs: 0, days: 0 })).toBe('keeps every run · archive kept indefinitely')
    expect(describeRetention(null)).toBeNull()
  })
})

describe('partialRunOf', () => {
  const ran = (passed: number, failed = 0) => ({
    finished: true, orphaned: false, exitCode: failed > 0 ? 1 : 0,
    counts: { passed, failed, passedOnRetry: 0, indeterminate: 0, skipped: 0 },
  })
  const none = () => undefined

  it('a one-spec re-run is part of the suite, and names the last run of all of it', () => {
    const full = ran(76, 41)
    const partial = partialRunOf([ran(1), ran(0, 1), full], none)
    expect(partial).toEqual({ ran: 1, of: 117, full })
    expect(partial!.full).toBe(full)
  })

  it('judges a commanded run on what it was asked for, however many tests that was', () => {
    const latest = ran(100)
    const full = ran(76, 41)
    expect(partialRunOf([latest, full], (run) => (run === latest ? { specs: 100, of: 117 } : undefined))?.of).toBe(117)
    expect(partialRunOf([latest, full], (run) => (run === latest ? { specs: 117, of: 117 } : undefined))).toBeNull()
  })

  it('says so with no whole run left to name', () => {
    expect(partialRunOf([ran(1)], () => ({ specs: 1, of: 117 }))).toEqual({ ran: 1, of: 117, full: undefined })
  })

  it('is not a suite that lost a few tests, a small suite, a live run or an empty one', () => {
    expect(partialRunOf([ran(110), ran(117)], none)).toBeNull()
    expect(partialRunOf([ran(1), ran(3)], none)).toBeNull()
    expect(partialRunOf([{ ...ran(1), finished: false }, ran(117)], none)).toBeNull()
    expect(partialRunOf([ran(0), ran(117)], none)).toBeNull()
    expect(partialRunOf([], none)).toBeNull()
  })
})

describe('a run of acceptance specs alone', () => {
  const run = (passed: number, failed = 0) => ({
    finished: true, orphaned: false, exitCode: 0,
    counts: { passed, failed, passedOnRetry: 0, indeterminate: 0, skipped: 0, acceptanceFailing: 1 },
  })

  it('is not an empty run, and not a pass', () => {
    expect(ranNothing(run(0))).toBe(false)
    expect(verdictToneOf(run(0))).toBe('acceptance')
    expect(verdictTextOf(run(0))).toBe('1 acceptance not yet passing')
  })

  it('takes nothing from a run that also passed or failed', () => {
    expect(verdictToneOf(run(3))).toBe('passed')
    expect(verdictToneOf(run(0, 1))).toBe('failed')
  })
})
