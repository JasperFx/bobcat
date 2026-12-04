import { describe, expect, it } from 'vitest'
import { gateProgressText, gateUnitOf, groupGates, type GateableRun } from '@/lib/gateRuns'

/** bobcat#915 — a gate's unit runs, grouped by the tag prefix they share. */
let next = 0
function run(tag: string | null, startedAt: string, outcome: 'live' | 'passed' | 'failed' | 'orphaned' = 'passed'): GateableRun {
  const finished = outcome === 'passed' || outcome === 'failed'
  return {
    runId: `run-${next++}`,
    tag,
    startedAt,
    finishedAt: finished ? new Date(Date.parse(startedAt) + 60_000).toISOString() : null,
    finished,
    orphaned: outcome === 'orphaned',
    exitCode: finished ? (outcome === 'failed' ? 1 : 0) : null,
    counts: finished ? { passed: 3, failed: outcome === 'failed' ? 1 : 0, indeterminate: 0, passedOnRetry: 0 } : null,
  }
}

describe('gateUnitOf', () => {
  it('reads {prefix}/{project}.{framework}', () => {
    expect(gateUnitOf('local-gates/bobcat-gate/Bobcat.Tests.net10.0')).toEqual({
      prefix: 'local-gates/bobcat-gate',
      unit: 'Bobcat.Tests.net10.0',
    })
    expect(gateUnitOf('push-1234/CoreTests.net11.0')).toEqual({ prefix: 'push-1234', unit: 'CoreTests.net11.0' })
    expect(gateUnitOf('g/Gen.Tests.netstandard2.0')?.unit).toBe('Gen.Tests.netstandard2.0')
    expect(gateUnitOf('g/Win.Tests.net10.0-windows')?.unit).toBe('Win.Tests.net10.0-windows')
  })

  it('leaves a tag that is not a gate unit alone, slash or not', () => {
    expect(gateUnitOf(null)).toBeNull()
    expect(gateUnitOf('')).toBeNull()
    expect(gateUnitOf('TICKET-42')).toBeNull()
    // A Stoat plan node: a slash, but no framework on the end.
    expect(gateUnitOf('critter-stack-net11-rc/gate-slot-bobcat')).toBeNull()
    // A framework with no prefix is not a gate unit either.
    expect(gateUnitOf('Bobcat.Tests.net10.0')).toBeNull()
  })
})

describe('groupGates', () => {
  it('puts the units of one gate under one row with its progress, worst verdict and time span', () => {
    const units = [
      run('push-7/A.Tests.net10.0', '2026-09-01T10:00:00Z'),
      run('push-7/B.Tests.net10.0', '2026-09-01T10:00:05Z', 'failed'),
      run('push-7/C.Tests.net10.0', '2026-09-01T10:01:00Z', 'live'),
    ]
    const plain = run(null, '2026-09-01T10:00:00Z')
    const { gates, grouped } = groupGates([...units, plain])

    expect(gates).toHaveLength(1)
    const gate = gates[0]!
    expect(gate.prefix).toBe('push-7')
    expect(gate.units.map((u) => u.unit)).toEqual(['A.Tests.net10.0', 'B.Tests.net10.0', 'C.Tests.net10.0'])
    expect(gate.done).toBe(2)
    expect(gate.failed).toBe(1)
    expect(gate.live).toHaveLength(1)
    // A failure already in is the gate's verdict while another unit still runs.
    expect(gate.tone).toBe('failed')
    expect(gate.startedAt).toBe('2026-09-01T10:00:00Z')
    expect(gate.finishedAt).toBeNull()
    expect(gateProgressText(gate)).toBe('2 of 3 units done · 1 failed')

    // The run with no gate tag stays with the suites.
    expect(grouped.has(plain.runId)).toBe(false)
    expect(units.every((u) => grouped.has(u.runId))).toBe(true)
  })

  it('finishes at the last unit’s finish, and is live while any unit is', () => {
    const passed = groupGates([
      run('g/A.Tests.net10.0', '2026-09-01T10:00:00Z'),
      run('g/B.Tests.net10.0', '2026-09-01T10:05:00Z'),
    ]).gates[0]!
    expect(passed.tone).toBe('passed')
    expect(passed.finishedAt).toBe('2026-09-01T10:06:00.000Z')
    expect(gateProgressText(passed)).toBe('2 units done')

    const running = groupGates([
      run('g/A.Tests.net10.0', '2026-09-01T10:00:00Z'),
      run('g/B.Tests.net10.0', '2026-09-01T10:05:00Z', 'live'),
    ]).gates[0]!
    expect(running.tone).toBe('live')
  })

  it('splits a prefix rerun later into two gates, when a unit comes round again', () => {
    const { gates } = groupGates([
      run('local-gates/bobcat-gate/A.Tests.net10.0', '2026-09-01T10:00:00Z'),
      run('local-gates/bobcat-gate/B.Tests.net10.0', '2026-09-01T10:00:01Z', 'failed'),
      run('local-gates/bobcat-gate/A.Tests.net10.0', '2026-09-02T10:00:00Z'),
      run('local-gates/bobcat-gate/B.Tests.net10.0', '2026-09-02T10:00:01Z'),
    ])
    expect(gates.map((g) => [g.startedAt, g.units.length, g.tone])).toEqual([
      ['2026-09-02T10:00:00Z', 2, 'passed'],
      ['2026-09-01T10:00:00Z', 2, 'failed'],
    ])
    expect(new Set(gates.map((g) => g.key)).size).toBe(2)
  })

  it('sorts live gates first, then the newest', () => {
    const { gates } = groupGates([
      run('old/A.Tests.net10.0', '2026-09-01T08:00:00Z', 'live'),
      run('new/A.Tests.net10.0', '2026-09-01T11:00:00Z'),
      run('newer/A.Tests.net10.0', '2026-09-01T12:00:00Z'),
    ])
    expect(gates.map((g) => g.prefix)).toEqual(['old', 'newer', 'new'])
  })

  it('counts an orphaned unit as done, not failed, and as the worse verdict than a pass', () => {
    const gate = groupGates([
      run('g/A.Tests.net10.0', '2026-09-01T10:00:00Z'),
      run('g/B.Tests.net10.0', '2026-09-01T10:00:00Z', 'orphaned'),
    ]).gates[0]!
    expect([gate.done, gate.failed, gate.tone]).toEqual([2, 0, 'orphaned'])
  })
})
