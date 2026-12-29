import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import type {
  LaneFinished,
  LaneStarted,
  ResourceRecycled,
  RetryScheduled,
  RunFinished,
  RunHeartbeat,
  RunOrphaned,
  RunProgress,
  RunStarted,
  ScenarioFinished,
  DeclaredStepInfo,
  PlannedStepInfo,
  ScenarioStarted,
  StepCell,
  StepFinished,
  StepProgress,
  StepStarted,
  StepValueSpan,
  TestFinished,
  TestStalled,
  TestStarted,
  TouchedType,
  TrackHealed,
  WorkerFaulted,
  WorkerStarted,
} from '@/messages/monitor-events'

export type StepStatus = 'running' | 'passed' | 'failed'

/**
 * A step_finished status read as a verdict, in either publisher's vocabulary. The Gherkin lane sent
 * the step's ResultStatus (`success` / `ok` for a pass); the projected lane — every Bobcat since
 * 0.41.0, and the only lane since 0.50.0 — sends `Passed` / `Failed` (ScenarioRecorder). Reading
 * only the first drew a red ✗ on every step of every passing projected spec (the 2026-10-12
 * CritterCrush rehearsal, Bobcat 0.60.1). Mirrors the server's `StepVerdict.IsPassed`.
 */
export function stepStatusOf(wireStatus: string | null | undefined): 'passed' | 'failed' {
  switch ((wireStatus ?? '').toLowerCase()) {
    case 'passed':
    case 'success':
    case 'ok':
      return 'passed'
    default:
      return 'failed'
  }
}

/** Letters and digits only, lower-cased: the part of a test name and a spec title both share. */
function nameKey(text: string | null | undefined): string {
  return (text ?? '').toLowerCase().replace(/[^\p{L}\p{N}]/gu, '')
}

/**
 * `Ns.Class.method_name(x: 1)` → class `Class`, method `method_name`. The argument list is cut
 * first: a theory's arguments may contain dots of their own. Mirrors `ForwardedTestMirror.Split`.
 */
export function splitDisplayName(displayName: string): { className: string; method: string } {
  const paren = displayName.indexOf('(')
  const segments = (paren >= 0 ? displayName.slice(0, paren) : displayName).split('.')
  return {
    className: segments.length > 1 ? segments[segments.length - 2]! : '',
    method: segments[segments.length - 1]!,
  }
}

/**
 * The scenarios a reader should count: every one, less the supervisor's forwarded copies of a
 * scenario the worker published itself. Mirrors the server's `ForwardedTestMirror.Visible` — read
 * the reasoning there. In short: the projected lane's forwarded uid is xUnit's hash of the method,
 * never the spec identity, so the `workerPublished` uid guard cannot fire and a supervised run
 * counted every test twice (19 tests, 38 scenarios). The join is the method name against the spec
 * title, then the class against the feature when titles collide; a forwarded test with no match, or
 * two equally good ones, stays visible.
 */
export function visibleScenarios(run: RunState): ScenarioState[] {
  const all = Object.values(run.scenarios)
  const published = all.filter((s) => s.workerPublished)
  if (published.length === 0) return all

  const byTitle = new Map<string, ScenarioState[]>()
  for (const s of published) {
    const key = nameKey(s.scenario)
    byTitle.set(key, [...(byTitle.get(key) ?? []), s])
  }

  const mirrors = (s: ScenarioState): boolean => {
    if (!s.forwarded || s.workerPublished || !s.displayName) return false
    const { className, method } = splitDisplayName(s.displayName)
    const candidates = byTitle.get(nameKey(method))
    if (!candidates) return false
    if (candidates.length === 1) return true
    const classKey = nameKey(className)
    return classKey.length > 0 && candidates.filter((c) => nameKey(c.feature) === classKey).length === 1
  }

  return all.filter((s) => !mirrors(s))
}

/**
 * The latest interim progress a running step reported — a [TableGrammar] row tick
 * (row/totalRows) or a [WaitFor] poll message. Latest wins; cleared when the step finishes.
 */
export interface StepProgressState {
  message: string | null
  row: number | null
  totalRows: number | null
  /** Milliseconds since the step started, as of this update. */
  elapsedMs: number
  /**
   * The comparisons the step has made SO FAR (stoat#62) — the whole set each time, so latest wins
   * like everything else here. Empty from a publisher that does not send them yet.
   */
  cells: StepCell[]
}

/**
 * The exception a step ended in (stoat#60). Null on a step that passed AND on one whose assertion
 * merely disagreed — nothing was thrown there, so there is no stack, and the message belongs on
 * the step's own line. The wire says which case it is; nothing here sniffs the message.
 */
export interface StepExceptionState {
  /** The exception's type name, as the publisher sent it (fully qualified). */
  type: string | null
  message: string | null
  /** The stack with Bobcat's plumbing and the runner's removed — Bobcat's rule, not ours. */
  frames: string[]
  /** How many frames that filter removed. Always reported: an edited stack must say so. */
  hiddenFrames: number
  /** The raw stack, for "show every frame". */
  stackTrace: string | null
}

