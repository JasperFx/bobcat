import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick, ref } from 'vue'
import { flushPromises } from '@vue/test-utils'
import { describeSession, forgetSessionLinks, safeSessionUrl, shortSession, useSessionDisplay } from '../sessionLinks'

/**
 * bobcat#906 — who ran a run. The page shows the host's label and link for the run's agent session
 * when the host supplied them (`AddBobcatUi`'s `DescribeSession`), and the shortened id otherwise.
 */
describe('session links', () => {
  let requests: string[]

  beforeEach(() => {
    forgetSessionLinks()
    requests = []
    vi.stubGlobal('fetch', (url: string) => {
      requests.push(url)
      const known = url.endsWith('/7f3c2a10-1111-2222-3333-444455556666')
      return Promise.resolve({
        ok: true,
        json: () => Promise.resolve(known
          ? { session: '7f3c2a10-1111-2222-3333-444455556666', label: 'Fix the gate', url: '/agents/7f3c2a10' }
          : { session: 'x', label: null, url: null }),
      } as Response)
    })
  })

  afterEach(() => vi.unstubAllGlobals())

  it('shows the host label, linked, with the whole id in the tooltip — asking once per session', async () => {
    const session = ref<string | null>('7f3c2a10-1111-2222-3333-444455556666')
    const display = useSessionDisplay(session)
    expect(display.value!.text).toBe('7f3c2a10')

    await flushPromises()
    await nextTick()
    expect(display.value).toEqual({
      text: 'Fix the gate',
      url: '/agents/7f3c2a10',
      title: 'Fix the gate\nsession 7f3c2a10-1111-2222-3333-444455556666',
    })

    useSessionDisplay(ref('7f3c2a10-1111-2222-3333-444455556666')).value
    expect(requests).toEqual(['/api/session-links/7f3c2a10-1111-2222-3333-444455556666'])
  })

  it('shows the shortened id when the host says nothing, and nothing for a run no session started', async () => {
    const display = useSessionDisplay(ref('aaaabbbb-cccc-dddd-eeee-ffff00001111'))
    await flushPromises()
    expect(display.value).toEqual({ text: 'aaaabbbb', url: null, title: 'session aaaabbbb-cccc-dddd-eeee-ffff00001111' })
    expect(useSessionDisplay(ref(null)).value).toBeNull()
  })

  it('follows only a link on this host or an http(s) one', () => {
    expect(safeSessionUrl('/agents/1')).toBe('/agents/1')
    expect(safeSessionUrl('https://example.test/a')).toBe('https://example.test/a')
    expect(safeSessionUrl('javascript:alert(1)')).toBeNull()
    expect(safeSessionUrl('//elsewhere.test')).toBeNull()
    expect(shortSession('short-id')).toBe('short-id')
    expect(describeSession('short-id', undefined)).toEqual({ text: 'short-id', url: null, title: 'session short-id' })
  })
})
