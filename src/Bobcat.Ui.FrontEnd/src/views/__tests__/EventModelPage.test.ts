import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import type { EventModelDescriptor } from '@jasperfx/event-model-vue'
import EventModelPage from '../EventModelPage.vue'
import { useEventModelStore } from '@/stores/event-model-store'
import { useRunsStore } from '@/stores/runs-store'

/**
 * The page around the shared renderer (issue #108): descriptor in, slice colouring from run
 * evidence, and the drill-down drawer with the bound scenarios' step results. The renderer's
 * own layout is pinned in @jasperfx/event-model-vue's specs — here we test only the page's
 * wiring of it.
 */
const RUN = '11111111-1111-1111-1111-111111111108'

function descriptor(): EventModelDescriptor {
  return {
    name: 'Wallets',
    slices: [
      {
        name: 'CreditWallet',
        pattern: 'Command',
        elements: [
          {
            id: 'CreditWallet/Command/Wallets.CreditWallet',
            kind: 'Command',
            lane: 'Command',
            label: 'CreditWallet',
            type: { name: 'CreditWallet', fullName: 'Wallets.CreditWallet' },
          },
        ],
        edges: [],
        specifications: [{ identity: 'Wallet/Crediting a wallet', resolvedTypes: [] }],
      },
    ],
  }
}

/**
 * A dcb.events-shaped command (jasperfx#1297) with the structure (jasperfx#1298) and field (jasperfx#1299)
 * members: what Bobcat 1.2.0's importer pushes for a Playground model or a typed EM Spec board.
 */
function coursesDescriptor(): EventModelDescriptor {
  const type = (name: string) => ({ name, fullName: `Courses.${name}` })
  return {
    name: 'Courses',
    tags: [{ name: 'courseId' }, { name: 'studentId' }],
    shapes: [
      {
        type: type('StudentSubscribed'),
        fields: [
          { name: 'CourseId', type: type('String'), tag: 'courseId' },
          { name: 'Seat', type: type('Int32') },
        ],
      },
    ],
    incompleteInformation: [
      {
        origin: 'IncompleteInformation',
        text: 'StudentSubscribed.Seat comes from nowhere the model can see',
        sliceName: 'SubscribeStudent',
        field: 'StudentSubscribed.Seat',
      },
    ],
    slices: [
      {
        name: 'SubscribeStudent',
        pattern: 'Command',
        description: 'A student takes a seat on a course.',
        screen: 'Course catalogue',
        actor: { name: 'Student', requiredRoles: ['student'] },
        eventTags: [{ event: type('StudentSubscribed'), tags: ['courseId', 'studentId'] }],
        reads: [{ kind: 'Projection', type: type('CourseCapacity'), tag: 'courseId', member: 'CourseId' }],
        untaggedProjections: [type('TotalCourses')],
        rejectionReasons: ['Course is full'],
        elements: [
          { id: 'SubscribeStudent/Command', kind: 'Command', lane: 'Command', label: 'SubscribeStudent', type: type('SubscribeStudent') },
          { id: 'SubscribeStudent/Event', kind: 'Event', lane: 'EventStream', label: 'StudentSubscribed', type: type('StudentSubscribed') },
        ],
        edges: [{ fromId: 'SubscribeStudent/Command', toId: 'SubscribeStudent/Event' }],
        specifications: [
          {
            identity: 'Subscribing/an archived course refuses',
            resolvedTypes: [],
            // jasperfx#1300: the example the specification states, as Bobcat 1.2's import or generator pushes it.
            body: {
              status: 'Normal',
              givenEvents: [{ event: 'CourseArchived', values: { CourseId: 'c-1' }, stream: 'Course' }],
              act: { kind: 'MessageReceived', subject: 'SubscribeStudent', values: { CourseId: 'c-1', StudentId: 's-9' } },
              outcomes: [{ kind: 'Refusal', reason: 'Course is archived', refusalKind: 'Refused' }],
            },
          },
        ],
        hotspots: [
          {
            origin: 'UndeclaredRejection',
            text: 'Course is archived',
            specificationIdentity: 'Subscribing/an archived course refuses',
          },
        ],
      },
      {
        name: 'RemindStudents',
        pattern: 'Automation',
        triggerKind: 'JobScheduler',
        schedule: { kind: 'Cron', cron: '0 9 * * MON' },
        elements: [],
        edges: [],
        specifications: [],
      },
    ],
  }
}