export interface StepState {
  stepId: string
  kind: string
  text: string
  status: StepStatus
  durationMs: number | null
  errorMessage: string | null
  /** 1-based position within the attempt; null from a publisher that predates it. */
  stepNumber: number | null
  /** Milliseconds into the scenario's wall clock when the step started; null if unknown. */
  scenarioElapsedMs: number | null
  progress: StepProgressState | null
  /**
   * 1-based index into `ScenarioState.declaredSteps` of the marker comment this step ran under
   * (issue #304), decided by the generator from the call site. Null for a step under no declared
   * region — which is every step of every authoring style but marker comments.
   */
  declaredStepNumber: number | null
  /**
   * 1-based index into `ScenarioState.plannedSteps` of the call site this step came from
   * (stoat#59) — which is what makes "which planned steps were reached" a set difference. Null for
   * a step with no plan behind it, which is every `.feature` step today.
   */
  plannedStepNumber: number | null
  /**
   * The step this one ran inside (bobcat#810) — a `[Given]` helper's own steps name it — or null for
   * a step called straight from the test body, and from a publisher that predates it.
   */
  parentStepId: string | null
  /**
   * Where the INPUT values sit in `text` (stoat#59). Carried, never recomputed: searching the
   * sentence for a value marks the wrong characters when the value also occurs in the prose.
   */
  values: StepValueSpan[]
  /** The step's named expected/actual comparisons, each judged on its own (stoat#58). */
  cells: StepCell[]
  /** Column order when the cells form a table; empty for an ordinary sentence. */
  columns: string[]
  /** What the step logged, in order. */
  logs: string[]
  /** Named diagnostics the step attached. */
  diagnostics: Record<string, string>
  exception: StepExceptionState | null
  /**
   * What the step attached (bobcat#571), as links the page can follow. Only the HTML results page
   * fills it (bobcat#541), from the results file's `path`; the board does not fold the wire's
   * attachment references onto steps yet.
   */
  attachments?: StepAttachment[]
}

/** An attachment as a viewer renders it: a link when the bytes were kept somewhere it can reach. */
export interface StepAttachment {
  name: string
  mediaType: string
  /** Size in bytes. */
  size: number
  /** Where the bytes are, relative to the page; null when they were not kept. */
  href: string | null
  /** Why the bytes were not kept, such as being over the size cap. */
  omitted: string | null
}

// 'acceptance-failing' (bobcat#545): an Acceptance spec not yet passing — recorded in full, and not a
// failure of the run.
export type ScenarioStatus =
  | 'running'
  | 'passed'
  | 'passed-on-retry'
  | 'failed'
  | 'retry-scheduled'
  | 'aborted'
  | 'acceptance-failing'

export interface ScenarioState {
  uid: string
  feature: string
  scenario: string
  status: ScenarioStatus
  /** 1-based attempt currently running (or the last one that ran). */
  attempt: number
  /** Total attempts reported by the terminal ScenarioFinished, if any. */
  attempts: number | null
  /**
   * The attempt number a retry_scheduled promised, waiting for its start event. Only the
   * supervisor knows a run is a retry — its worker is a fresh process (or at best a fresh
   * runner in a reused one) and starts counting at one, so without this the third try
   * showed as attempt 1.
   */
  scheduledAttempt: number | null
  outcome: string | null
  durationMs: number | null
  errorMessage: string | null
  /**
   * The failure's stack trace for a test the supervisor forwarded (bobcat#825), as the publisher
   * capped it — a last line of "… (truncated)" says when. Null for a Bobcat scenario, whose
   * exceptions ride the step that threw, and on a pass.
   */
  stackTrace: string | null
  retryReason: string | null
  /** Steps of the CURRENT attempt only — a retry starts a fresh bracket. */
  steps: StepState[]
  /**
   * How many steps the current attempt will run, from scenario_started (falling back to the
   * first step_started that names it). Null until a publisher says — older publishers never do.
   */
  totalSteps: number | null
  /**
   * What the scenario DECLARED it does, in order (issue #304): a marker-comment test's narrative,
   * known at compile time and announced before it ran. Empty for every other authoring style.
   *
   * These are not steps and never gain a verdict of their own — what ran points back at them
   * through `StepState.declaredStepNumber`, and a declared step nothing ran under stays blank.
   */
  declaredSteps: DeclaredStepInfo[]
  /**
   * Every step the scenario is GOING to take, in source order (stoat#59): a projected test's plan,
   * read off its syntax tree at compile time. A planned step nothing in `steps` points back at was
   * never reached — "not run" once the scenario has a verdict, "pending" while it is still going.
   * Empty for a scenario with no plan behind it.
   */
  plannedSteps: PlannedStepInfo[]
  /**
   * Run evidence (issue #107): CLR types the scenario observably touched, from the terminal
   * scenario_finished — first-touch order, deduplicated by the publisher. Empty when the
   * publisher recorded nothing; fullName joins against a design-time
   * SpecificationDescriptor's resolved types.
   */
  touchedTypes: TouchedType[]
  /** When the scenario finished — the stamp evidence is aged by. Null while running. */
  finishedAt: string | null
  /**
   * The worker framework's own word for the verdict — Passed / Failed / Error / Skipped /
   * Timeout / Cancelled — for a test the supervisor forwarded rather than a Bobcat worker
   * published (issue #195). Null for a Bobcat scenario, whose vocabulary is `outcome`'s;
   * "skipped" is the fact that vocabulary has no word for.
   */
  state: string | null
  /**
   * True once the running worker published this scenario itself. The supervisor forwards a
   * lower-fidelity per-test stream for every worker it drives (issue #195), Bobcat ones
   * included; this is what keeps the two from fighting over one uid, in either arrival order.
   */
  workerPublished: boolean
  /**
   * True when this entry came from the supervisor's forwarded per-test stream (issue #195), whose
   * uid is the worker's test id, not a spec identity. `visibleScenarios` reads it with
   * `displayName` to tell a forwarded copy of a worker's scenario from a test only the supervisor saw.
   */
  forwarded: boolean
  /** The worker framework's display name for a forwarded test; null for a Bobcat scenario. */
  displayName: string | null
  /**
   * The method's identity when this scenario is one row of a data-driven specification (bobcat#569),
   * from scenario_started or scenario_finished. The run page reads it to count a theory's method
   * identity as reached once its rows ran (bobcat#946). Absent for a scenario that is not a row, and
   * from an older publisher.
   */
  parentSpecId?: string | null
  /**
   * The scenario's own accounts of what its system did (bobcat#408): titled grids that arrive on
   * the terminal `scenario_finished`, already filtered by the run's report visibility, so a passing
   * scenario carries none unless the run was verbose. Rendered beneath the steps, as the results
   * page renders them. Empty until the close, and from a publisher that sends none.
   */
  reports: ScenarioReportState[]
  /** What `SpecLog.Write` recorded with no step open (bobcat#547), from the terminal scenario_finished. */
  logs?: string[]
  /**
   * The seed each `AnyHistory` rule that broke failed on (bobcat#1036), from the terminal
   * scenario_finished, shown beside the failure with how to replay it. Empty when none broke.
   */
  historySeeds?: HistorySeedState[]
}

