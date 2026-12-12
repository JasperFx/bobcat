// Spike (see findings.md): a vitest Reporter that publishes a run to the Bobcat monitor wire, so a
// vitest suite shows on `bobcat ui` or critterstack (which composes Bobcat.Ui on the same port) the
// way a supervised .NET suite does. It mirrors src/Bobcat/Monitoring/MonitorPublisher.cs and
// SupervisorRunPublisher.cs; the wire records it writes are src/Bobcat/Monitoring/MonitorEvents.cs.
//
// Invariant carried over: a run is never slowed or failed by the monitor. Every network call is
// bounded, every failure is swallowed, and nothing here throws into vitest.

import { randomUUID } from 'node:crypto';
import { existsSync, readFileSync, statSync } from 'node:fs';
import { basename, dirname, join, resolve } from 'node:path';
import type { Reporter, TestCase, TestModule, TestRunEndReason, TestSpecification, Vitest } from 'vitest/node';

export interface BobcatReporterOptions {
  /** Report (never act on) a test in flight longer than this. Off when unset. BOBCAT_STALL_MS works too. */
  stallMs?: number;
}

type WireEvent = { type: string; runId: string } & Record<string, unknown>;

// MonitorPublisher's numbers.
const defaultUrl = 'http://localhost:5525';
const defaultProbeMs = 250;
const expectedProbeMs = 5000;
const channelCapacity = 2000;
const maxBatchSize = 200;
const failuresBeforeGivingUp = 3;
const flushCeilingMs = 2000;
// WireStackTrace's numbers.
const stackMaxLines = 40;
const stackMaxChars = 4096;
const truncationMarker = '… (truncated)';
// SupervisorRunPublisher posts run_progress at most once a second as counts change (bobcat#767).
const progressCadenceMs = 1000;

/** One console. A target owns its queue, so an unreachable one cannot cost another an event. */
class Target {
  private queue: WireEvent[] = [];
  private failures = 0;
  private sending: Promise<void> | null = null;
  dropped = 0;

  constructor(readonly url: string) {}

  post(event: WireEvent) {
    if (this.failures >= failuresBeforeGivingUp) return;
    if (this.queue.length >= channelCapacity) {
      this.dropped++;
      return;
    }
    this.queue.push(event);
    this.pump();
  }

  /** The run bracket's two ends are never dropped under backpressure. */
  postTerminal(event: WireEvent) {
    if (this.failures >= failuresBeforeGivingUp) return;
    if (event.type === 'run_finished' && this.dropped > 0) event = { ...event, droppedEvents: this.dropped };
    this.queue.push(event);
    this.pump();
  }

  private pump() {
    if (this.sending) return;
    this.sending = (async () => {
      while (this.queue.length > 0 && this.failures < failuresBeforeGivingUp) {
        const batch = this.queue.splice(0, maxBatchSize);
        try {
          const response = await fetch(new URL('/api/ingest', this.url), {
            method: 'POST',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify({ events: batch }),
            signal: AbortSignal.timeout(5000),
          });
          this.failures = response.ok ? 0 : this.failures + 1;
        } catch {
          this.failures++;
        }
      }
      this.sending = null;
    })();
  }

  async flush(ceilingMs: number) {
    const deadline = Date.now() + ceilingMs;
    while ((this.sending || this.queue.length > 0) && Date.now() < deadline) {
      await Promise.race([this.sending ?? Promise.resolve(), sleep(50)]);
    }
  }
}

function sleep(ms: number) {
  return new Promise<void>((r) => setTimeout(r, ms).unref?.());
}

/** BOBCAT_MONITOR_URL is a list (bobcat#530): comma or semicolon separated, de-duplicated. */
export function parseUrls(value: string | undefined): string[] {
  const seen = new Set<string>();
  for (const raw of (value || defaultUrl).split(/[,;]/)) {
    const entry = raw.trim();
    if (!entry) continue;
    try {
      seen.add(new URL(entry).origin);
    } catch {
      /* an unreadable entry is no target */
    }
  }
  return [...seen];
}

async function probe(url: string, timeoutMs: number): Promise<boolean> {
  try {
    const response = await fetch(new URL('/api/ping', url), { signal: AbortSignal.timeout(timeoutMs) });
    return response.ok;
  } catch {
    return false;
  }
}

/** The checkout and branch, read from files the way GitInfo.Discover does — never a git process. */
export function gitInfo(start: string): { repository: string; branch: string | null } | null {
  let dir = resolve(start);
  for (;;) {
    const dotGit = join(dir, '.git');
    if (existsSync(dotGit)) {
      let gitDir = dotGit;
      if (statSync(dotGit).isFile()) {
        const text = readFileSync(dotGit, 'utf8').trim();
        if (!text.startsWith('gitdir:')) return { repository: dir, branch: null };
        gitDir = resolve(dir, text.slice('gitdir:'.length).trim());
      }
      try {
        const head = readFileSync(join(gitDir, 'HEAD'), 'utf8').trim();
        const branch = head.startsWith('ref: refs/heads/') ? head.slice('ref: refs/heads/'.length) : head.slice(0, 7);
        return { repository: dir, branch };
      } catch {
        return { repository: dir, branch: null };
      }
    }
    const parent = dirname(dir);
    if (parent === dir) return null;
    dir = parent;
  }
}