function seedStores() {
  const model = useEventModelStore()
  model.descriptor = descriptor()
  model.status = 'loaded'

  const runs = useRunsStore()
  runs.handleRunStarted({
    runId: RUN,
    suite: 'Wallets',
    repository: '/repo',
    branch: 'main',
    mode: 'in-process',
    startedAt: '2026-08-24T10:00:00Z',
    totalScenarios: 1,
    tag: null,
  })
  runs.handleScenarioStarted({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    feature: 'Wallet',
    scenario: 'Crediting a wallet',
    attempt: 1,
    at: '2026-08-24T10:00:01Z',
  })
  runs.handleStepStarted({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    stepId: 's1',
    kind: 'When',
    text: 'CreditWallet is received',
  })
  runs.handleStepFinished({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    stepId: 's1',
    status: 'success',
    durationMs: 12,
    errorMessage: null,
  })
  runs.handleScenarioFinished({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    outcome: 'CleanPass',
    attempts: 1,
    durationMs: 40,
    errorMessage: null,
    touchedTypes: [
      { name: 'CreditWallet', fullName: 'Wallets.CreditWallet', assemblyName: 'W' },
      { name: 'WalletSummary', fullName: 'Wallets.WalletSummary', assemblyName: 'W' },
    ],
    at: '2026-08-24T10:00:02Z',
  })
}

// el-drawer teleports its overlay to the body; stubbing the teleport keeps the drawer's
// content inside the wrapper, so assertions never need DOM globals (the vitest tsconfig
// deliberately clears "lib"). ElSelect's popper cannot survive that stubbing (it recursively
// re-renders), and the run picker is not what these cases assert — so it is stubbed out.
//
// A real (memory) router, not a stub: #296 has the page mirror the canvas viewport into the route
// query, and a stubbed `$route` could not tell us whether a link actually round-trips.
let router: Router

async function mountPage(query: Record<string, string> = {}) {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/event-model', name: 'event-model', component: EventModelPage }],
  })
  await router.push({ path: '/event-model', query })
  await router.isReady()

  return mount(EventModelPage, {
    global: {
      plugins: [router],
      stubs: { teleport: true, ElSelect: true, ElOption: true },
    },
  })
}