/** An `AnyHistory` rule that broke, and the seed whose history broke it (bobcat#1036). */
export interface HistorySeedState {
  rule: string
  seed: number
}

/** One scenario report (bobcat#408) as the viewer renders it: the shape `ReportGrid` takes. */
export interface ScenarioReportState {
  title: string
  /** The publisher's shorter heading, when it sent one; the results file carries none. */
  shortTitle?: string | null
  columns: string[]
  cells: StepCell[]
  /** Rows the publisher dropped past its cap — shown as "…and N more", never silently. */
  suppressedRows: number
}

/**
 * One run as `GET /api/runs` summarises it (bobcat#784): everything the board needs without the
 * run's events. The server's `RunSummary`, by hand — it is an HTTP response, not a hub message, so
 * the contract generator does not mirror it. Every member an older console might omit is optional.
 */
export interface RunSummary {
  runId: string
  suite: string
  repository: string
  branch: string | null
  mode: string
  finished: boolean
  orphaned: boolean
  exitCode: number | null
  scenarios: number
  startedAt: string | null
  finishedAt: string | null
  tag?: string | null
  repositorySlug?: string | null
  session?: string | null
  command?: string | null
  totalScenarios?: number | null
  scenariosFinished?: number
  passed?: number | null
  failed?: number | null
  passedOnRetry?: number | null
  indeterminate?: number | null
  skipped?: number | null
  acceptanceFailing?: number | null
  lastEventAt?: string | null
}

// The supervisor's topology (issue #84): which worker process is doing what, what
// infrastructure was thrown away, and which workers died. Only a supervised run has any of
// it; an in-process run's arrays stay empty and the views show nothing.

export type LaneStatus = 'running' | 'finished' | 'crashed'

export interface LaneState {
  lane: number
  status: LaneStatus
  /**
   * The uids handed to the lane's worker on its latest start. A same-process retry goes back
   * to the lane the test ran in, carrying only the tests being retried — so this is "what the
   * lane is working through now", not everything it ever ran.
   */
  uids: string[]
  /** How many times the lane has been handed work: 1 is the first pass, more are retry passes. */
  passes: number
  startedAt: string
  finishedAt: string | null
  /** Outcomes the worker reported on its latest finish; null while it is still running. */
  outcomes: number | null
  /**
   * The OS pid of the lane's worker process (issue #146), from worker_started — the handle an
   * external diagnostic must be pointed at. Null until the pid is announced.
   */
  processId: number | null
}

export interface RecycleState {
  resource: string
  at: string
}

/**
 * A test the supervisor reported stalled (issue #145): the name a hung run's log otherwise
 * cannot produce, how long it had been in flight at detection, and where it was running.
 */
export interface StallState {
  uid: string
  displayName: string
  inFlightMs: number
  /** The lane it was running in; null for a one-test isolated or recycled process. */
  lane: number | null
  at: string
}

/**
 * A gate track's service healed after the run degraded (bobcat#824): which track, which heal of
 * it, why, and the mean pace per test before and after against what those tests are known to
 * take. Null paces were not measured. Carried for the run; not rendered yet.
 */
export interface HealState {
  track: string
  heal: number
  reason: string
  cause: string | null
  paceBeforeMs: number | null
  paceAfterMs: number | null
  knownPaceMs: number | null
  at: string
}

/**
 * The supervisor's latest progress heartbeat (issue #148) — the only live progress a
 * foreign-framework worker (xUnit, tUnit) gives, since it streams no scenario events. The
 * longest-running trio is null when nothing is in flight; peakWorkerRssBytes is null unless
 * memory sampling (issue #149) is on — unmeasured is never zero.
 */
export interface RunProgressState {
  elapsedMs: number
  completed: number
  total: number
  inFlight: number
  longestRunningUid: string | null
  longestRunningDisplayName: string | null
  longestRunningMs: number | null
  peakWorkerRssBytes: number | null
  at: string
}

export interface WorkerFaultState {
  /** The lane whose worker died; null for a one-test isolated or recycled process. */
  lane: number | null
  /** The sentence the supervisor's report collects — dashboard and report agree. */
  fault: string
  exitCode: number | null
  standardError: string | null
  at: string
}

export interface RunCounts {
  passed: number
  failed: number
  passedOnRetry: number
  indeterminate: number
  // Skipped tests (bobcat#655): never folded into passed. Null from a publisher that does not say.
  skipped: number | null
  // Acceptance specs not yet passing (bobcat#545): neither passed nor failed. Absent from an older publisher.
  acceptanceFailing?: number
}

