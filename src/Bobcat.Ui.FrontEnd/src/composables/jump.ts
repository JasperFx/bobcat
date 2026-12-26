import { nextTick } from 'vue'

// The DOM, typed by shape: the vitest tsconfig has no DOM lib, and the views are checked under it.
type Scrollable = { scrollIntoView?: (options: { block: 'start' | 'nearest'; behavior: 'smooth' }) => void }
type Doc = { getElementById(id: string): Scrollable | null }

/** Scroll the page to the element with this id, once it is rendered. */
export async function jumpTo(anchor: string, block: 'start' | 'nearest' = 'start'): Promise<void> {
  await nextTick()
  const doc = (globalThis as { document?: Doc }).document
  doc?.getElementById(anchor)?.scrollIntoView?.({ block, behavior: 'smooth' })
}
