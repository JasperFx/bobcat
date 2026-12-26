import { watchEffect } from 'vue'
import type { VerdictTone } from '@/lib/runBoard'

/**
 * The browser tab's title: what the page shows, then the app. Every tab said only "Bobcat", so a run,
 * the spec that failed in it and the board could not be told apart. Each view sets its own.
 */
export function usePageTitle(title: () => string): void {
  watchEffect(() => {
    // Typed by shape: the vitest tsconfig has no DOM lib, and the views are checked under it.
    const page = (globalThis as { document?: { title: string } }).document
    if (page) page.title = `${title()} · Bobcat`
  })
}

/** The verdict as one character in front, because a narrow tab shows little more. */
export function titleMark(tone: VerdictTone): string {
  if (tone === 'live') return '▶ '
  if (tone === 'failed') return '✗ '
  return tone === 'passed' || tone === 'retried' ? '✓ ' : ''
}
