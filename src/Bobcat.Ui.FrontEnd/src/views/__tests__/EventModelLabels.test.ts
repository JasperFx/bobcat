import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import type { EventModelDescriptor, TypeDescriptor } from '@jasperfx/event-model-vue'
import EventModelPage from '../EventModelPage.vue'
import RunView from '../RunView.vue'
import SpecView from '../SpecView.vue'
import { useEventModelStore } from '@/stores/event-model-store'
import { useRunsStore } from '@/stores/runs-store'
import { specHref } from '@/lib/specLinks'

/**
 * Event Model labels (`[EventModelLabel]` in JasperFx, @jasperfx/event-model-vue 0.22): the code in English, the model
 * in the domain's own language. The canvas draws the labels itself; these cases pin the page's own text around it, the
 * drawer and the slice links. They show the label where they showed a name, keep the code name within reach, and still
 * join, link and key by names.
 */
const RUN = '11111111-1111-1111-1111-1111111110ab'
const UID = 'Subscribing/a student takes a seat'

function type(name: string, label?: string): TypeDescriptor {
  return { name, fullName: `Courses.${name}`, assemblyName: 'Courses', ...(label ? { label } : {}) }
}

const subscribe = type('SubscribeStudent', 'Kurs belegen')
const subscribed = type('StudentSubscribed', 'Kurs belegt')
const capacity = type('CourseCapacity', 'Kursplätze')
const total = type('TotalCourses', 'Kurse gesamt')

function labelledCourses(): EventModelDescriptor {
  return {
    name: 'Courses',
    tags: [{ name: 'courseId' }],
    shapes: [
      {
        type: subscribe,
        fields: [
          { name: 'CourseId', label: 'Kurs', type: type('String') },
          { name: 'StudentId', label: 'Studierende', type: type('String') },
        ],
      },
    ],
    slices: [
      {
        name: 'SubscribeStudent',
        label: 'Kurs belegen',
        pattern: 'Command',
        eventTags: [{ event: subscribed, tags: ['courseId'] }],
        reads: [{ kind: 'Projection', type: capacity, tag: 'courseId', member: 'CourseId' }],
        untaggedProjections: [total],
        elements: [
          { id: 'SubscribeStudent/Command', kind: 'Command', lane: 'Command', label: 'Kurs belegen', type: subscribe },
          { id: 'SubscribeStudent/Event', kind: 'Event', lane: 'EventStream', label: 'Kurs belegt', type: subscribed },
        ],
        edges: [{ fromId: 'SubscribeStudent/Command', toId: 'SubscribeStudent/Event' }],
        specifications: [
          {
            identity: UID,
            resolvedTypes: [],
            body: {
              status: 'Normal',
              act: { kind: 'MessageReceived', subject: 'SubscribeStudent', values: { CourseId: 'c-1', StudentId: 's-9' } },
              outcomes: [{ kind: 'EventEmitted', subject: 'StudentSubscribed' }],
            },
          },
        ],
      },
    ],
  }
}

/** The same model as a producer without labels sends it. */
function unlabelledCourses(): EventModelDescriptor {
  return JSON.parse(JSON.stringify(labelledCourses()), (key, value) => (key === 'label' && typeof value === 'string' ? undefined : value))
}

/** A run in which the specification passed, touching the command and a type the model does not label. */
function seedRun() {
  const runs = useRunsStore()
  runs.handleRunStarted({
    runId: RUN,
    suite: 'Courses',
    repository: '/repo',
    branch: 'main',
    mode: 'in-process',
    startedAt: '2026-12-04T10:00:00Z',
    totalScenarios: 1,
  })
  runs.handleScenarioStarted({
    runId: RUN,
    uid: UID,
    feature: 'Subscribing',
    scenario: 'a student takes a seat',
    attempt: 1,
    at: '2026-12-04T10:00:01Z',
  })
  runs.handleScenarioFinished({
    runId: RUN,
    uid: UID,
    outcome: 'CleanPass',
    attempts: 1,
    durationMs: 5,
    errorMessage: null,
    touchedTypes: [
      { name: 'SubscribeStudent', fullName: 'Courses.SubscribeStudent', assemblyName: 'Courses' },
      { name: 'AuditTrail', fullName: 'Courses.AuditTrail', assemblyName: 'Courses' },
    ],
    at: '2026-12-04T10:00:02Z',
  })
}

function seed(descriptor: EventModelDescriptor = labelledCourses()) {
  const model = useEventModelStore()
  model.descriptor = descriptor
  model.status = 'loaded'
  seedRun()
}

let router: Router

