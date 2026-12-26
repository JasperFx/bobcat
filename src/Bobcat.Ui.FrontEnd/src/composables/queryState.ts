import { reactive, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'

/**
 * A page's search, filter and selection, kept in its URL so the page as it stands can be linked and
 * survives a reload. Each is a string, '' when the URL does not have it, and any other query stays put.
 * The entry is replaced, not pushed: Back leaves the page rather than undoing a keystroke.
 */
export function useQueryState<K extends string>(...names: K[]): Record<K, string> {
  const route = useRoute()
  const router = useRouter()
  const inUrl = (name: K): string => {
    const value = route.query[name]
    return typeof value === 'string' ? value : ''
  }

  const state = reactive(Object.fromEntries(names.map((name) => [name, inUrl(name)]))) as Record<K, string>
  // A write still in flight must not be undone by the URL it is about to replace.
  let writing = 0

  watch(
    () => names.map((name) => state[name]),
    async () => {
      if (names.every((name) => state[name] === inUrl(name))) return
      const query = { ...route.query }
      for (const name of names) {
        if (state[name]) query[name] = state[name]
        else delete query[name]
      }
      writing++
      try {
        await router.replace({ path: route.path, query })
      } finally {
        writing--
      }
    },
  )

  watch(
    () => names.map(inUrl),
    () => {
      if (writing > 0) return
      for (const name of names) state[name] = inUrl(name)
    },
  )

  return state
}
