import { verdictToneOf, type VerdictRun, type VerdictTone } from '@/lib/runBoard'

/**
 * A gate's unit runs as one row on the board (bobcat#915).
 *
 * A gate publishes each unit as its own run, tagged `{RunTagPrefix}/{project}.{framework}` (bobcat#768;
 * the prefix is the progress id when no RunTagPrefix was set, #905). A push gate of 18 suites therefore
 * made 18 unrelated rows, and "how far is the gate" was on none of them. Grouping reads only what the
 * runs carry, the tag, so it works the same in a plain `bobcat ui` as in a host that composes the console.
 */

/** What grouping needs of a run; `RunState` satisfies it. */
export interface GateableRun extends VerdictRun {
  runId: string
  tag: string | null
  startedAt: string
  finishedAt: string | null
}

/**
 * The last segment of a gate unit's tag: `{project}.{framework}`, the framework a target framework
 * moniker (`net10.0`, `net11.0`, `netstandard2.0`, `net48`, `net10.0-windows`). Requiring it is what
 * keeps an ordinary tag with a slash in it, a Stoat `{plan}/{node}` or a ticket path, a row of its own.
 */
const UNIT_TAG = /^(.+)\/([^/]+\.net[a-z]*\d+(?:\.\d+)?(?:-[a-z0-9.]+)?)$/i

/** The gate prefix and unit name a run's tag says it is, or null for a run that is not a gate unit. */
export function gateUnitOf(tag: string | null | undefined): { prefix: string; unit: string } | null {
  const match = tag ? UNIT_TAG.exec(tag.trim()) : null
  return match ? { prefix: match[1]!, unit: match[2]! } : null
}

export interface GateUnitRun<TRun> {
  unit: string
  run: TRun
}

export interface GateGroup<TRun> {
  /** `gate::{prefix}::{first start}` — stable across renders; the key a row's remembered expansion uses. */
  key: string
  prefix: string
  /** One per unit, by unit name. */
  units: GateUnitRun<TRun>[]
  /** Units finished or orphaned. */
  done: number
  /** Units whose verdict is a failure. */
  failed: number
  /** Units still being published to. */
  live: TRun[]
  /** The worst verdict across the units: a failure anywhere is the gate's verdict, then live. */
  tone: VerdictTone
  /** The first unit's start. */
  startedAt: string
  /** The last unit's finish once every unit is done; null while any is live. */
  finishedAt: string | null
}

/** Worst first. A failure already in is the gate's verdict while other units run; a retry is not. */
const TONE_RANK: Record<VerdictTone, number> = {
  failed: 6,
  orphaned: 5,
  empty: 4,
  unknown: 3,
  live: 2,
  retried: 1,
  acceptance: 1,
  passed: 0,
}

/**
 * Group the gate units among `runs` by tag prefix. One prefix can hold several gate runs (a fixed
 * RunTagPrefix, rerun tomorrow): walking its units in start order, a unit name the current gate run has
 * already seen starts the next one. Every run that is not a gate unit is left to the suite rows, and
 * `grouped` says which run ids the gate rows took. Gates sort live first, then by their first start,
 * newest first.
 */
export function groupGates<TRun extends GateableRun>(
  runs: readonly TRun[],
): { gates: GateGroup<TRun>[]; grouped: Set<string> } {
  const started = (run: { startedAt: string }) => Date.parse(run.startedAt) || 0
  const byPrefix = new Map<string, GateUnitRun<TRun>[]>()
  for (const run of runs) {
    const unit = gateUnitOf(run.tag)
    if (!unit) continue
    const list = byPrefix.get(unit.prefix) ?? []
    list.push({ unit: unit.unit, run })
    byPrefix.set(unit.prefix, list)
  }

  const gates: GateGroup<TRun>[] = []
  const grouped = new Set<string>()
  for (const [prefix, list] of byPrefix) {
    list.sort((a, b) => started(a.run) - started(b.run))
    let current: GateUnitRun<TRun>[] = []
    const clusters: GateUnitRun<TRun>[][] = [current]
    for (const entry of list) {
      if (current.some((other) => other.unit === entry.unit)) {
        current = []
        clusters.push(current)
      }
      current.push(entry)
    }
    for (const cluster of clusters) {
      if (cluster.length === 0) continue
      gates.push(gateOf(prefix, cluster))
      for (const entry of cluster) grouped.add(entry.run.runId)
    }
  }

  gates.sort((a, b) => {
    const aLive = a.live.length > 0 ? 1 : 0
    const bLive = b.live.length > 0 ? 1 : 0
    if (aLive !== bLive) return bLive - aLive
    return (Date.parse(b.startedAt) || 0) - (Date.parse(a.startedAt) || 0) || a.prefix.localeCompare(b.prefix)
  })
  return { gates, grouped }
}

function gateOf<TRun extends GateableRun>(prefix: string, cluster: GateUnitRun<TRun>[]): GateGroup<TRun> {
  const units = [...cluster].sort((a, b) => a.unit.localeCompare(b.unit))
  const tones = units.map((entry) => verdictToneOf(entry.run))
  const live = units.filter((_, index) => tones[index] === 'live').map((entry) => entry.run)
  const tone = tones.reduce((worst, next) => (TONE_RANK[next] > TONE_RANK[worst] ? next : worst), 'passed' as VerdictTone)

  const startedAt = cluster[0]!.run.startedAt
  let finishedAt: string | null = null
  if (live.length === 0) {
    for (const { run } of units) {
      if (run.finishedAt && (!finishedAt || Date.parse(run.finishedAt) > Date.parse(finishedAt))) finishedAt = run.finishedAt
    }
  }

  return {
    key: `gate::${prefix}::${startedAt}`,
    prefix,
    units,
    done: units.filter(({ run }) => run.finished || run.orphaned).length,
    failed: tones.filter((t) => t === 'failed').length,
    live,
    tone,
    startedAt,
    finishedAt,
  }
}

/** "12 of 18 units done · 2 failed", the row's progress in words. */
export function gateProgressText(gate: Pick<GateGroup<unknown>, 'units' | 'done' | 'failed'>): string {
  const total = gate.units.length
  const units = `unit${total === 1 ? '' : 's'}`
  const done = gate.done === total ? `${total} ${units} done` : `${gate.done} of ${total} ${units} done`
  return gate.failed > 0 ? `${done} · ${gate.failed} failed` : done
}
