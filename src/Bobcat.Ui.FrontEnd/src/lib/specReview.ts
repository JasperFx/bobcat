/**
 * bobcat#967: specifications as a reviewer reads them, from the build, with nothing run. The document is
 * what the Bobcat generator writes into each spec assembly and `bobcat preview --json` prints;
 * `GET /api/specifications` serves every spec project the console was pointed at, each with its specs'
 * last recorded steps (the fallback for a step the generator could not read).
 *
 * Hand-written like relayToStore.ts: the document is Bobcat's own (Bobcat.Review.SpecReviewDocument),
 * not the monitor wire, and its shape is pinned by SpecSnapshotTests on the C# side.
 */

import { sentenceOf } from '@/lib/stepText'

export interface SpecReviewGrid {
  columns: string[]
  rows: string[][]
}

export interface SpecReviewStep {
  /** As it reads: `And` for the second Given in a row. */
  keyword: string
  /** The block it belongs to: Given, When, Then, or '' for a step with no keyword. */
  kind: string
  text: string
  /** template | step | inferred | marker | unreadable | recorded */
  origin: string
  line?: number
  depth?: number
  grammar?: string | null
  /** [start, length] of each value in `text`. */
  values?: number[][]
  grid?: SpecReviewGrid | null
  table?: string | null
  /** Source expressions the generator could not follow, each left in `text` as written. */
  unreadable?: string[]
}

export interface SpecReviewSpec {
  id: string
  feature: string
  scenario: string
  class: string
  method: string
  file: string
  line: number
  sourceHash: string
  slice?: string | null
  chapter?: string | null
  domain?: string | null
  pattern?: string | null
  rule?: string | null
  pending: boolean
  examples: string[]
  /** The name of the table each example came from, in the same order; absent when none has a name (bobcat#1010). */
  exampleTables?: (string | null)[] | null
  /** What the specification says about itself, from its doc comment (bobcat#1009). */
  description?: string | null
  featureDescription?: string | null
  steps: SpecReviewStep[]
}

export interface SpecReviewDocument {
  version: number
  assembly: string
  framework: string
  projectDirectory?: string | null
  specs: SpecReviewSpec[]
}

export interface SpecSnapshot {
  id: string
  sourceHash: string
  at: string
  outcome: string
  steps: SpecReviewStep[]
}

export interface SpecificationSuite {
  review: SpecReviewDocument
  assemblyPath?: string | null
  builtAt?: string | null
  snapshots: Record<string, SpecSnapshot>
}

export interface SpecificationsPayload {
  suites: SpecificationSuite[]
  searched: string[]
}

/** A spec with what the review needs beside it: its suite, and its last run when a step is unreadable. */
export interface ReviewedSpec {
  spec: SpecReviewSpec
  suite: SpecificationSuite
  /** The last run's steps, shown when the generator could not read every step. */
  lastRun: SpecSnapshot | null
  /** Whether that last run was recorded from the source as it is now. */
  lastRunCurrent: boolean
}

export function isUnreadable(step: SpecReviewStep): boolean {
  return (step.unreadable?.length ?? 0) > 0
}

export function reviewed(suite: SpecificationSuite, spec: SpecReviewSpec): ReviewedSpec {
  const snapshot = spec.steps.some(isUnreadable) ? (suite.snapshots?.[spec.id] ?? null) : null
  return {
    spec,
    suite,
    lastRun: snapshot,
    lastRunCurrent: !!snapshot && snapshot.sourceHash.length > 0 && snapshot.sourceHash === spec.sourceHash,
  }
}

/** The examples under the name of the table they came from, in the order they were written (bobcat#1010). */
export function examplesByTable(spec: SpecReviewSpec): { table: string | null; examples: string[] }[] {
  const groups: { table: string | null; examples: string[] }[] = []
  spec.examples.forEach((example, i) => {
    const table = spec.exampleTables?.[i] ?? null
    const last = groups[groups.length - 1]
    if (last && last.table === table) last.examples.push(example)
    else groups.push({ table, examples: [example] })
  })
  return groups
}

export interface TextSegment {
  text: string
  value: boolean
  unreadable: boolean
}

/** A step's text split at its values, each value marked, and those the generator showed as written marked unreadable. */
export function segmentsOf(step: SpecReviewStep): TextSegment[] {
  const text = sentenceOf(step.text)
  const spans = (step.values ?? [])
    .map((span) => [span[0] ?? -1, span[1] ?? 0] as const)
    .filter(([start, length]) => start >= 0 && start + length <= text.length)
    .sort((a, b) => a[0] - b[0])
  const unreadable = step.unreadable ?? []
  const segments: TextSegment[] = []
  let at = 0
  for (const [start, length] of spans) {
    if (start < at) continue
    if (start > at) segments.push({ text: text.slice(at, start), value: false, unreadable: false })
    segments.push(...splitUnreadable(text.slice(start, start + length), unreadable))
    at = start + length
  }
  if (at < text.length) segments.push({ text: text.slice(at), value: false, unreadable: false })
  return segments
}

/** A grid cell's text with each expression the generator showed as written marked on its own (bobcat#979). */
export function cellSegmentsOf(text: string, unreadable: string[] | undefined): TextSegment[] {
  if (!unreadable?.length) return [{ text, value: true, unreadable: false }]
  return splitUnreadable(text, unreadable)
}

