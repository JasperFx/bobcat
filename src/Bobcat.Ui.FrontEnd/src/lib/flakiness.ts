/**
 * bobcat#1029: what GET /api/flakiness serves — each test's retry history across the runs the console holds,
 * beside its newest soak. Hand-kept like specReview.ts: the endpoint is the console's own, not the monitor wire.
 */
export interface SoakedCause {
  type: string | null
  shape: string
  count: number
}

export interface SoakedCapture {
  repetition: number
  source: string
  path: string
  error?: string | null
}

export interface SoakedTest {
  key: string
  displayName: string
  identity: string | null
  mode: string
  workers: number
  runs: number
  failed: number
  rangeLow: number
  rangeHigh: number
  causes: SoakedCause[]
  captures?: SoakedCapture[] | null
}

export interface FlakinessSoak {
  soakId: string
  startedAt: string
  commit: string | null
  test: SoakedTest
}

export interface FlakinessLine {
  uid: string
  displayName: string
  suite: string | null
  retriedRuns: number
  failedAfterRetry: number
  lastRetryReason: string | null
  runs: string[]
  latestSoak: FlakinessSoak | null
}

/** One decimal, the way the soak report writes a rate. */
export function percent(fraction: number): string {
  return `${(Math.round(fraction * 1000) / 10).toString()}%`
}

/** "3 of 100 runs failed (3%, 95% range 1% to 8%)", as `bobcat soak` says it. */
export function soakRate(test: SoakedTest): string {
  if (test.runs === 0) return 'never ran'
  return `${test.failed} of ${test.runs} runs failed (${percent(test.failed / test.runs)}, 95% range ${percent(test.rangeLow)} to ${percent(test.rangeHigh)})`
}

/** How the soak ran it, in words. */
export function soakConditions(test: SoakedTest): string {
  switch (test.mode) {
    case 'parallel':
      return `parallel on ${test.workers} workers`
    case 'fresh':
      return test.workers > 1 ? `a fresh process each time, ${test.workers} at once` : 'a fresh process each time'
    case 'interleaved':
      return 'among the suite\'s other tests'
    case 'isolated':
      return 'alone, a fresh process each time'
    default:
      return 'serial in one process'
  }
}
