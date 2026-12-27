import { effectScope, nextTick, ref } from 'vue'
import { describe, expect, it } from 'vitest'
import { titleMark, usePageTitle } from '../pageTitle'

const page = (globalThis as unknown as { document: { title: string } }).document

describe('usePageTitle', () => {
  it('names the page before the app, and follows a result as it arrives', async () => {
    const scope = effectScope()
    const verdict = ref('▶ running')
    scope.run(() => usePageTitle(() => `${verdict.value} · Bank.Tests`))
    expect(page.title).toBe('▶ running · Bank.Tests · Bobcat')

    verdict.value = '✗ 3 failed'
    await nextTick()
    expect(page.title).toBe('✗ 3 failed · Bank.Tests · Bobcat')
    scope.stop()
  })

  it('marks only a verdict: an empty or orphaned run gets neither a tick nor a cross', () => {
    expect([titleMark('passed'), titleMark('failed'), titleMark('live')]).toEqual(['✓ ', '✗ ', '▶ '])
    expect([titleMark('empty'), titleMark('orphaned')]).toEqual(['', ''])
  })
})