// A value, with each expression the generator showed as written marked on its own, so the rest still reads as a value
function splitUnreadable(value: string, unreadable: string[]): TextSegment[] {
  const parts: TextSegment[] = []
  let at = 0
  while (at < value.length) {
    let next = -1
    let which = ''
    for (const expression of unreadable) {
      if (!expression) continue
      const found = value.indexOf(expression, at)
      if (found >= 0 && (next < 0 || found < next || (found === next && expression.length > which.length))) {
        next = found
        which = expression
      }
    }
    if (next < 0) {
      parts.push({ text: value.slice(at), value: true, unreadable: false })
      break
    }
    if (next > at) parts.push({ text: value.slice(at, next), value: true, unreadable: false })
    parts.push({ text: which, value: true, unreadable: true })
    at = next + which.length
  }
  return parts
}

export interface RuleGroup {
  rule: string | null
  specs: ReviewedSpec[]
}

export interface SliceGroup {
  /** The slice, or the feature for a spec bound to no slice. */
  name: string
  pattern: string | null
  rules: RuleGroup[]
}

export interface ChapterGroup {
  chapter: string | null
  slices: SliceGroup[]
}

/** Where a slice and a specification are on the page: the outline and a link go there. */
export const sliceAnchor = (chapter: string | null, slice: string) => `slice:${chapter ?? ''}/${slice}`
export const specAnchor = (id: string) => `spec:${id}`

const byText = (a: string, b: string) => a.localeCompare(b)

/**
 * Chapter, then slice (the feature for a spec bound to none), then rule (none first), then where the spec is
 * in its file: the order a reader of an Event Model walks it.
 */
export function grouped(specs: ReviewedSpec[]): ChapterGroup[] {
  const chapters = new Map<string, Map<string, ReviewedSpec[]>>()
  for (const item of specs) {
    const chapter = item.spec.chapter ?? ''
    const slice = item.spec.slice ?? item.spec.feature
    if (!chapters.has(chapter)) chapters.set(chapter, new Map())
    const slices = chapters.get(chapter)!
    if (!slices.has(slice)) slices.set(slice, [])
    slices.get(slice)!.push(item)
  }

  return [...chapters.keys()]
    .sort((a, b) => (a === '' ? 1 : b === '' ? -1 : byText(a, b)))
    .map((chapter) => ({
      chapter: chapter === '' ? null : chapter,
      slices: [...chapters.get(chapter)!.entries()]
        .sort(([a], [b]) => byText(a, b))
        .map(([name, items]) => {
          const rules = new Map<string, ReviewedSpec[]>()
          for (const item of items) {
            const rule = item.spec.rule ?? ''
            if (!rules.has(rule)) rules.set(rule, [])
            rules.get(rule)!.push(item)
          }
          return {
            name,
            pattern: items.find((x) => x.spec.pattern)?.spec.pattern ?? null,
            rules: [...rules.keys()]
              .sort((a, b) => (a === '' ? -1 : b === '' ? 1 : byText(a, b)))
              .map((rule) => ({
                rule: rule === '' ? null : rule,
                specs: rules.get(rule)!.sort(
                  (a, b) => byText(a.spec.file, b.spec.file) || a.spec.line - b.spec.line,
                ),
              })),
          }
        }),
    }))
}

export function allSpecs(payload: SpecificationsPayload): ReviewedSpec[] {
  return payload.suites.flatMap((suite) => suite.review.specs.map((spec) => reviewed(suite, spec)))
}

/** Specs whose id, title, feature, slice, rule or any step text contains the search, ignoring case. */
export function matching(specs: ReviewedSpec[], search: string): ReviewedSpec[] {
  const wanted = search.trim().toLowerCase()
  if (!wanted) return specs
  return specs.filter(({ spec }) =>
    [spec.id, spec.scenario, spec.feature, spec.slice ?? '', spec.rule ?? '', ...spec.steps.map((s) => s.text)].some((x) =>
      x.toLowerCase().includes(wanted),
    ),
  )
}

export interface ReviewTally {
  specifications: number
  pending: number
  steps: number
  unreadableSteps: number
}

export function tally(specs: ReviewedSpec[]): ReviewTally {
  const steps = specs.flatMap((x) => x.spec.steps)
  return {
    specifications: specs.length,
    pending: specs.filter((x) => x.spec.pending).length,
    steps: steps.length,
    unreadableSteps: steps.filter(isUnreadable).length,
  }
}

/** The specs a slice on the canvas owns: bound to it by name, or listed among its specifications by identity. */
export function specsForSlice(specs: ReviewedSpec[], slice: string, identities: string[] = []): ReviewedSpec[] {
  const ids = new Set(identities)
  return specs.filter((x) => x.spec.slice === slice || ids.has(x.spec.id))
}

/**
 * Where the spec is, as an editor link: `vscode://file/<absolute>:<line>`, which VS Code, Cursor and Rider's
 * VS Code keymap open. Null when the project directory is unknown (a build without the package props).
 */
export function sourceLinkOf(item: ReviewedSpec): string | null {
  const root = item.suite.review.projectDirectory
  if (!item.spec.file) return null
  const absolute = item.spec.file.startsWith('/') || /^[A-Za-z]:[\\/]/.test(item.spec.file)
    ? item.spec.file
    : root
      ? `${root.replace(/[\\/]+$/, '')}/${item.spec.file}`
      : null
  return absolute ? `vscode://file/${absolute.replace(/\\/g, '/')}:${item.spec.line}` : null
}
