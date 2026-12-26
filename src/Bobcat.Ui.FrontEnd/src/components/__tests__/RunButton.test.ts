import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { relayToStore } from '@/messages/relayToStore'
import RunButton from '../RunButton.vue'
import type { RunnerView } from '@/lib/runners'
import { resetRunMode } from '@/composables/runMode'

/**
 * stoat#78 — the button a person presses to run a spec on a resident runner. What is under test:
 * a missing runner is said plainly with the command that starts one, the runner is chosen with
 * where it is, and the command is followed to the run it caused.
 */
const routerLinkStub = { template: '<a :href="to"><slot /></a>', props: ['to'] }

function runner(overrides: Partial<RunnerView> = {}): RunnerView {
  return {
    runnerId: 'r1', repository: '/code/stoat', repositorySlug: 'JasperFx/stoat', branch: 'main', suite: 'Stoat.Specs',
    lane: 'gherkin', modes: ['cold'], specs: 3, connected: true, status: null, statusDetail: null,
    registeredAt: '', lastSeenAt: '', commands: [], ...overrides,
  }
}

function render(target = { specs: ['F/a'] }, suite: string | null = null, checkout: string | null = null) {
  return mount(RunButton, {
    props: { target, label: 'Run again', suite, checkout },
    // Teleport stubbed, so the dialog renders inside the wrapper and the test needs no `document`.
    global: { stubs: { RouterLink: routerLinkStub, teleport: true } },
  })
}