export interface RunState {
  runId: string
  suite: string
  repository: string
  branch: string | null
  mode: string
  startedAt: string
  totalScenarios: number | null
  finished: boolean
  /**
   * Server-declared (bobcat#784): the publisher is gone and the run will never finish — rehydrated
   * from an archive with no terminal event, or silent past the console's orphan interval. Cleared
   * by any later event for the run. An orphaned run can be ejected.
   */
  orphaned: boolean
  exitCode: number | null
  counts: RunCounts | null
  finishedAt: string | null
  /**
   * When the console last heard from the run (bobcat#784): from the board summary, then the stamp
   * of each live event. Informational here — the server decides orphans, and pushes them.
   */
  lastEventAt: string
  /**
   * The opaque `BOBCAT_RUN_TAG` the run was launched with (bobcat#784): a ticket, a build number,
   * a plan node. Never interpreted here; null when the publisher set none.
   */
  tag: string | null
  /** The agent session that started the run (bobcat#389), or null. */
  session: string | null
  /** The console command that caused the run (bobcat#392), or null for a run nobody commanded. */
  command: string | null
  /**
   * Whether this run's events are in `scenarios` (bobcat#784). The board hydrates from a summary
   * per run and loads a run's archive only when its page opens or it is live; a run first seen by
   * its own `run_started` has had every event. False means the run page must ask for the archive.
   */
  eventsLoaded: boolean
  scenarios: Record<string, ScenarioState>
  /** Supervisor lanes in lane order; empty for an in-process run. */
  lanes: LaneState[]
  /** Resources the supervisor threw away and stood up again, in order. */
  recycles: RecycleState[]
  /** Worker processes that died, in order, with the account of each. */
  faults: WorkerFaultState[]
  /** Tests the supervisor reported as stalled (issue #145), in detection order. */
  stalls: StallState[]
  /** Tracks the gate healed after the run degraded (bobcat#824), in heal order. */
  heals: HealState[]
  /** The supervisor's latest progress heartbeat (issue #148); null until one arrives. */
  progress: RunProgressState | null
}

/**
 * All live and recently-finished runs on this box, keyed by runId. Every mutation
 * arrives as a MonitorEvent via relayToStore; the store is deliberately tolerant of
 * out-of-order or missing events (a publisher may attach mid-run, drop batches on
 * backpressure, or crash), so handlers upsert rather than assume prior state.
 */
