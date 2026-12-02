import { computed, ref, type ComputedRef, type Ref } from 'vue'

/**
 * Light / Dark / System (bobcat#899). One rule for the board, the results page and the embedded
 * `<bobcat-spec>`, so the three cannot disagree about which theme a page asked for.
 *
 * Where a choice comes from, first wins:
 *
 * 1. `?theme=light|dark|system` on the page's URL — a demo or a host pins it.
 * 2. The choice this tab already holds: the query above, or a pick in the header, kept in
 *    sessionStorage so a reload or a route change does not lose it.
 * 3. `bobcat ui --theme`, which the server writes into the page as `<meta name="bobcat-theme">`.
 * 4. The pick remembered for this browser (localStorage).
 * 5. System: the operating system's `prefers-color-scheme`.
 *
 * A forced theme (1 and 3) therefore wins over the remembered one; a pick in the header is the
 * person's latest word, so it holds for that tab even under a force and is remembered for the next.
 *
 * Applying a theme sets `html.dark` or `html.light` (Element Plus keys its dark variables on
 * `html.dark`) and the root's `color-scheme`, which is what every `light-dark()` token in
 * variables.css resolves against.
 *
 * Everything here reaches the DOM by shape: the Vitest project compiles without the DOM lib.
 */
export type ThemeChoice = 'light' | 'dark' | 'system'
export type ResolvedTheme = 'light' | 'dark'

export const THEME_CHOICES: readonly ThemeChoice[] = ['light', 'dark', 'system']

/** The query parameter that forces a theme. */
export const THEME_QUERY = 'theme'
/** The meta element `bobcat ui --theme` writes into the page. */
export const THEME_META = 'bobcat-theme'
/** The browser's remembered pick. */
export const THEME_STORAGE_KEY = 'bobcat.theme'
/** The tab's pick, which outlives a reload but not the tab. */
export const THEME_TAB_KEY = 'bobcat.theme.tab'

/** The page's ground in each theme, for the browser chrome's `theme-color`. */
export const THEME_COLOURS: Record<ResolvedTheme, string> = { dark: '#0b1421', light: '#fbf9f4' }

export function parseThemeChoice(value: unknown): ThemeChoice | null {
  if (typeof value !== 'string') return null
  const normalized = value.trim().toLowerCase()
  return (THEME_CHOICES as readonly string[]).includes(normalized) ? (normalized as ThemeChoice) : null
}

/** `?theme=` from a location's search string, or null when it is absent or names no theme. */
export function themeFromQuery(search: string | null | undefined): ThemeChoice | null {
  if (!search) return null
  return parseThemeChoice(new URLSearchParams(search).get(THEME_QUERY))
}

export interface ThemeSources {
  query?: ThemeChoice | null
  tab?: ThemeChoice | null
  server?: ThemeChoice | null
  stored?: ThemeChoice | null
}

/** The choice in force: query, then the tab's, then the server's, then the remembered one, then system. */
export function resolveThemeChoice(sources: ThemeSources): ThemeChoice {
  return sources.query ?? sources.tab ?? sources.server ?? sources.stored ?? 'system'
}

/** What a choice comes to, given whether the operating system prefers dark. */
export function resolveTheme(choice: ThemeChoice, prefersDark: boolean): ResolvedTheme {
  if (choice === 'system') return prefersDark ? 'dark' : 'light'
  return choice
}

interface ClassList {
  toggle(name: string, force?: boolean): boolean
  contains(name: string): boolean
}

/** The bits of `document.documentElement` a theme touches. */
export interface ThemeRoot {
  classList: ClassList
  style: { colorScheme?: string; setProperty?(name: string, value: string): void }
  getAttribute?(name: string): string | null
  setAttribute?(name: string, value: string): void
}

/** Sets `html.dark` / `html.light`, `data-theme` and `color-scheme` on the root. */
export function applyTheme(root: ThemeRoot, theme: ResolvedTheme): void {
  root.classList.toggle('dark', theme === 'dark')
  root.classList.toggle('light', theme === 'light')
  root.setAttribute?.('data-theme', theme)
  root.style.colorScheme = theme
}

/**
 * The theme a host page shows, read off its root the way the common conventions state it:
 * `html.dark` (VitePress, Element Plus, Tailwind), `html.light`, or `data-theme`. Null when the
 * page says nothing, so an embedded view falls back to the operating system.
 */
export function hostThemeOf(root: Partial<ThemeRoot> | null | undefined): ResolvedTheme | null {
  if (!root) return null
  const attribute = parseThemeChoice(root.getAttribute?.('data-theme'))
  if (attribute === 'light' || attribute === 'dark') return attribute
  if (root.classList?.contains('dark')) return 'dark'
  if (root.classList?.contains('light')) return 'light'
  return null
}

// ---- the browser seam ----

interface StorageLike {
  getItem(key: string): string | null
  setItem(key: string, value: string): void
}

interface MediaQueryLike {
  matches: boolean
  addEventListener?(type: 'change', listener: (event: { matches: boolean }) => void): void
}

/** What `initTheme` reads from and writes to; the page's own globals unless a test hands it others. */
export interface ThemeEnvironment {
  search?: string
  root?: ThemeRoot
  serverChoice?: string | null
  local?: StorageLike | null
  session?: StorageLike | null
  prefersDark?: MediaQueryLike | null
  setThemeColour?: (colour: string) => void
}

/** Storage can throw (a private window, a sandboxed frame, file://), and a theme must never break a page. */
function read(storage: StorageLike | null | undefined, key: string): ThemeChoice | null {
  try {
    return parseThemeChoice(storage?.getItem(key))
  } catch {
    return null
  }
}

