import { onBeforeUnmount, onMounted } from 'vue'

// Typed by shape: the vitest tsconfig has no DOM lib, and the views are checked under it.
interface KeyPress {
  key: string
  ctrlKey: boolean
  metaKey: boolean
  altKey: boolean
  target: unknown
}
type KeyTarget = { tagName?: string; isContentEditable?: boolean; closest?: (selector: string) => unknown }
type Keyboard = {
  addEventListener?: (type: 'keydown', listener: (event: KeyPress) => void) => void
  removeEventListener?: (type: 'keydown', listener: (event: KeyPress) => void) => void
}

/** Single-key shortcuts for a page, silent while someone is typing, in a dialog, or using a browser shortcut. */
export function useShortcuts(keys: Record<string, () => void>): void {
  const page = globalThis as unknown as Keyboard
  const listen = (event: KeyPress) => {
    const target = event.target as KeyTarget | null
    if (event.ctrlKey || event.metaKey || event.altKey) return
    if (target?.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(target?.tagName ?? '')) return
    if (target?.closest?.('[role="dialog"]')) return
    keys[event.key]?.()
  }
  onMounted(() => page.addEventListener?.('keydown', listen))
  onBeforeUnmount(() => page.removeEventListener?.('keydown', listen))
}