describe('RunButton', () => {
  let posts: { url: string; body: unknown }[]
  let candidates: RunnerView[]
  let followed: RunnerView | null

  beforeEach(() => {
    setActivePinia(createPinia())
    posts = []
    candidates = []
    followed = null
    localStorage.clear()
    resetRunMode()
    vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
      if (init?.method === 'POST') {
        posts.push({ url, body: JSON.parse(String(init.body)) })
        return Promise.resolve({ ok: true, status: 202, json: () => Promise.resolve({ commandId: 'c1', specs: ['F/a'] }) } as Response)
      }
      const body = url.startsWith('/api/runners/for') ? candidates : followed
      return Promise.resolve({ ok: true, json: () => Promise.resolve(body) } as Response)
    })
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  it('says plainly when no runner can run it, and how to start one', async () => {
    const wrapper = render()
    await wrapper.find('[data-testid="run-button"]').trigger('click')
    await flushPromises()

    const empty = wrapper.find('[data-testid="no-runner"]').text()
    expect(empty).toContain('No runner can run this')
    expect(empty).toContain('bobcat resident <test host>')
    wrapper.unmount()
  })

  // bobcat#652: pressing Run on an earlier run's page for a spec renamed since blamed another suite
  it("says the suite's own runner no longer has a spec renamed since the run, rather than to start one", async () => {
    followed = [runner()] as unknown as RunnerView
    const wrapper = render({ specs: ['F/renamed away'] }, 'Stoat.Specs')
    await wrapper.find('[data-testid="run-button"]').trigger('click')
    await flushPromises()

    const said = wrapper.find('[data-testid="renamed-away"]').text()
    expect(said).toContain("Stoat.Specs's runner no longer has F/renamed away")
    expect(said).toContain('renamed or removed since this run')
    expect(wrapper.text()).not.toContain('bobcat resident <test host>')
    wrapper.unmount()
  })

  it('shows each runner with its repository, branch and why it is not listening', async () => {
    candidates = [runner(), runner({ runnerId: 'r2', repository: '/code/stoat-wt', branch: 'feature', connected: false, status: 'rebuilding' })]
    const wrapper = render()
    await wrapper.find('[data-testid="run-button"]').trigger('click')
    await flushPromises()

    const choices = wrapper.findAll('[data-testid="runner-choice"]').map((c) => c.text())
    expect(choices[0]).toContain('JasperFx/stoat @ main')
    expect(choices[0]).toContain('listening')
    expect(choices[1]).toContain('@ feature')
    expect(choices[1]).toContain('rebuilding')
    expect(choices[1]).toContain('/code/stoat-wt')
    wrapper.unmount()
  })

  it('sends cold to the chosen runner and follows the command to its run from the pushed runner list', async () => {
    candidates = [runner()]
    const wrapper = render()
    await wrapper.find('[data-testid="run-options"]').trigger('click')
    await flushPromises()

    await wrapper.find('[data-testid="run-send"]').trigger('click')
    await flushPromises()
    expect(posts).toEqual([{ url: '/api/runners/r1/commands', body: { specs: ['F/a'], mode: 'cold', by: 'bobcat-ui' } }])
    expect(wrapper.find('[data-testid="run-progress"]').text()).toContain('queued')

    // bobcat#784: the console pushes the runner list as the command moves; nothing is polled.
    const command = { commandId: 'c1', kind: 'run', specs: ['F/a'], mode: 'cold', state: 'sent', reason: null, requestedBy: 'stoat-ui', requestedAt: '', acknowledgedAt: null, runId: null }
    relayToStore({ type: 'runners_changed', data: { runners: [runner({ commands: [command] })] } })
    await flushPromises()
    expect(wrapper.find('[data-testid="run-progress"]').text()).toContain('sent')

    relayToStore({ type: 'runners_changed', data: { runners: [runner({ commands: [{ ...command, state: 'accepted', acknowledgedAt: '', runId: 'run-9' }] })] } })
    await flushPromises()

    expect(wrapper.find('[data-testid="run-progress"]').text()).toContain('running')
    expect(wrapper.find('[data-testid="run-link"]').attributes('href')).toBe('/runs/run-9')

    // The run ends, and the dialog says how: it used to say "running" for as long as it was open.
    relayToStore({ type: 'run_started', data: { runId: 'run-9', suite: 'Stoat.Specs', repository: '/code/stoat', branch: 'main', mode: 'xunit', startedAt: '2026-09-01T12:00:00Z', totalScenarios: 1 } })
    await flushPromises()
    expect(wrapper.find('[data-testid="run-progress"]').text()).toContain('running')
    relayToStore({ type: 'run_finished', data: { runId: 'run-9', exitCode: 1, passed: 0, failed: 1, passedOnRetry: 0, indeterminate: 0, finishedAt: '2026-09-01T12:00:01Z' } })
    await flushPromises()
    expect(wrapper.find('[data-testid="run-progress"]').text()).toContain('1 failed')
    expect(wrapper.find('[data-testid="run-progress"]').text()).not.toContain('running')
    expect(wrapper.find('[data-testid="run-progress"]').attributes('data-failed')).toBe('true')
    wrapper.unmount()
  })

  // bobcat#787: the button says the mode it will send, and remembers the viewer's choice.
  it('shows its mode, and choosing warm in one dialog changes every button at once', async () => {
    candidates = [runner({ modes: ['cold', 'warm'] })]
    const first = render()
    const second = render({ specs: ['F/b'] })
    expect(first.find('[data-testid="run-button"]').text()).toBe('▶ Run again · cold')

    await first.find('[data-testid="run-options"]').trigger('click')
    await flushPromises()
    await first.find('.bm-run-mode .el-radio-button:last-child input').setValue()
    await flushPromises()

    expect(first.find('[data-testid="run-button"]').text()).toBe('▶ Run again · warm')
    expect(second.find('[data-testid="run-button"]').text()).toBe('▶ Run again · warm')
    expect(localStorage.getItem('bobcat.runs.mode')).toBe('warm')

    await first.find('[data-testid="run-send"]').trigger('click')
    await flushPromises()
    expect(posts[0]!.body).toEqual({ specs: ['F/a'], mode: 'warm', by: 'bobcat-ui' })
    first.unmount()
    second.unmount()
  })

  it('beside a runner it knows, the chip says the mode that runner gets', async () => {
    localStorage.setItem('bobcat.runs.mode', 'warm')
    resetRunMode()
    const coldOnly = mount(RunButton, { props: { target: { all: true }, label: 'Run all', modes: ['cold'] }, global: { stubs: { teleport: true } } })
    const both = mount(RunButton, { props: { target: { all: true }, label: 'Run all', modes: ['cold', 'warm'] }, global: { stubs: { teleport: true } } })
    expect(coldOnly.find('[data-testid="run-button"]').text()).toBe('▶ Run all · cold')
    expect(both.find('[data-testid="run-button"]').text()).toBe('▶ Run all · warm')
    coldOnly.unmount()
    both.unmount()
  })

  it('says when warm was asked for but this runner has no warm host, and sends cold', async () => {
    localStorage.setItem('bobcat.runs.mode', 'warm')
    resetRunMode()
    candidates = [runner()]
    const wrapper = render()
    expect(wrapper.find('[data-testid="run-button"]').text()).toBe('▶ Run again · warm')

    await wrapper.find('[data-testid="run-options"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-testid="cold-only"]').text()).toContain('no warm host')

    await wrapper.find('[data-testid="run-send"]').trigger('click')
    await flushPromises()
    expect(posts[0]!.body).toEqual({ specs: ['F/a'], mode: 'cold', by: 'bobcat-ui' })
    wrapper.unmount()
  })

  it('asks for a new runner with a restart, not a run', async () => {
    candidates = [runner()]
    const wrapper = render()
    await wrapper.find('[data-testid="run-options"]').trigger('click')
    await flushPromises()

    await wrapper.find('[data-testid="force-new-runner"]').trigger('click')
    await flushPromises()
    expect(posts.map((p) => p.body)).toEqual([{ restart: true, by: 'bobcat-ui' }])
    wrapper.unmount()
  })

  // One runner that can run it is nothing to choose: it used to be press, confirm, open.
  it('with one runner sends on the press and shows the result beside the button, no dialog', async () => {
    candidates = [runner()]
    const wrapper = render(undefined, null, '/code/stoat/')
    await wrapper.find('[data-testid="run-button"]').trigger('click')
    await flushPromises()
    expect(posts.map((p) => p.body)).toEqual([{ specs: ['F/a'], mode: 'cold', by: 'bobcat-ui' }])
    expect(wrapper.find('[data-testid="run-send"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="run-button"]').attributes('disabled')).toBeDefined()

    const command = { commandId: 'c1', kind: 'run', specs: ['F/a'], mode: 'cold', state: 'accepted', reason: null, requestedBy: 'bobcat-ui', requestedAt: '', acknowledgedAt: '', runId: 'run-9' }
    relayToStore({ type: 'runners_changed', data: { runners: [runner({ commands: [command] })] } })
    relayToStore({ type: 'run_started', data: { runId: 'run-9', suite: 'Stoat.Specs', repository: '/code/stoat', branch: 'main', mode: 'xunit', startedAt: '2026-09-01T12:00:00Z', totalScenarios: 1 } })
    await flushPromises()
    expect(wrapper.emitted('started')).toEqual([['run-9']])
    expect(wrapper.find('[data-testid="run-inline"]').text()).toContain('running')

    relayToStore({ type: 'scenario_started', data: { runId: 'run-9', uid: 'F/a', feature: 'F', scenario: 'a', attempt: 1, at: '2026-09-01T12:00:00Z' } })
    relayToStore({ type: 'run_finished', data: { runId: 'run-9', exitCode: 0, passed: 1, failed: 0, passedOnRetry: 0, indeterminate: 0, finishedAt: '2026-09-01T12:00:01Z' } })
    await flushPromises()
    expect(wrapper.find('[data-testid="run-inline"]').text()).toContain('1 passed')
    expect(wrapper.find('[data-testid="run-inline-link"]').attributes('href')).toBe('/runs/run-9/specs/F%2Fa')
    expect(wrapper.find('[data-testid="run-button"]').attributes('disabled')).toBeUndefined()
    wrapper.unmount()
  })

  it.each([
    ['the only runner is in another checkout than the run on the page', () => [runner()], '/code/stoat-wt'],
    ['two runners could run it', () => [runner(), runner({ runnerId: 'r2', repository: '/code/stoat-wt' })], null],
    ['the only runner cannot take a command', () => [runner({ connected: false, status: 'exited' })], null],
  ])('asks, and sends nothing, when %s', async (_why, found, checkout) => {
    candidates = found()
    const wrapper = render(undefined, null, checkout)
    await wrapper.find('[data-testid="run-button"]').trigger('click')
    await flushPromises()
    expect(posts).toEqual([])
    expect(wrapper.findAll('[data-testid="runner-choice"]')).toHaveLength(candidates.length)
    wrapper.unmount()
  })
})