function write(storage: StorageLike | null | undefined, key: string, value: string): void {
  try {
    storage?.setItem(key, value)
  } catch {
    // A pick that cannot be remembered still applies to the page.
  }
}

interface BrowserGlobals {
  location?: { search: string }
  document?: {
    documentElement: ThemeRoot
    querySelector(selector: string): { getAttribute(name: string): string | null; setAttribute(name: string, value: string): void } | null
  }
  localStorage?: StorageLike
  sessionStorage?: StorageLike
  matchMedia?: (query: string) => MediaQueryLike
}

function storageOf(name: 'localStorage' | 'sessionStorage'): StorageLike | null {
  try {
    return (globalThis as BrowserGlobals)[name] ?? null
  } catch {
    return null
  }
}

/** The operating system's preference, or null where there is no `matchMedia`. */
export function prefersDarkQuery(): MediaQueryLike | null {
  const g = globalThis as BrowserGlobals
  return typeof g.matchMedia === 'function' ? g.matchMedia('(prefers-color-scheme: dark)') : null
}

function browserEnvironment(): ThemeEnvironment {
  const g = globalThis as BrowserGlobals
  const doc = g.document
  return {
    search: g.location?.search ?? '',
    root: doc?.documentElement,
    serverChoice: doc?.querySelector(`meta[name="${THEME_META}"]`)?.getAttribute('content') ?? null,
    local: storageOf('localStorage'),
    session: storageOf('sessionStorage'),
    prefersDark: prefersDarkQuery(),
    setThemeColour: (colour) => doc?.querySelector('meta[name="theme-color"]')?.setAttribute('content', colour),
  }
}

// ---- the page's one theme ----

const choice = ref<ThemeChoice>('system')
const systemDark = ref(false)
let environment: ThemeEnvironment = {}

const resolved = computed<ResolvedTheme>(() => resolveTheme(choice.value, systemDark.value))

function apply(): void {
  if (environment.root) applyTheme(environment.root, resolved.value)
  environment.setThemeColour?.(THEME_COLOURS[resolved.value])
}

/**
 * Resolve the page's theme and apply it before the app mounts. Call once, from a page's entry
 * point; the returned choice is also what `useTheme()` reports.
 */
export function initTheme(env: ThemeEnvironment = browserEnvironment()): ThemeChoice {
  environment = env

  const query = themeFromQuery(env.search)
  // The query is remembered for the tab, so the board keeps it across a reload or a new route.
  if (query) write(env.session, THEME_TAB_KEY, query)

  choice.value = resolveThemeChoice({
    query,
    tab: read(env.session, THEME_TAB_KEY),
    server: parseThemeChoice(env.serverChoice),
    stored: read(env.local, THEME_STORAGE_KEY),
  })

  systemDark.value = env.prefersDark?.matches ?? false
  env.prefersDark?.addEventListener?.('change', (event) => {
    systemDark.value = event.matches
    apply()
  })

  apply()
  return choice.value
}

/** A pick in the header: applies now, holds for this tab, and is remembered for the next visit. */
export function setThemeChoice(next: ThemeChoice): void {
  choice.value = next
  write(environment.session, THEME_TAB_KEY, next)
  write(environment.local, THEME_STORAGE_KEY, next)
  apply()
}

export function useTheme(): { choice: Ref<ThemeChoice>; resolved: ComputedRef<ResolvedTheme>; setChoice: (next: ThemeChoice) => void } {
  return { choice, resolved, setChoice: setThemeChoice }
}

// ---- the embedded <bobcat-spec> ----

/**
 * The theme an embedded view shows: its own `theme` attribute, then the host page's `?theme=`, then
 * what the host page's root says it shows, then the operating system. An embedded view takes no
 * remembered pick: it is a guest on someone else's page, and that page decides.
 */
export function embeddedTheme(attribute: unknown, search: string | null | undefined, host: ResolvedTheme | null, prefersDark: boolean): ResolvedTheme {
  const forced = parseThemeChoice(attribute) ?? themeFromQuery(search)
  if (forced) return resolveTheme(forced, prefersDark)
  return host ?? (prefersDark ? 'dark' : 'light')
}

interface MutationObserverLike {
  observe(target: unknown, options: { attributes: boolean; attributeFilter: string[] }): void
  disconnect(): void
}

/**
 * Calls `changed` whenever the host page might have changed theme — its root's class, data-theme
 * or style, or the operating system's preference — so an embedded view follows a host's own
 * switch (VitePress toggles `html.dark` live). Returns the unsubscribe.
 */
export function watchHostTheme(changed: () => void): () => void {
  const g = globalThis as BrowserGlobals & { MutationObserver?: new (callback: () => void) => MutationObserverLike }
  let observer: MutationObserverLike | null = null
  if (g.document && typeof g.MutationObserver === 'function') {
    observer = new g.MutationObserver(changed)
    observer.observe(g.document.documentElement, { attributes: true, attributeFilter: ['class', 'data-theme', 'style'] })
  }

  const media = prefersDarkQuery() as (MediaQueryLike & { removeEventListener?(type: 'change', listener: () => void): void }) | null
  media?.addEventListener?.('change', changed)

  return () => {
    observer?.disconnect()
    media?.removeEventListener?.('change', changed)
  }
}

/** The host page's current theme facts, read fresh: its `?theme=`, its root, and the system preference. */
export function hostPage(): { search: string; host: ResolvedTheme | null; prefersDark: boolean } {
  const g = globalThis as BrowserGlobals
  return {
    search: g.location?.search ?? '',
    host: hostThemeOf(g.document?.documentElement),
    prefersDark: prefersDarkQuery()?.matches ?? false,
  }
}