export const useRunsStore = defineStore('runs', () => {
  const runs = ref<Record<string, RunState>>({})

  const allRuns = computed(() => Object.values(runs.value))

  /**
   * Local checkout path → canonical owner/name (stoat#64, #76). Runs arrive as events carrying
   * only the publisher's path; the server resolves the slug, so the board learns it from the run
   * summaries. A path the server could not resolve maps to null — known, and unattributed.
   */
  const slugByPath = ref<Record<string, string | null>>({})

  function learnRepositories(summaries: { repository: string; repositorySlug?: string | null }[]) {
    const next = { ...slugByPath.value }
    for (const s of summaries) next[s.repository] = s.repositorySlug ?? null
    slugByPath.value = next
  }

  /** The run's repository slug; undefined while not yet learned, null when unattributable. */
  function repositoryOf(run: RunState): string | null | undefined {
    return run.repository in slugByPath.value ? slugByPath.value[run.repository] : undefined
  }
  const activeRuns = computed(() => allRuns.value.filter((r) => !r.finished))
  const finishedRuns = computed(() => allRuns.value.filter((r) => r.finished))

  /**
   * The board's order: newest first (issue #196). Insertion order is whatever the hydration
   * and the live stream happened to produce, which on a board carrying several repositories'
   * runs at once is no order at all. Anchored on startedAt, so a card does not jump when its
   * run finishes.
   */
  const runsNewestFirst = computed(() =>
    [...allRuns.value].sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt)),
  )

  function runById(runId: string): RunState | undefined {
    return runs.value[runId]
  }

  /** Completed scenarios / total, in [0, 1]; null when the total is unknown. */
  function progressOf(run: RunState): number | null {
    if (!run.totalScenarios || run.totalScenarios <= 0) return null
    const done = visibleScenarios(run).filter(
      (s) => s.status !== 'running' && s.status !== 'retry-scheduled',
    ).length
    return Math.min(1, done / run.totalScenarios)
  }

  /**
   * The run an EVENT belongs to: created as a shell if nothing announced it, stamped with the
   * event's time, and — because an event means a live publisher — orphaned no more, exactly the
   * registry's rule on ingest. A replay of an orphaned run's archive goes through here too, and
   * hydration re-marks the run from the summary once the replay is done.
   */
  function ensureRun(runId: string, at?: string): RunState {
    const run = shellFor(runId, at)
    if (at) run.lastEventAt = at
    run.orphaned = false
    return run
  }

  /** The run's state, created empty if the board has not heard of it; nothing else is touched. */
  function shellFor(runId: string, at?: string): RunState {
    let run = runs.value[runId]
    if (!run) {
      // Events arrived before (or without) run_started — synthesize a shell so
      // nothing is dropped; run_started will fill in the metadata if it comes.
      run = {
        runId,
        suite: '(unknown suite)',
        repository: '(unknown)',
        branch: null,
        mode: 'unknown',
        startedAt: at ?? new Date().toISOString(),
        totalScenarios: null,
        finished: false,
        orphaned: false,
        exitCode: null,
        counts: null,
        finishedAt: null,
        lastEventAt: at ?? new Date().toISOString(),
        tag: null,
        session: null,
        command: null,
        eventsLoaded: false,
        scenarios: {},
        lanes: [],
        recycles: [],
        faults: [],
        stalls: [],
        heals: [],
        progress: null,
      }
      runs.value[runId] = run
    }
    return run
  }

  function ensureScenario(run: RunState, uid: string): ScenarioState {
    let scenario = run.scenarios[uid]
    if (!scenario) {
      const slash = uid.indexOf('/')
      scenario = {
        uid,
        feature: slash > 0 ? uid.substring(0, slash) : '',
        scenario: slash > 0 ? uid.substring(slash + 1) : uid,
        status: 'running',
        attempt: 1,
        attempts: null,
        scheduledAttempt: null,
        outcome: null,
        durationMs: null,
        errorMessage: null,
        stackTrace: null,
        retryReason: null,
        steps: [],
        totalSteps: null,
        declaredSteps: [],
        plannedSteps: [],
        touchedTypes: [],
        finishedAt: null,
        state: null,
        workerPublished: false,
        forwarded: false,
        displayName: null,
        parentSpecId: null,
        reports: [],
      }
      run.scenarios[uid] = scenario
    }
    return scenario
  }

  function handleRunStarted(e: RunStarted) {
    const run = ensureRun(e.runId, e.startedAt)
    run.suite = e.suite
    run.repository = e.repository
    run.branch = e.branch
    run.mode = e.mode
    run.startedAt = e.startedAt
    run.totalScenarios = e.totalScenarios
    run.tag = e.tag ?? null
    run.session = e.session ?? null
    run.command = e.command ?? null
    // A run whose start we saw has had every event since: live from here, or the archive's first
    // line in a replay. Either way there is nothing to load for it.
    run.eventsLoaded = true
  }

  /**
   * Seed or refresh the board from the server's summaries (bobcat#784) — one request for the whole
   * board, however many runs it carries, in place of replaying every run's archive. A summary never
   * touches a run's scenarios or whether its events are loaded: it is the card, not the page.
   */
  function applySummaries(summaries: RunSummary[]) {
    for (const s of summaries) {
      const run = shellFor(s.runId, s.startedAt ?? undefined)
      run.suite = s.suite
      run.repository = s.repository
      run.branch = s.branch
      run.mode = s.mode
      if (s.startedAt) run.startedAt = s.startedAt
      run.totalScenarios = s.totalScenarios ?? run.totalScenarios
      run.finished = s.finished
      run.orphaned = s.orphaned
      run.exitCode = s.exitCode
      run.finishedAt = s.finishedAt
      run.tag = s.tag ?? null
      run.session = s.session ?? null
      run.command = s.command ?? null
      if (s.lastEventAt) run.lastEventAt = s.lastEventAt
      if (s.finished && s.passed != null && s.failed != null) {
        run.counts = {
          passed: s.passed,
          failed: s.failed,
          passedOnRetry: s.passedOnRetry ?? 0,
          indeterminate: s.indeterminate ?? 0,
          skipped: s.skipped ?? null,
          acceptanceFailing: s.acceptanceFailing ?? undefined,
        }
      }
    }
    learnRepositories(summaries)
  }

  /** The run's archive has been replayed into the store, or there was nothing to replay. */
  function markEventsLoaded(runId: string) {
    const run = runs.value[runId]
    if (run) run.eventsLoaded = true
  }

  function handleRunHeartbeat(e: RunHeartbeat) {
    ensureRun(e.runId, e.at)
  }

  function handleRunFinished(e: RunFinished) {
    const run = ensureRun(e.runId, e.finishedAt)
    run.finished = true
    run.exitCode = e.exitCode
    run.finishedAt = e.finishedAt
    run.counts = {
      passed: e.passed,
      failed: e.failed,
      passedOnRetry: e.passedOnRetry,
      indeterminate: e.indeterminate,
      skipped: e.skipped ?? null,
      acceptanceFailing: e.acceptanceFailing ?? undefined,
    }
  }

  function handleScenarioStarted(e: ScenarioStarted) {
    const run = ensureRun(e.runId, e.at)
    const scenario = ensureScenario(run, e.uid)
    scenario.workerPublished = true
    scenario.feature = e.feature
    scenario.scenario = e.scenario
    scenario.status = 'running'
    // Assign, never clear (bobcat#946): an older publisher saying nothing is not saying it is no row.
    if (e.parentSpecId) scenario.parentSpecId = e.parentSpecId
    // A supervised retry's worker counts from one, so a scheduled attempt number wins over the
    // one on the wire. Taken as a floor rather than an assignment: a re-announced start
    // (hydration replaying the archive over live state) must not un-know an attempt we already
    // watched happen. Same fold as the server-side RunProjection.
    scenario.attempt = Math.max(e.attempt, scenario.scheduledAttempt ?? 0, scenario.attempt)
    scenario.scheduledAttempt = null
    // Every attempt gets the full reset/begin/end bracket, so the step list
    // starts over — the previous attempt's steps belong to the attempt history,
    // which the report views own, not the live view.
    scenario.steps = []
    // With the steps: a retry that passes sends no logs, and must not show the failed attempt's.
    scenario.logs = []
    scenario.errorMessage = null
    scenario.totalSteps = e.totalSteps ?? null
    // Assign, never clear — mirrors the touchedTypes fold and the C# one: a publisher that says
    // nothing about the narrative is not saying there isn't one.
    if (e.declaredSteps) scenario.declaredSteps = e.declaredSteps
    // The plan (stoat#59), by the same rule.
    if (e.plannedSteps) scenario.plannedSteps = e.plannedSteps
  }

  function handleScenarioFinished(e: ScenarioFinished) {
    const run = ensureRun(e.runId)
    const scenario = ensureScenario(run, e.uid)
    scenario.workerPublished = true
    // A worker reporting "1 attempt" is reporting its own count; a total can never be fewer
    // than the attempts we watched start.
    scenario.attempts = Math.max(e.attempts, scenario.attempt)
    scenario.outcome = e.outcome
    scenario.durationMs = e.durationMs
    scenario.errorMessage = e.errorMessage
    if (e.parentSpecId) scenario.parentSpecId = e.parentSpecId
    // Assign, never append — mirrors the C# fold: hydration replays the same event, and a
    // null (older publisher, nothing recorded) leaves whatever stands.
    if (e.touchedTypes) scenario.touchedTypes = e.touchedTypes
    // The scenario's reports (bobcat#408), by the same rule: the whole list from the one event that
    // carries it, so a replay lands the same grids rather than doubled ones.
    if (e.reports) {
      scenario.reports = e.reports.map((r) => ({
        title: r.title,
        shortTitle: r.shortTitle ?? null,
        columns: [...r.columns],
        cells: [...r.cells],
        suppressedRows: r.suppressedRows ?? 0,
      }))
    }
    scenario.finishedAt = e.at ?? null
    // bobcat#1036: assigned as sent, so a later passing attempt clears the seed a failing one carried
    scenario.historySeeds = (e.historySeeds ?? []).map((s) => ({ rule: s.rule, seed: s.seed }))
    // SpecLog lines (bobcat#547) arrive at the close, latched like reports, and are folded onto
    // the steps they were written in — assigned whole, mirroring the C# fold.
    for (const log of e.logs ?? []) {
      const lines =
        log.suppressed > 0
          ? [...log.lines, log.suppressed === 1 ? '…and 1 more line' : `…and ${log.suppressed} more lines`]
          : [...log.lines]
      if (log.stepId == null) {
        scenario.logs = lines
        continue
      }
      const matches = scenario.steps.filter((s) => s.stepId === log.stepId)
      const step = matches[matches.length - 1]
      if (step) step.logs = lines
    }
    scenario.status =
      e.outcome === 'CleanPass'
        ? 'passed'
        : e.outcome === 'PassOnRetry'
          ? 'passed-on-retry'
          : e.outcome === 'Aborted'
            ? 'aborted'
            : e.outcome === 'AcceptanceFailing'
              ? 'acceptance-failing'
              : 'failed'
  }

  function handleRetryScheduled(e: RetryScheduled) {
    const run = ensureRun(e.runId)
    const scenario = ensureScenario(run, e.uid)
    scenario.status = 'retry-scheduled'
    scenario.retryReason = e.reason
    scenario.scheduledAttempt = e.nextAttempt
  }

  function handleStepStarted(e: StepStarted) {
    const run = ensureRun(e.runId)
    const scenario = ensureScenario(run, e.uid)
    scenario.workerPublished = true
    const step: StepState = {
      stepId: e.stepId,
      kind: e.kind,
      text: e.text,
      status: 'running',
      durationMs: null,
      errorMessage: null,
      stepNumber: e.stepNumber ?? null,
      scenarioElapsedMs: e.scenarioElapsedMs ?? null,
      progress: null,
      declaredStepNumber: e.declaredStepNumber ?? null,
      plannedStepNumber: e.plannedStepNumber ?? null,
      parentStepId: e.parentStepId ?? null,
      values: e.values ?? [],
      ...emptyReport(),
    }
    // A publisher that announced the count on the step rather than the scenario (or whose
    // scenario_started was dropped on backpressure) still tells us how many there are.
    if (e.totalSteps != null && scenario.totalSteps == null) scenario.totalSteps = e.totalSteps
    // Upsert rather than blind push: hydration replays the archived stream over whatever live
    // events already arrived, and a duplicated step_started must not render the step twice.
    //
    // Keyed on stepNumber, NOT stepId (issue #322). stepId is a step TEMPLATE id — the step
    // method's name — and steps repeat within one scenario: `Given {event} occurred` once per
    // arranged event (#259), `And no events for {aggregate} "…"` once per re-pointed stream
    // (#311, #320). Keying on it collapsed every repeat into one row carrying the LAST
    // occurrence's text and the FIRST one's duration, which is not a view of anything. The
    // publisher numbers steps per scenario, so stepNumber is both occurrence-correct and stable
    // across a replay. Fall back to stepId only for a publisher old enough not to send one.
    const existing =
      step.stepNumber != null
        ? scenario.steps.findIndex((s) => s.stepNumber === step.stepNumber)
        : scenario.steps.findIndex((s) => s.stepId === e.stepId)
    if (existing >= 0) scenario.steps[existing] = step
    else scenario.steps.push(step)
  }

  /** A step's report before its step_finished arrives: nothing asked, nothing said. */
  function emptyReport(): Pick<StepState, 'cells' | 'columns' | 'logs' | 'diagnostics' | 'exception'> {
    return { cells: [], columns: [], logs: [], diagnostics: {}, exception: null }
  }

  /**
   * The step a finish or a progress belongs to. step_finished carries no stepNumber, so the
   * occurrence is resolved the same way the server's projection resolves it: the first one of
   * that stepId still running, since steps are appended in order and finish in order. The
   * fallback keeps a late or replayed event landing somewhere rather than vanishing.
   */
  function occurrenceOf(scenario: ScenarioState, stepId: string): StepState | undefined {
    const running = scenario.steps.find((s) => s.stepId === stepId && s.status === 'running')
    if (running) return running
    const matches = scenario.steps.filter((s) => s.stepId === stepId)
    return matches.length > 0 ? matches[matches.length - 1] : undefined
  }

  function handleStepFinished(e: StepFinished) {
    const run = ensureRun(e.runId)
    const scenario = ensureScenario(run, e.uid)
    const step = occurrenceOf(scenario, e.stepId)
    if (!step) return
    step.status = stepStatusOf(e.status)
    step.durationMs = e.durationMs
    step.errorMessage = e.errorMessage
    // The step's own report (stoat#58, #60), assigned whole from the one event that carries it —
    // a replayed finish lands the same report, never a doubled one.
    step.cells = e.cells ?? []
    step.columns = e.columns ?? []
    step.logs = e.logs ?? []
    step.diagnostics = e.diagnostics ?? {}
    step.exception =
      e.exceptionType == null && e.stackTrace == null
        ? null
        : {
            type: e.exceptionType ?? null,
            message: e.errorMessage,
            frames: e.stackFrames ?? [],
            hiddenFrames: e.hiddenStackFrames ?? 0,
            stackTrace: e.stackTrace ?? null,
          }
    // Interim progress describes a step in flight; once it has a verdict the "row 140 of
    // 200" or "waiting… attempt 7" would be stale.
    step.progress = null
  }

  /**
   * Interim progress for a running step — latest wins. A step_progress that outruns its
   * step_started (or whose step_started was dropped) is not an error: the step is
   * synthesized as running so the progress still lands somewhere visible.
   */
  function handleStepProgress(e: StepProgress) {
    const run = ensureRun(e.runId)
    const scenario = ensureScenario(run, e.uid)
    let step = occurrenceOf(scenario, e.stepId)
    if (!step) {
      step = {
        stepId: e.stepId,
        kind: '',
        text: '',
        status: 'running',
        durationMs: null,
        errorMessage: null,
        stepNumber: null,
        scenarioElapsedMs: null,
        progress: null,
        declaredStepNumber: null,
        plannedStepNumber: null,
        parentStepId: null,
        values: [],
        ...emptyReport(),
      }
      scenario.steps.push(step)
    }
    // A finished step ignores late progress — hydration can replay a step_progress after the
    // step_finished that already superseded it.
    if (step.status !== 'running') return
    step.progress = {
      message: e.message,
      row: e.row,
      totalRows: e.totalRows,
      elapsedMs: e.elapsedMs,
      // A progress that says nothing about cells keeps the ones already shown: "no cells in this
      // update" is not "the step took its comparisons back".
      cells: e.cells ?? step.progress?.cells ?? [],
    }
  }

  /**
   * The scenarios a lane's worker is running right now — the uids of its latest pass joined
   * to their live scenario state. A foreign-framework worker (xUnit, tUnit) streams no
   * scenarios, so for it this is always empty and the lane itself is the whole signal.
   */
  function runningIn(run: RunState, lane: LaneState): ScenarioState[] {
    return lane.uids
      .map((uid) => run.scenarios[uid])
      .filter((s): s is ScenarioState => s !== undefined && s.status === 'running')
  }

  /** Whether the run has any supervisor topology worth rendering. */
  function hasTopology(run: RunState): boolean {
    return (
      run.lanes.length > 0 || run.recycles.length > 0 || run.faults.length > 0 || run.stalls.length > 0
    )
  }

  function ensureLane(run: RunState, index: number, at: string): LaneState {
    let lane = run.lanes.find((l) => l.lane === index)
    if (!lane) {
      lane = {
        lane: index,
        status: 'running',
        uids: [],
        passes: 0,
        startedAt: at,
        finishedAt: null,
        outcomes: null,
        processId: null,
      }
      run.lanes.push(lane)
      run.lanes.sort((a, b) => a.lane - b.lane)
    }
    return lane
  }

  function handleLaneStarted(e: LaneStarted) {
    const run = ensureRun(e.runId, e.at)
    const lane = ensureLane(run, e.lane, e.at)
    // The supervisor's own clock orders a lane's passes. A start no newer than the one we are
    // already on is a replay — hydration re-announces the archive over live state — and must
    // not count as another pass or reset the lane. Equal means the very same start.
    if (lane.passes > 0 && Date.parse(e.at) <= Date.parse(lane.startedAt)) {
      if (e.at === lane.startedAt) lane.uids = [...e.uids]
      return
    }
    // A new pass: the first, or a same-process retry handed back to the lane the test ran in.
    lane.status = 'running'
    lane.uids = [...e.uids]
    lane.passes += 1
    lane.startedAt = e.at
    lane.finishedAt = null
    lane.outcomes = null
  }

  function handleLaneFinished(e: LaneFinished) {
    const run = ensureRun(e.runId, e.at)
    const lane = ensureLane(run, e.lane, e.at)
    if (lane.passes === 0) lane.passes = 1 // a finish whose start was dropped or never seen
    // A finish older than the pass we are on belongs to an earlier pass — replayed history.
    if (Date.parse(e.at) < Date.parse(lane.startedAt)) return
    lane.status = e.crashed ? 'crashed' : 'finished'
    lane.finishedAt = e.at
    lane.outcomes = e.outcomes
  }

  function handleResourceRecycled(e: ResourceRecycled) {
    const run = ensureRun(e.runId, e.at)
    // Replay guard: the same recycle never lands twice.
    if (run.recycles.some((r) => r.resource === e.resource && r.at === e.at)) return
    run.recycles.push({ resource: e.resource, at: e.at })
  }

  function handleWorkerFaulted(e: WorkerFaulted) {
    const run = ensureRun(e.runId, e.at)
    if (run.faults.some((f) => f.at === e.at && f.lane === e.lane && f.fault === e.fault)) return
    run.faults.push({
      lane: e.lane,
      fault: e.fault,
      exitCode: e.exitCode,
      standardError: e.standardError,
      at: e.at,
    })
  }

  function handleWorkerStarted(e: WorkerStarted) {
    const run = ensureRun(e.runId, e.at)
    // The pid folds onto the lane it belongs to — lane-to-pid correlation (issue #146). A
    // one-test process has no lane slot here; its pid still travels on any test_stalled or
    // worker_faulted it produces. A replacement worker's own start updates the pid.
    if (e.lane !== null && e.processId !== null) {
      ensureLane(run, e.lane, e.at).processId = e.processId
    }
  }

  function handleTestStalled(e: TestStalled) {
    const run = ensureRun(e.runId, e.at)
    // Replay guard: hydration re-announces the archive over live state.
    if (run.stalls.some((s) => s.uid === e.uid && s.at === e.at)) return
    run.stalls.push({
      uid: e.uid,
      displayName: e.displayName,
      inFlightMs: e.inFlightMs,
      lane: e.lane,
      at: e.at,
    })
  }

  function handleTrackHealed(e: TrackHealed) {
    const run = ensureRun(e.runId, e.at)
    // Replay guard: one heal of one track is one entry, however often the archive re-announces it.
    if (run.heals.some((h) => h.track === e.track && h.heal === e.heal)) return
    run.heals.push({
      track: e.track,
      heal: e.heal,
      reason: e.reason,
      cause: e.cause ?? null,
      paceBeforeMs: e.paceBeforeMs,
      paceAfterMs: e.paceAfterMs,
      knownPaceMs: e.knownPaceMs ?? null,
      at: e.at,
    })
  }

  /**
   * The supervisor's forwarding of a worker's live per-test stream (issue #195) — the only
   * per-test progress a run whose workers are not Bobcat runners produces, and what makes a
   * supervised xUnit suite's card move instead of sitting at 0 of 1627 for five minutes.
   *
   * Both handlers stand down for any scenario the worker published itself: that stream is
   * richer (steps, error, evidence, true attempt numbers) and it owns the uid. The guard lives
   * on the scenario rather than the run, so it holds in either arrival order — a forwarded
   * verdict that lands first is overwritten by the worker's own, one that lands second is
   * ignored. Mirrors the server-side RunProjection fold; the two are pinned together by tests
   * on both sides.
   */
  function handleTestStarted(e: TestStarted) {
    const run = ensureRun(e.runId, e.at)
    const scenario = ensureScenario(run, e.uid)
    if (scenario.workerPublished) return
    scenario.forwarded = true
    scenario.displayName = e.displayName
    scenario.scenario = e.displayName
    // A verdict already stamped later than this start belongs to a run of the test we have
    // seen finish — replay, or a worker re-announcing a decided node.
    if (scenario.finishedAt !== null && Date.parse(e.at) <= Date.parse(scenario.finishedAt)) return
    scenario.status = 'running'
    scenario.outcome = null
    scenario.finishedAt = null
    // A retry starts clean: the reason the last attempt failed is not this one's.
    scenario.errorMessage = null
    scenario.stackTrace = null
  }

  function handleTestFinished(e: TestFinished) {
    const run = ensureRun(e.runId, e.at)
    const scenario = ensureScenario(run, e.uid)
    if (scenario.workerPublished) return
    scenario.forwarded = true
    scenario.displayName = e.displayName
    scenario.scenario = e.displayName
    scenario.state = e.state
    scenario.durationMs = e.durationMs
    scenario.finishedAt = e.at
    // The reason (bobcat#825), into the same slot a Bobcat scenario's own message takes, so
    // SpecificationView shows a supervised failure the way it shows a projected one. Optional
    // on the wire — a publisher before 1.0.1 never sends it — so absent reads as none.
    scenario.errorMessage = e.errorMessage ?? null
    scenario.stackTrace = e.stackTrace ?? null
    // Skipped counts as a pass because the supervisor's own WorkerOutcome.Succeeded does, so
    // it is already inside the passed figure the terminal run_finished carries; calling it
    // anything else would leave the progress bar and the final counts disagreeing. An
    // unrecognised state is a failure rather than a drop — a test that reached some terminal
    // state is done, and not counting it would stall the bar this issue exists to unstick.
    const passed = e.state === 'Passed' || e.state === 'Skipped'
    scenario.outcome = passed ? 'CleanPass' : 'Failed'
    scenario.status = passed ? 'passed' : 'failed'
  }

  function handleRunProgress(e: RunProgress) {
    const run = ensureRun(e.runId, e.at)
    // Latest wins, and a replayed older heartbeat never rolls progress backwards — the
    // supervisor's elapsed clock orders them without trusting arrival order.
    if (run.progress && e.elapsedMs < run.progress.elapsedMs) return
    run.progress = {
      elapsedMs: e.elapsedMs,
      completed: e.completed,
      total: e.total,
      inFlight: e.inFlight,
      longestRunningUid: e.longestRunningUid,
      longestRunningDisplayName: e.longestRunningDisplayName,
      longestRunningMs: e.longestRunningMs,
      peakWorkerRssBytes: e.peakWorkerRssBytes,
      at: e.at,
    }
  }

  /** "Eject": drop a finished run from the dashboard. */
  function removeRun(runId: string) {
    delete runs.value[runId]
  }

  /** Bulk eject (issue #197) — the local half of clearing a board in one action. */
  function removeRuns(runIds: Iterable<string>) {
    for (const runId of runIds) delete runs.value[runId]
  }

  /** Server-declared orphan (rehydrated, publisher gone). Cleared by any later run event. */
  function markOrphaned(runId: string) {
    const run = runs.value[runId]
    if (run && !run.finished) run.orphaned = true
  }

  /**
   * The console stopped hearing from the run's publisher (bobcat#784) and pushed the verdict. The
   * card loses its progress bar and gains its Eject; the next event for the run, should the
   * publisher only have been slow, un-orphans it as every event does.
   */
  function handleRunOrphaned(e: RunOrphaned) {
    // A run the board has not heard of is left to the next summary; a shell here would be a card
    // with no suite, no start and no events.
    const run = runs.value[e.runId]
    if (!run) return
    if (e.lastEventAt) run.lastEventAt = e.lastEventAt
    markOrphaned(e.runId)
  }

  /**
   * Reconcile after hydration: drop local runs the server no longer knows (ejected from
   * another browser, or a registry restart that skipped them).
   */
  /**
   * bobcat#798: whether the board's summary (`GET /api/runs`) has been applied at least once, or
   * failed. Until then the board is only what live events have dribbled in, which painted as a
   * partial board — or as "No runs yet" — before the real one arrived.
   */
  const boardLoaded = ref(false)

  function markBoardLoaded() {
    boardLoaded.value = true
  }

  function pruneTo(runIds: string[]) {
    const keep = new Set(runIds)
    for (const runId of Object.keys(runs.value)) {
      if (!keep.has(runId)) delete runs.value[runId]
    }
  }

  return {
    slugByPath,
    learnRepositories,
    repositoryOf,
    runs,
    allRuns,
    activeRuns,
    finishedRuns,
    runsNewestFirst,
    runById,
    progressOf,
    applySummaries,
    markEventsLoaded,
    handleRunOrphaned,
    handleRunStarted,
    handleRunHeartbeat,
    handleRunFinished,
    handleScenarioStarted,
    handleScenarioFinished,
    handleRetryScheduled,
    handleStepStarted,
    handleStepFinished,
    handleStepProgress,
    handleLaneStarted,
    handleLaneFinished,
    handleResourceRecycled,
    handleWorkerFaulted,
    handleWorkerStarted,
    handleTestStalled,
    handleTrackHealed,
    handleTestStarted,
    handleTestFinished,
    handleRunProgress,
    runningIn,
    hasTopology,
    removeRun,
    removeRuns,
    markOrphaned,
    pruneTo,
    boardLoaded,
    markBoardLoaded,
  }
})