beforeEach(() => {
  setActivePinia(createPinia())
  // The page lists the console's models on mount (bobcat#799). These cases seed the store directly, so
  // the console never answers: a fetch that never settles, rather than one that reaches the network.
  vi.stubGlobal('fetch', vi.fn(() => new Promise(() => {})))
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('EventModelPage', () => {
  it('renders the descriptor through the shared renderer, coloured by run evidence', async () => {
    seedStores()
    const wrapper = await mountPage()

    const slice = wrapper.find('[data-slice="CreditWallet"]')
    expect(slice.exists()).toBe(true)
    // The bound spec passed cleanly in the seeded run, so the slice reads as passed.
    expect(slice.attributes('data-outcome')).toBe('passed')
  })

  it('loads a run that finished before the page opened before colouring by it (bobcat#809)', async () => {
    // The board's one request seeds a finished run as a summary with no scenarios; its events are
    // loaded only when something asks. The canvas has to ask, or every slice reads "not run".
    const model = useEventModelStore()
    model.descriptor = descriptor()
    model.status = 'loaded'
    useRunsStore().applySummaries([
      {
        runId: RUN, suite: 'Wallets', repository: '/repo', branch: 'main', mode: 'in-process', finished: true,
        orphaned: false, exitCode: 0, scenarios: 1, startedAt: '2026-08-24T10:00:00Z', finishedAt: '2026-08-24T10:00:03Z',
        passed: 1, failed: 0,
      },
    ])

    const archive = [
      { type: 'run_started', runId: RUN, suite: 'Wallets', repository: '/repo', branch: 'main', mode: 'in-process', startedAt: '2026-08-24T10:00:00Z', totalScenarios: 1 },
      { type: 'scenario_started', runId: RUN, uid: 'Wallet/Crediting a wallet', feature: 'Wallet', scenario: 'Crediting a wallet', attempt: 1, at: '2026-08-24T10:00:01Z' },
      { type: 'scenario_finished', runId: RUN, uid: 'Wallet/Crediting a wallet', outcome: 'CleanPass', attempts: 1, durationMs: 40, errorMessage: null, at: '2026-08-24T10:00:02Z' },
    ]
    const requests: string[] = []
    vi.stubGlobal('fetch', vi.fn((url: string) => {
      requests.push(url)
      if (url.startsWith(`/api/runs/${RUN}/export`)) {
        return Promise.resolve({ ok: true, text: () => Promise.resolve(archive.map((e) => JSON.stringify(e)).join('\n')) } as Response)
      }
      return new Promise(() => {})
    }))

    const wrapper = await mountPage()
    // Until the run's events arrive the canvas is uncoloured, not "not run".
    expect(wrapper.find('[data-slice="CreditWallet"]').attributes('data-outcome')).not.toBe('notRun')

    await flushPromises()
    expect(requests).toContain(`/api/runs/${RUN}/export?format=ndjson`)
    expect(wrapper.find('[data-slice="CreditWallet"]').attributes('data-outcome')).toBe('passed')
  })

  it('clicking the slice opens its bound scenarios with step results and drift', async () => {
    seedStores()
    const wrapper = await mountPage()

    await wrapper.find('.em-slice-name').trigger('click')

    const drilldown = wrapper.find('[data-testid="slice-drilldown"]')
    expect(drilldown.exists()).toBe(true)
    expect(drilldown.text()).toContain('Wallet/Crediting a wallet')
    expect(wrapper.find('[data-testid="spec-verdict"]').text()).toContain('CleanPass')
    expect(drilldown.text()).toContain('CreditWallet is received')
    // Bound by identity alone (no body, jasperfx#1300): nothing stated, so no example lines.
    expect(drilldown.find('[data-testid="spec-example"]').exists()).toBe(false)
    // WalletSummary was touched but is not declared by the slice — the drift call-out.
    expect(wrapper.find('[data-testid="undeclared-touches"]').text()).toContain('1 touched type(s)')
  })

  it('draws a Query slice and labels it a read, with the roles its pattern rules out', async () => {
    // Wolverine 6.50's read-only GET (jasperfx#1003), here one that appends an event anyway.
    const model = useEventModelStore()
    model.descriptor = {
      name: 'Wallets',
      slices: [
        {
          name: 'GetWallet',
          pattern: 'Query',
          elements: [],
          edges: [],
          specifications: [],
          patternViolations: [
            { origin: 'PatternViolation', role: 'EmittedEvents', text: 'Query slice GetWallet emits WalletRead' },
          ],
        },
      ],
    }
    model.status = 'loaded'
    const wrapper = await mountPage()

    expect(wrapper.find('[data-slice="GetWallet"]').exists()).toBe(true)
    await wrapper.find('.em-slice-name').trigger('click')

    const tag = wrapper.find('[data-testid="slice-pattern"]')
    expect(tag.attributes('data-pattern')).toBe('Query')
    expect(tag.text()).toContain('Query — a read, no state change')
    const violations = wrapper.findAll('[data-testid="pattern-violation"]')
    expect(violations).toHaveLength(1)
    expect(violations[0]!.text()).toContain('emits WalletRead')
  })

  it('marks the cards a bound specification touched in the run (the card-badge slot, 0.17.0)', async () => {
    seedStores()
    const model = useEventModelStore()
    // A second card the run never reached, so the badge is seen to be per card and not per slice.
    model.descriptor!.slices![0]!.elements!.push({
      id: 'CreditWallet/Event/Wallets.WalletCredited',
      kind: 'Event',
      lane: 'EventStream',
      label: 'WalletCredited',
      type: { name: 'WalletCredited', fullName: 'Wallets.WalletCredited' },
    })
    const wrapper = await mountPage()

    const badges = wrapper.findAll('[data-testid="touched-badge"]')
    expect(badges).toHaveLength(1)
    expect(badges[0]!.attributes('title')).toContain('Wallet/Crediting a wallet')
    // On the command card, whose type the spec touched; not on the event card, which it did not.
    expect(badges[0]!.element.closest('.em-card')?.getAttribute('data-kind')).toBe('Command')
  })

  it('says so when nothing has been published', async () => {
    const model = useEventModelStore()
    model.status = 'absent'
    expect((await mountPage()).find('[data-testid="event-model-absent"]').exists()).toBe(true)
  })
})

/**
 * Issue #296 — the viewport in the URL. The renderer reports where the reader is; this page is
 * what decides that "where" belongs in the route query, so a link to a part of a 106-slice model
 * can be pasted into a PR.
 */
// The page coalesces URL writes to one per 100ms (`history.replaceState` is rate-limited by
// browsers and a drag reports every scroll frame), so a discrete action after the canvas's
// mount-time report lands on the trailing edge rather than immediately.
async function settleUrl() {
  await new Promise((resolve) => setTimeout(resolve, 160))
  await flushPromises()
}

describe('EventModelPage — viewport in the URL (#296)', () => {
  it('mirrors zoom, offsets, focus and selection into the route query', async () => {
    seedStores()
    const wrapper = await mountPage()

    // Select the slice, then focus it — the two controls the canvas exposes.
    await wrapper.find('.em-slice-name').trigger('click')
    await wrapper.find('[data-testid="focus-selection"]').trigger('click')
    await settleUrl()

    expect(router.currentRoute.value.query.focus).toBe('slice:CreditWallet')
    expect(router.currentRoute.value.query.sel).toBe('slice:CreditWallet')
    expect(router.currentRoute.value.query.z).toBeDefined()
  })

  it('lands on the same view when that URL is reloaded', async () => {
    seedStores()
    const wrapper = await mountPage({ z: '0.55', x: '400', y: '0', focus: 'slice:CreditWallet' })
    await flushPromises()

    // The focus survived the round trip and is on the canvas, not merely in the query bag.
    expect(wrapper.find('[data-testid="event-model-crumbs"]').text()).toContain('CreditWallet')
    expect(wrapper.find('[data-slice="CreditWallet"]').attributes('data-dimmed')).toBeUndefined()
  })

  it('clears a focus out of the URL rather than leaving its crumb there for ever', async () => {
    seedStores()
    const wrapper = await mountPage({ focus: 'slice:CreditWallet' })
    await flushPromises()

    await wrapper.find('[data-testid="focus-clear"]').trigger('click')
    await settleUrl()

    expect(router.currentRoute.value.query.focus).toBeUndefined()
  })

  it('keeps the behaviour view in the URL, and takes it out again for the implementation view', async () => {
    seedStores()
    const wrapper = await mountPage()
    const toggle = () => wrapper.find('[data-testid="implementation-toggle"]')

    // The page starts in the implementation view, the canvas as it always was, and says nothing about it.
    expect(toggle().text()).toBe('Hide implementation')
    await settleUrl()
    expect(router.currentRoute.value.query.view).toBeUndefined()

    await toggle().trigger('click')
    await settleUrl()
    expect(toggle().text()).toBe('Show implementation')
    expect(router.currentRoute.value.query.view).toBe('behaviour')

    await toggle().trigger('click')
    await settleUrl()
    expect(router.currentRoute.value.query.view).toBeUndefined()
  })

  it('opens a link to the behaviour view in the behaviour view', async () => {
    seedStores()
    const wrapper = await mountPage({ view: 'behaviour' })
    await settleUrl()

    expect(wrapper.find('[data-testid="implementation-toggle"]').text()).toBe('Show implementation')
    expect(router.currentRoute.value.query.view).toBe('behaviour')
  })

  it('replaces rather than pushes, so Back does not walk every notch of a zoom', async () => {
    seedStores()
    const wrapper = await mountPage()
    const push = vi.spyOn(router, 'push')

    await wrapper.find('.em-zoom-out').trigger('click')
    await settleUrl()

    expect(router.currentRoute.value.query.z).toBe('0.85')
    expect(push).not.toHaveBeenCalled()
  })

  it('ignores a hand-edited URL rather than landing on a canvas scrolled to NaN', async () => {
    seedStores()
    const wrapper = await mountPage({ z: 'banana', focus: 'lane:Nope' })
    await flushPromises()

    expect(wrapper.find('[data-testid="event-model-crumbs"]').exists()).toBe(false)
    expect(wrapper.find('.em-zoom-level').text()).toBe('100%')
  })
})

/**
 * bobcat#799 — several models on one console. The walkthrough's canvas opened on CritterCrush, pushed 13
 * days earlier from another repository, while every run on the board was BankAccountES: no switcher, and
 * nothing on the header to say the model was stale.
 */
describe('EventModelPage — which model, and where it came from (#799)', () => {
  const day = 24 * 60 * 60 * 1000
  // Half a minute past each mark, so the page's clock (read at mount, a moment before these) still
  // lands in the same bucket.
  const ago = (ms: number) => new Date(Date.now() - ms - 30_000).toISOString()

  const listing = () => ({
    current: 'CritterCrush',
    preferred: 'BankAccount',
    models: [
      {
        name: 'CritterCrush',
        lastPushedAt: ago(13 * day),
        slices: 17,
        hasRunsOnBoard: false,
        sources: [
          {
            source: 'CritterCrush-Specs',
            pushedAt: ago(13 * day),
            pushedAtIsFileTime: true,
            root: null,
            repository: null,
            branch: null,
          },
        ],
      },
      {
        name: 'BankAccount',
        lastPushedAt: ago(10 * 60 * 1000),
        slices: 13,
        hasRunsOnBoard: true,
        sources: [
          {
            source: 'BankAccountES-Tests',
            pushedAt: ago(10 * 60 * 1000),
            pushedAtIsFileTime: false,
            root: '/code/wolverine',
            repository: 'JasperFx/wolverine',
            branch: 'main',
          },
          {
            source: 'default',
            pushedAt: ago(3 * 60 * 60 * 1000),
            pushedAtIsFileTime: false,
            root: '/code/wolverine',
            repository: 'JasperFx/wolverine',
            branch: null,
          },
        ],
      },
    ],
  })

  const named = (name: string): EventModelDescriptor => ({
    name,
    slices: [{ name: `${name}Slice`, pattern: 'Command', elements: [], edges: [], specifications: [] }],
  })

  /** A console holding both models; a GET for any other name is a 404, as the real one answers. */
  function stubConsole() {
    const fetch = vi.fn(async (url: string) => {
      if (url === '/api/event-models') return new Response(JSON.stringify(listing()), { status: 200 })
      const name = new URL(url, 'http://console').searchParams.get('name') ?? 'CritterCrush'
      return ['CritterCrush', 'BankAccount'].includes(name)
        ? new Response(JSON.stringify(named(name)), { status: 200 })
        : new Response(null, { status: 404 })
    })
    vi.stubGlobal('fetch', fetch)
    return fetch
  }

  function modelSwitcher(wrapper: Awaited<ReturnType<typeof mountPage>>) {
    return wrapper
      .findAllComponents({ name: 'ElSelect' })
      .find((c) => c.attributes('data-testid') === 'model-switcher')
  }

  it('opens on the preferred model rather than the one pushed last', async () => {
    const fetch = stubConsole()
    const wrapper = await mountPage()
    await flushPromises()

    expect(fetch).toHaveBeenCalledWith('/api/event-model?name=BankAccount')
    expect(wrapper.find('[data-testid="model-name"]').text()).toContain('BankAccount')
    expect(wrapper.find('[data-slice="BankAccountSlice"]').exists()).toBe(true)
  })

  it('says when each source was last pushed, and from where', async () => {
    stubConsole()
    const wrapper = await mountPage()
    await flushPromises()

    const sources = wrapper.findAll('[data-testid="model-source"]')
    expect(sources.map((s) => s.attributes('data-source'))).toEqual(['BankAccountES-Tests', 'default'])
    expect(sources[0]!.text()).toContain('last pushed 10m ago from JasperFx/wolverine (main)')
    expect(sources[1]!.text()).toContain('last pushed 3h ago from JasperFx/wolverine')
    expect(wrapper.find('[data-testid="model-not-on-board"]').exists()).toBe(false)
  })

  it('a ?model= in the URL wins, and a stale model says it is stale', async () => {
    stubConsole()
    const wrapper = await mountPage({ model: 'CritterCrush' })
    await flushPromises()

    expect(wrapper.find('[data-testid="model-name"]').text()).toContain('CritterCrush')
    const source = wrapper.find('[data-testid="model-source"]')
    // Stored before the console kept push times, so it is the file's write time, and says so.
    expect(source.text()).toContain('last written 13d ago')
    expect(source.text()).not.toContain(' from ')
    expect(wrapper.find('[data-testid="model-not-on-board"]').exists()).toBe(true)
  })

  /** Holds the console's answer for `name` until the returned function is called, so a case can act while it loads. */
  function holdModel(name: string) {
    let release!: () => void
    const answered = new Promise<void>((resolve) => (release = resolve))
    const answer = stubConsole()
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) => {
        if (url === `/api/event-model?name=${name}`) await answered
        return answer(url)
      })
    )
    return release
  }

  // bobcat#925: the page holds URL writes for 100ms and writes the last one from a timer (see the #296 cases).
  // The switching cases run that timer themselves: asserting before it fires was a race, which a loaded
  // machine lost, and what a switch does to a write the timer is holding is the behaviour they pin.
  async function runOutUrlCooldown() {
    vi.advanceTimersByTime(1_000)
    await flushPromises()
  }

  /** The new canvas's own starting place, as it reports it: no focus, no selection, unzoomed. */
  const freshViewport = { z: '1.00', x: '0', y: '0' }

  it('switching models puts the choice in the URL, drops the old viewport, and draws the other one', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    const fetch = stubConsole()
    const wrapper = await mountPage({ focus: 'slice:BankAccountSlice', z: '0.5' })
    await flushPromises()

    const switcher = modelSwitcher(wrapper)
    expect(switcher).toBeDefined()
    switcher!.vm.$emit('update:modelValue', 'CritterCrush')
    await flushPromises()
    await runOutUrlCooldown()

    expect(router.currentRoute.value.query).toEqual({ model: 'CritterCrush', ...freshViewport })
    expect(fetch).toHaveBeenCalledWith('/api/event-model?name=CritterCrush')
    expect(wrapper.find('[data-slice="CritterCrushSlice"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="event-model-crumbs"]').exists()).toBe(false)
  })

  it('keeps the behaviour view across a model switch: it is how the reader reads, not where they were', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    stubConsole()
    const wrapper = await mountPage({ view: 'behaviour', z: '0.5' })
    await flushPromises()

    modelSwitcher(wrapper)!.vm.$emit('update:modelValue', 'CritterCrush')
    await flushPromises()
    await runOutUrlCooldown()

    expect(router.currentRoute.value.query).toEqual({ model: 'CritterCrush', ...freshViewport, view: 'behaviour' })
    expect(wrapper.find('[data-testid="implementation-toggle"]').text()).toBe('Show implementation')
  })

  it('a URL write held from the model being left never lands on the next one (#925)', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    const release = holdModel('CritterCrush')
    // The canvas reports twice on mount: where it starts, then the URL's focus. The second is held.
    const wrapper = await mountPage({ focus: 'slice:BankAccountSlice', z: '0.5' })
    await flushPromises()

    modelSwitcher(wrapper)!.vm.$emit('update:modelValue', 'CritterCrush')
    await flushPromises()
    expect(router.currentRoute.value.query).toEqual({ model: 'CritterCrush' })

    // The held write's time comes while the next model is still loading. Written then, it put
    // BankAccount's focus into CritterCrush's URL, and the CritterCrush canvas drew it.
    await runOutUrlCooldown()
    expect(router.currentRoute.value.query).toEqual({ model: 'CritterCrush' })

    release()
    await flushPromises()
    await runOutUrlCooldown()

    expect(router.currentRoute.value.query).toEqual({ model: 'CritterCrush', ...freshViewport })
    expect(wrapper.find('[data-slice="CritterCrushSlice"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="event-model-crumbs"]').exists()).toBe(false)
  })

  it('the canvas being left is not heard while the next model loads (#925)', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    const release = holdModel('CritterCrush')
    const wrapper = await mountPage()
    await flushPromises()
    await runOutUrlCooldown()

    modelSwitcher(wrapper)!.vm.$emit('update:modelValue', 'CritterCrush')
    await flushPromises()

    // BankAccount's canvas is still on screen until CritterCrush arrives, and the reader zooms it.
    await wrapper.find('.em-zoom-out').trigger('click')
    await runOutUrlCooldown()
    expect(router.currentRoute.value.query).toEqual({ model: 'CritterCrush' })

    release()
    await flushPromises()
    await runOutUrlCooldown()

    expect(router.currentRoute.value.query).toEqual({ model: 'CritterCrush', ...freshViewport })
    expect(wrapper.find('.em-zoom-level').text()).toBe('100%')
  })

  it('offers no switcher when the console holds one model', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) =>
        url === '/api/event-models'
          ? new Response(JSON.stringify({ ...listing(), models: [listing().models[1]] }), { status: 200 })
          : new Response(JSON.stringify(named('BankAccount')), { status: 200 })
      )
    )
    const wrapper = await mountPage()
    await flushPromises()

    expect(modelSwitcher(wrapper)).toBeUndefined()
    expect(wrapper.find('[data-testid="model-provenance"]').exists()).toBe(true)
  })

  it('a URL naming a model the console does not hold says so, and keeps the switcher', async () => {
    stubConsole()
    const wrapper = await mountPage({ model: 'Gone' })
    await flushPromises()

    expect(wrapper.find('[data-testid="event-model-unknown"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="event-model-absent"]').exists()).toBe(false)
    expect(modelSwitcher(wrapper)).toBeDefined()
  })
})