async function mountAt(path: string) {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/runs/:runId', name: 'run', component: RunView, props: true },
      { path: '/runs/:runId/specs/:uid(.*)', name: 'spec', component: SpecView, props: true },
      { path: '/event-model', name: 'event-model', component: EventModelPage },
    ],
  })
  await router.push(path)
  await router.isReady()

  const component = router.currentRoute.value.matched[0]!.components!.default
  const wrapper = mount(component as never, {
    props: router.currentRoute.value.params as never,
    global: { plugins: [router], stubs: { teleport: true, ElSelect: true, ElOption: true } },
  })
  await flushPromises()
  return wrapper
}

async function openDrawer() {
  const wrapper = await mountAt('/event-model')
  await wrapper.find('[data-slice="SubscribeStudent"] .em-slice-name').trigger('click')
  return wrapper
}

beforeEach(() => {
  setActivePinia(createPinia())
  // The stores are seeded directly, so the console never answers (as in EventModelPage.test.ts)
  vi.stubGlobal('fetch', vi.fn(() => new Promise(() => {})))
})
afterEach(() => vi.unstubAllGlobals())

describe('the drawer in the domain language (event-model labels)', () => {
  it("heads the drawer with the slice's label and keeps its code name beside it", async () => {
    seed()
    const wrapper = await openDrawer()

    expect(wrapper.findComponent({ name: 'ElDrawer' }).props('title')).toBe('Kurs belegen')
    expect(wrapper.find('[data-testid="slice-code-name"]').text()).toBe('SubscribeStudent')
  })

  it('names what the boundary reads by its labels', async () => {
    seed()
    const wrapper = await openDrawer()
    const drilldown = wrapper.find('[data-testid="slice-drilldown"]')

    expect(drilldown.find('[data-testid="boundary-read"]').text()).toBe('reads projection Kursplätze by courseId from CourseId')
    expect(drilldown.find('[data-testid="boundary-untagged"]').text()).toContain('Kurse gesamt')
  })

  it('writes the example in the labels, as the canvas strip does', async () => {
    seed()
    const wrapper = await openDrawer()

    const spec = wrapper.find(`[data-testid="slice-drilldown"] [data-spec="${UID}"]`)
    const steps = spec.findAll('[data-testid="spec-example"] li')
    expect(steps.map((s) => s.attributes('data-keyword'))).toEqual(['when', 'then'])
    expect(steps[0]!.text()).toContain('Kurs belegen { Kurs: c-1, Studierende: s-9 } received')
    expect(steps[1]!.text()).toContain('Kurs belegt')

    // The canvas's example carries its lines on its tooltip (a pill since renderer 0.24.0, a block before).
    expect(wrapper.find(`[data-testid="slice-examples"] [data-spec="${UID}"]`).attributes('title')).toContain('Kurs belegen')
  })

  it('shows a touched type the slice labels by its label, with its full name on hover', async () => {
    seed()
    const wrapper = await openDrawer()

    const tags = wrapper.findAll('[data-testid="slice-drilldown"] .bm-em-touched-tag')
    expect(tags.map((t) => t.text())).toEqual(['Kurs belegen', 'AuditTrail'])
    expect(tags.map((t) => t.attributes('title'))).toEqual(['Courses.SubscribeStudent', 'Courses.AuditTrail'])
  })

  it('reads as before for a model without labels', async () => {
    seed(unlabelledCourses())
    const wrapper = await openDrawer()

    expect(wrapper.findComponent({ name: 'ElDrawer' }).props('title')).toBe('SubscribeStudent')
    expect(wrapper.find('[data-testid="slice-code-name"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="boundary-read"]').text()).toBe('reads projection CourseCapacity by courseId from CourseId')
    expect(wrapper.findAll('.bm-em-touched-tag').map((t) => t.text())).toEqual(['SubscribeStudent', 'AuditTrail'])
  })
})

describe('slice links in the domain language (event-model labels)', () => {
  it("the spec page names its slice by the slice's label and still links by its name", async () => {
    seed()
    const wrapper = await mountAt(specHref(RUN, UID))

    const link = wrapper.find('[data-testid="slice-link"]')
    expect(link.text()).toBe('slice Kurs belegen')
    expect(link.attributes('title')).toBe('SubscribeStudent')
    expect(router.resolve(link.attributes('href')!).query.focus).toBe('slice:SubscribeStudent')
  })

  it("the run page names each scenario's slice by its label and still links by its name", async () => {
    seed()
    const wrapper = await mountAt(`/runs/${RUN}`)

    const link = wrapper.find('[data-testid="slice-link"]')
    expect(link.text()).toBe('slice Kurs belegen')
    expect(router.resolve(link.attributes('href')!).query.focus).toBe('slice:SubscribeStudent')
  })

  it('an unlabelled slice is linked by its name, with no tooltip repeating it', async () => {
    seed(unlabelledCourses())
    const wrapper = await mountAt(specHref(RUN, UID))

    const link = wrapper.find('[data-testid="slice-link"]')
    expect(link.text()).toBe('slice SubscribeStudent')
    expect(link.attributes('title')).toBeUndefined()
  })
})