function suiteName(root: string): string {
  try {
    const pkg = JSON.parse(readFileSync(join(root, 'package.json'), 'utf8'));
    if (typeof pkg.name === 'string' && pkg.name) return pkg.name;
  } catch {
    /* fall through */
  }
  return basename(root);
}

function isGuid(value: string | undefined): value is string {
  return !!value && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
}

/** BOBCAT_RUN_COMMAND_FILE wins over BOBCAT_RUN_COMMAND (#402); every failure falls back. */
function runCommand(): string | null {
  const file = process.env.BOBCAT_RUN_COMMAND_FILE;
  if (file) {
    try {
      const text = readFileSync(file, 'utf8').trim();
      if (text) return text;
    } catch {
      /* fall back */
    }
  }
  return process.env.BOBCAT_RUN_COMMAND || null;
}

/** WireStackTrace.Cap: the first 40 lines or 4 KB, ending in a marker line — never a silent cut. */
export function capStack(stack: string | undefined): string | null {
  if (!stack) return null;
  const lines = stack.split(/\r?\n/);
  let text = lines.slice(0, stackMaxLines).join('\n');
  let cut = lines.length > stackMaxLines;
  if (text.length > stackMaxChars) {
    text = text.slice(0, stackMaxChars);
    cut = true;
  }
  return cut ? `${text}\n${truncationMarker}` : text;
}

/**
 * The wire's State is the framework's word, but the receiver (Bobcat.Ui ForeignTestOutcome.From)
 * compares it CASE-SENSITIVELY against MTP's spelling: "Passed" or "Skipped" is a pass, anything
 * else is Failed. vitest's own lower-case "passed" would paint every passing test red.
 */
export function wireState(testCase: TestCase): string {
  switch (testCase.result().state) {
    case 'passed':
      return 'Passed';
    case 'skipped':
      return 'Skipped';
    case 'failed':
      return 'Failed';
    default:
      return 'Cancelled'; // still pending at its result: the run was interrupted under it
  }
}

interface InFlight {
  displayName: string;
  startedAt: number;
  stalledReported: boolean;
}

export default class BobcatReporter implements Reporter {
  private vitest!: Vitest;
  private targets: Target[] = [];
  private runId = '';
  private startedAt = 0;
  private ownsBracket = true;
  private stallMs: number | undefined;
  private ticker: ReturnType<typeof setInterval> | undefined;
  private lastProgressAt = 0;
  private lastFailed = 0;

  private total = 0;
  private inFlight = new Map<string, InFlight>();
  private passed = 0;
  private failed = 0;
  private skipped = 0;
  private passedOnRetry = 0;
  private retried = 0;

  constructor(private readonly options: BobcatReporterOptions = {}) {}

  onInit(vitest: Vitest) {
    this.vitest = vitest;
    const env = Number(process.env.BOBCAT_STALL_MS);
    this.stallMs = this.options.stallMs ?? (Number.isFinite(env) && env > 0 ? env : undefined);
  }

  async onTestRunStart(_specifications: ReadonlyArray<TestSpecification>) {
    this.reset();
    const killSwitch = (process.env.BOBCAT_MONITOR ?? '').trim().toLowerCase();
    if (['0', 'off', 'false'].includes(killSwitch)) return;
    const expected = ['1', 'on', 'true'].includes(killSwitch);

    const urls = parseUrls(process.env.BOBCAT_MONITOR_URL);
    const answered = await Promise.all(urls.map((u) => probe(u, expected ? expectedProbeMs : defaultProbeMs)));
    this.targets = urls.filter((_, i) => answered[i]).map((u) => new Target(u));
    if (this.targets.length === 0) return;

    const pinned = process.env.BOBCAT_RUN_ID;
    this.runId = isGuid(pinned) ? pinned : randomUUID();
    this.ownsBracket = !process.env.BOBCAT_RUN_OWNER;
    this.startedAt = Date.now();

    const root = this.vitest.config.root;
    const git = gitInfo(root);
    const command = runCommand();
    if (this.ownsBracket) {
      this.terminal({
        type: 'run_started',
        suite: suiteName(root),
        repository: git?.repository ?? root,
        branch: git?.branch ?? null,
        mode: 'vitest',
        startedAt: new Date(this.startedAt).toISOString(),
        // Only files are known here; the test count arrives as modules are collected (run_progress.total).
        totalScenarios: null,
        tag: process.env.BOBCAT_RUN_TAG || null,
        // A commanded run reports no session (#401).
        session: command ? null : process.env.CLAUDE_CODE_SESSION_ID || null,
        command,
      });
    }

    this.ticker = setInterval(() => this.tick(), progressCadenceMs);
    this.ticker.unref?.();
  }