/**
 * bobcat#859 — the round-two descriptor members (jasperfx#1297–#1299) on the canvas and in the drawer. The
 * canvas's own drawing of them is pinned in @jasperfx/event-model-vue 0.18.0; the page's part is that the
 * descriptor reaches it whole, and that the drawer puts the same facts beside the specifications.
 */
describe('EventModelPage — what the slice says of itself (0.18.0)', () => {
  async function openCourses(sliceName: string) {
    const model = useEventModelStore()
    model.descriptor = coursesDescriptor()
    model.status = 'loaded'
    const wrapper = await mountPage()
    await wrapper.find(`[data-slice="${sliceName}"] .em-slice-name`).trigger('click')
    return wrapper
  }

  it('draws a command that reads by tag as a DCB slice, its events with tag chips', async () => {
    const wrapper = await openCourses('SubscribeStudent')

    expect(wrapper.find('[data-slice="SubscribeStudent"]').attributes('data-dcb')).toBe('true')
    const chips = wrapper.findAll('[data-testid="card-tags"] .em-tag')
    expect(chips.map((c) => c.attributes('data-tag'))).toEqual(['courseId', 'studentId'])
    // The boundary panel the renderer puts under the canvas for the selected slice.
    expect(wrapper.find('[data-testid="consistency-boundary"]').exists()).toBe(true)
  })

  it('the drawer says who, through what, and what the command reads and refuses', async () => {
    const wrapper = await openCourses('SubscribeStudent')
    const drilldown = wrapper.find('[data-testid="slice-drilldown"]')

    expect(drilldown.find('[data-testid="slice-description"]').text()).toBe('A student takes a seat on a course.')
    expect(drilldown.find('[data-testid="slice-actor"]').text()).toContain('Student')
    expect(drilldown.find('[data-testid="slice-actor"]').attributes('title')).toBe('Student — requires student')
    expect(drilldown.find('[data-testid="slice-screen"]').text()).toContain('Course catalogue')
    expect(drilldown.find('[data-testid="slice-schedule"]').exists()).toBe(false)

    expect(drilldown.find('[data-testid="dcb-marker"]').exists()).toBe(true)
    const reads = drilldown.findAll('[data-testid="boundary-read"]')
    expect(reads).toHaveLength(1)
    expect(reads[0]!.text()).toBe('reads projection CourseCapacity by courseId from CourseId')
    expect(drilldown.find('[data-testid="boundary-untagged"]').text()).toContain('TotalCourses')
    expect(drilldown.find('[data-testid="slice-refusals"]').text()).toContain('Course is full')
  })

  it('a refusal a specification met that the slice does not declare sits beside that spec', async () => {
    const wrapper = await openCourses('SubscribeStudent')

    // The renderer's own examples strip (0.19.0) stamps the same data-spec on the canvas; the drawer's is wanted.
    const spec = wrapper.find('[data-testid="slice-drilldown"] [data-spec="Subscribing/an archived course refuses"]')
    const undeclared = spec.findAll('[data-testid="undeclared-rejection"]')
    expect(undeclared).toHaveLength(1)
    expect(undeclared[0]!.text()).toContain('Course is archived')
  })

  it("a specification's example is written beside its verdict, in the renderer's own lines", async () => {
    const wrapper = await openCourses('SubscribeStudent')

    // The renderer's own examples strip (0.19.0) stamps the same data-spec on the canvas; the drawer's is wanted.
    const spec = wrapper.find('[data-testid="slice-drilldown"] [data-spec="Subscribing/an archived course refuses"]')
    const steps = spec.findAll('[data-testid="spec-example"] li')
    expect(steps.map((s) => s.attributes('data-keyword'))).toEqual(['given', 'when', 'then'])
    expect(steps[0]!.text()).toContain('CourseArchived')
    expect(steps[0]!.text()).toContain('c-1')
    expect(steps[1]!.text()).toContain('SubscribeStudent')
    expect(steps[2]!.text()).toContain('Course is archived')

    // And the canvas draws the same example in its strip under the lanes (0.19.0), which is why the pin moved: its
    // name in the strip, its lines on its tooltip (a pill since renderer 0.24.0, a block before).
    const strip = wrapper.find('[data-testid="slice-examples"]')
    expect(strip.exists()).toBe(true)
    expect(strip.text()).toContain('an archived course refuses')
    expect(strip.find('[data-spec="Subscribing/an archived course refuses"]').attributes('title')).toContain('Course is archived')
  })

  it("the model's questions about the slice's fields are listed", async () => {
    const wrapper = await openCourses('SubscribeStudent')

    const questions = wrapper.findAll('[data-testid="field-question"]')
    expect(questions).toHaveLength(1)
    expect(questions[0]!.text()).toContain('StudentSubscribed.Seat')
  })

  it('a scheduled automation shows its cadence, and nothing a command would', async () => {
    const wrapper = await openCourses('RemindStudents')
    const drilldown = wrapper.find('[data-testid="slice-drilldown"]')

    expect(drilldown.find('[data-testid="slice-schedule"]').text()).toBe('cron 0 9 * * MON')
    expect(drilldown.find('[data-testid="slice-boundary"]').exists()).toBe(false)
    expect(drilldown.find('[data-testid="slice-refusals"]').exists()).toBe(false)
    expect(drilldown.find('[data-testid="slice-description"]').exists()).toBe(false)
    expect(drilldown.find('[data-testid="field-question"]').exists()).toBe(false)
  })
})

