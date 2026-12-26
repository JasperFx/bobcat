import type { SpecificationSuite } from '@/lib/specReview'
import type { RunState, ScenarioState, ScenarioStatus } from '@/stores/runs-store'

/** The last result of each specification, for a page that lists specifications rather than one run's. */

export const STATUS_WORDS: Record<ScenarioStatus, string> = {
  running: 'running now',
  'retry-scheduled': 'running now',
  passed: 'passed',
  'passed-on-retry': 'passed on retry',
  failed: 'failed',
  aborted: 'failed',
  'acceptance-failing': 'acceptance not yet passing',
}

/** The worst first: a theory reads as its worst row does. */
const WORST: ScenarioStatus[] = ['failed', 'aborted', 'running', 'retry-scheduled', 'acceptance-failing', 'passed-on-retry', 'passed']

export interface SpecResult {
  runId: string
  /** What to open in that run: the specification, or for a theory its worst row. */
  uid: string
  status: ScenarioStatus
  at: string
  /** The run started before the build on the page was made, so it may have run other code. */
  beforeBuild: boolean
}

/** One path is the other or inside it: a run says its checkout, a build the project's own directory. */
export function sameCheckout(a: string | null | undefined, b: string | null | undefined): boolean {
  const [x, y] = [a, b].map((path) => `${(path ?? '').replace(/\\/g, '/').replace(/\/+$/, '')}/`) as [string, string]
  return x.startsWith(y) || y.startsWith(x)
}

/** The runs of a built suite, in the order given. A run of another checkout ran other code, so it is not one. */
export function runsOf(suite: SpecificationSuite, runs: RunState[]): RunState[] {
  const directory = suite.review.projectDirectory
  return runs.filter((run) => run.suite === suite.review.assembly && (!directory || sameCheckout(run.repository, directory)))
}

/** Each specification's result in the newest run that has it. `runs` are newest first. */
export function latestResults(suite: SpecificationSuite, runs: RunState[]): Map<string, SpecResult> {
  const built = suite.builtAt ? Date.parse(suite.builtAt) : NaN
  const results = new Map<string, SpecResult>()
  for (const run of runsOf(suite, runs)) {
    const worst = new Map<string, ScenarioState>()
    for (const scenario of Object.values(run.scenarios)) {
      const id = scenario.parentSpecId ?? scenario.uid
      const known = worst.get(id)
      if (!known || WORST.indexOf(scenario.status) < WORST.indexOf(known.status)) worst.set(id, scenario)
    }
    for (const [id, scenario] of worst) {
      if (results.has(id)) continue
      results.set(id, {
        runId: run.runId,
        uid: scenario.uid,
        status: scenario.status,
        at: run.finishedAt ?? run.startedAt,
        beforeBuild: Date.parse(run.startedAt) < built,
      })
    }
  }
  return results
}

export type ResultTone = 'passed' | 'failed' | 'running' | 'acceptance'

export function toneOf(status: ScenarioStatus): ResultTone {
  if (status === 'failed' || status === 'aborted') return 'failed'
  if (status === 'running' || status === 'retry-scheduled') return 'running'
  if (status === 'acceptance-failing') return 'acceptance'
  return 'passed'
}

/** How the listed specifications stand, in words: `3 failed, 70 passed, 41 not run`. */
export function describeResults(results: (SpecResult | undefined)[]): string {
  const count = (tone: ResultTone | null) => results.filter((r) => (r ? toneOf(r.status) : null) === tone).length
  return (
    [
      [count('failed'), 'failed'],
      [count('running'), 'running'],
      [count('acceptance'), 'acceptance not yet passing'],
      [count('passed'), 'passed'],
      [count(null), 'not run'],
    ] as const
  )
    .filter(([n]) => n > 0)
    .map(([n, words]) => `${n} ${words}`)
    .join(', ')
}