  onTestModuleCollected(testModule: TestModule) {
    if (!this.publishing) return;
    for (const _ of testModule.children.allTests()) this.total++;
    this.progress(false);
  }

  onTestCaseReady(testCase: TestCase) {
    if (!this.publishing) return;
    this.inFlight.set(testCase.id, { displayName: testCase.fullName, startedAt: Date.now(), stalledReported: false });
    this.post({
      type: 'test_started',
      uid: testCase.id,
      displayName: testCase.fullName,
      lane: null,
      at: new Date().toISOString(),
      specId: null,
    });
  }

  onTestCaseResult(testCase: TestCase) {
    if (!this.publishing) return;
    this.inFlight.delete(testCase.id);
    const result = testCase.result();
    const diagnostic = testCase.diagnostic();
    const state = wireState(testCase);

    if (diagnostic && diagnostic.retryCount > 0) this.retried++;
    if (state === 'Passed') {
      // Pass-on-retry is never folded into a clean pass.
      if (diagnostic?.flaky) this.passedOnRetry++;
      else this.passed++;
    } else if (state === 'Skipped') this.skipped++;
    else this.failed++;

    const error = result.state === 'failed' ? result.errors[0] : undefined;
    this.post({
      type: 'test_finished',
      uid: testCase.id,
      displayName: testCase.fullName,
      state,
      // Unmeasured is never zero: a skipped test has no diagnostic.
      durationMs: diagnostic ? Math.round(diagnostic.duration) : null,
      lane: null,
      at: new Date().toISOString(),
      specId: null,
      errorMessage: error ? (error.name ? `${error.name}: ${error.message}` : error.message) : null,
      stackTrace: error ? capStack(error.stack) : null,
    });
    this.progress(this.failed !== this.lastFailed);
  }

  async onTestRunEnd(
    _modules: ReadonlyArray<TestModule>,
    unhandledErrors: ReadonlyArray<unknown>,
    reason: TestRunEndReason,
  ) {
    if (!this.publishing) return;
    if (this.ticker) clearInterval(this.ticker);
    this.progress(true);

    if (this.ownsBracket) {
      this.terminal({
        type: 'run_finished',
        // vitest hands a reason, not an exit code; it exits 1 on a failure, unhandled errors included.
        exitCode: reason === 'passed' && unhandledErrors.length === 0 ? 0 : 1,
        passed: this.passed,
        failed: this.failed,
        passedOnRetry: this.passedOnRetry,
        // A test still in flight when the run ended never reached a verdict: silence is not one.
        indeterminate: this.inFlight.size,
        finishedAt: new Date().toISOString(),
        skipped: this.skipped,
      });
    }
    await Promise.all(this.targets.map((t) => t.flush(flushCeilingMs)));
  }

  private get publishing() {
    return this.targets.length > 0;
  }

  private reset() {
    if (this.ticker) clearInterval(this.ticker);
    this.ticker = undefined;
    this.targets = [];
    this.total = this.passed = this.failed = this.skipped = this.passedOnRetry = this.retried = 0;
    this.lastFailed = 0;
    this.lastProgressAt = 0;
    this.inFlight.clear();
  }

  private tick() {
    if (this.stallMs) {
      const now = Date.now();
      for (const [uid, test] of this.inFlight) {
        if (test.stalledReported || now - test.startedAt < this.stallMs) continue;
        test.stalledReported = true; // once per attempt (#145)
        this.post({
          type: 'test_stalled',
          uid,
          displayName: test.displayName,
          inFlightMs: now - test.startedAt,
          lane: null,
          processId: null,
          at: new Date(now).toISOString(),
        });
      }
    }
    this.progress(true);
  }

  private progress(force: boolean) {
    const now = Date.now();
    if (!force && now - this.lastProgressAt < progressCadenceMs) return;
    this.lastProgressAt = now;
    this.lastFailed = this.failed;

    let longest: [string, InFlight] | undefined;
    for (const entry of this.inFlight) if (!longest || entry[1].startedAt < longest[1].startedAt) longest = entry;

    const completed = this.passed + this.passedOnRetry + this.failed + this.skipped;
    this.post({
      type: 'run_progress',
      elapsedMs: now - this.startedAt,
      completed,
      total: Math.max(this.total, completed),
      inFlight: this.inFlight.size,
      longestRunningUid: longest?.[0] ?? null,
      longestRunningDisplayName: longest?.[1].displayName ?? null,
      longestRunningMs: longest ? now - longest[1].startedAt : null,
      peakWorkerRssBytes: null,
      at: new Date(now).toISOString(),
      passed: this.passed + this.passedOnRetry,
      failed: this.failed,
      retried: this.retried,
      workersBusy: null,
    });
  }

  private post(event: Record<string, unknown> & { type: string }) {
    const full = { ...event, runId: this.runId } as WireEvent;
    for (const t of this.targets) t.post(full);
  }

  private terminal(event: Record<string, unknown> & { type: string }) {
    const full = { ...event, runId: this.runId } as WireEvent;
    for (const t of this.targets) t.postTerminal(full);
  }
}