/**
 * jasperfx#1307/#1308 (bobcat#575's JasperFx half) — Example Mapping on a slice and hints marked as guesses.
 * The canvas's own drawing of them is pinned in @jasperfx/event-model-vue 0.20.0; the page's part is that the
 * drawer lists the same rules, questions and guesses beside the specifications, through the renderer's helpers.
 */
describe('EventModelPage — rules, questions and guessed hints (0.20.0)', () => {
  function rulesDescriptor(): EventModelDescriptor {
    const model = descriptor()
    const slice = model.slices![0]!
    slice.specifications = [
      { identity: 'Wallet/Crediting a wallet', resolvedTypes: [], rule: 'A credit raises the balance' },
      { identity: 'Wallet/A negative credit', resolvedTypes: [], rule: 'Credits are positive' },
      { identity: 'Wallet/Crediting twice', resolvedTypes: [] },
    ]
    slice.rules = [{ text: 'A credit raises the balance' }, { text: 'A closed wallet takes no credit' }]
    slice.exampleMap = {
      rules: [
        { text: 'A credit raises the balance', specifications: ['Wallet/Crediting a wallet'], declared: true, hasExamples: true },
        { text: 'A closed wallet takes no credit', specifications: [], declared: true, hasExamples: false },
        { text: 'Credits are positive', specifications: ['Wallet/A negative credit'], declared: false, hasExamples: true },
      ],
      specificationsWithoutRule: ['Wallet/Crediting twice'],
      questions: ['Can a credit be in another currency?'],
      isSplitCandidate: false,
    }
    slice.ruleHotspots = [
      { origin: 'UnclaimedRule', text: 'No example for the rule', rule: 'A closed wallet takes no credit' },
      { origin: 'UndeclaredRule', text: 'Claimed but not declared', rule: 'Credits are positive' },
    ]
    slice.hotspots = [{ origin: 'Prose', text: 'Can a credit be in another currency?', isQuestion: true }]
    slice.inferredHints = [{ role: 'AggregateTypes', value: 'Wallet' }]
    slice.inferredHintHotspots = [{ origin: 'InferredHint', text: 'Wallet is a guess', role: 'AggregateTypes' }]
    return model
  }

  async function openRules() {
    seedStores()
    useEventModelStore().descriptor = rulesDescriptor()
    const wrapper = await mountPage()
    await wrapper.find('[data-slice="CreditWallet"] .em-slice-name').trigger('click')
    return wrapper.find('[data-testid="slice-drilldown"]')
  }

  it('lists each rule with where it stands from the evidence run and what upstream found', async () => {
    const drilldown = await openRules()

    const rules = drilldown.findAll('[data-testid="slice-rule"]')
    expect(rules.map((r) => r.attributes('data-rule'))).toEqual([
      'A credit raises the balance',
      'A closed wallet takes no credit',
      'Credits are positive',
    ])
    // Its one claiming spec passed in the seeded run.
    expect(rules[0]!.attributes('data-verdict')).toBe('done')
    expect(rules[0]!.text()).toContain('done')
    // Nobody claims it: no examples, which needs no evidence.
    expect(rules[1]!.attributes('data-verdict')).toBe('noExamples')
    expect(rules[1]!.attributes('data-finding')).toBe('UnclaimedRule')
    // Claimed only, by a spec that has not run: no verdict, and marked as not declared.
    expect(rules[2]!.attributes('data-verdict')).toBeUndefined()
    expect(rules[2]!.attributes('data-finding')).toBe('UndeclaredRule')
    expect(rules[2]!.text()).toContain('not declared')
    expect(drilldown.find('[data-testid="slice-split-candidate"]').exists()).toBe(false)
  })

  it('names the rule each specification claims beside its verdict', async () => {
    const drilldown = await openRules()

    expect(drilldown.find('[data-spec="Wallet/Crediting a wallet"] [data-testid="spec-rule"]').text()).toContain(
      'A credit raises the balance'
    )
    expect(drilldown.find('[data-spec="Wallet/Crediting twice"] [data-testid="spec-rule"]').exists()).toBe(false)
  })

  it('an Example Mapping question is a red card, apart from the questions about fields', async () => {
    const drilldown = await openRules()

    const questions = drilldown.findAll('[data-testid="slice-question"]')
    expect(questions).toHaveLength(1)
    expect(questions[0]!.text()).toContain('Can a credit be in another currency?')
    expect(drilldown.find('[data-testid="field-question"]').exists()).toBe(false)
  })

  it('a hint marked as a guess is listed', async () => {
    const drilldown = await openRules()

    const hints = drilldown.findAll('[data-testid="inferred-hint"]')
    expect(hints).toHaveLength(1)
    expect(hints[0]!.attributes('data-role')).toBe('AggregateTypes')
    expect(hints[0]!.text()).toContain('Wallet')
  })

  it('a slice with none of them shows none of it', async () => {
    seedStores()
    const wrapper = await mountPage()
    await wrapper.find('.em-slice-name').trigger('click')
    const drilldown = wrapper.find('[data-testid="slice-drilldown"]')

    expect(drilldown.find('[data-testid="slice-rules"]').exists()).toBe(false)
    expect(drilldown.find('[data-testid="slice-question"]').exists()).toBe(false)
    expect(drilldown.find('[data-testid="slice-inferred-hints"]').exists()).toBe(false)
    expect(drilldown.find('[data-testid="spec-rule"]').exists()).toBe(false)
  })
})
