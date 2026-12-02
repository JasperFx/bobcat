import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import ThemeSwitch from '@/components/ThemeSwitch.vue'
import {
  THEME_STORAGE_KEY,
  THEME_TAB_KEY,
  applyTheme,
  embeddedTheme,
  hostThemeOf,
  initTheme,
  parseThemeChoice,
  resolveTheme,
  resolveThemeChoice,
  setThemeChoice,
  themeFromQuery,
  useTheme,
  type ThemeEnvironment,
  type ThemeRoot,
} from '../theme'

/** Light / Dark / System (bobcat#899): which theme a page asked for, and that it lands on the root. */

class FakeStorage {
  readonly items = new Map<string, string>()
  constructor(initial: Record<string, string> = {}) {
    for (const [k, v] of Object.entries(initial)) this.items.set(k, v)
  }
  getItem(key: string) {
    return this.items.get(key) ?? null
  }
  setItem(key: string, value: string) {
    this.items.set(key, value)
  }
}

function fakeRoot(classes: string[] = [], attributes: Record<string, string> = {}): ThemeRoot & { classes: Set<string>; attributes: Record<string, string> } {
  const set = new Set(classes)
  return {
    classes: set,
    attributes,
    classList: {
      toggle(name: string, force?: boolean) {
        const on = force ?? !set.has(name)
        if (on) set.add(name)
        else set.delete(name)
        return on
      },
      contains: (name: string) => set.has(name),
    },
    style: {},
    getAttribute: (name: string) => attributes[name] ?? null,
    setAttribute(name: string, value: string) {
      attributes[name] = value
    },
  }
}

function fakeMedia(matches: boolean) {
  const listeners: ((e: { matches: boolean }) => void)[] = []
  return {
    matches,
    addEventListener: (_: 'change', l: (e: { matches: boolean }) => void) => listeners.push(l),
    change(next: boolean) {
      this.matches = next
      for (const l of listeners) l({ matches: next })
    },
  }
}

function environment(overrides: Partial<ThemeEnvironment> = {}) {
  const colours: string[] = []
  const env = {
    search: '',
    root: fakeRoot(),
    serverChoice: null,
    local: new FakeStorage(),
    session: new FakeStorage(),
    prefersDark: fakeMedia(false),
    setThemeColour: (c: string) => colours.push(c),
    ...overrides,
  }
  return { env, colours }
}

describe('reading a theme choice', () => {
  it('reads light, dark and system whatever their case, and nothing else', () => {
    expect(parseThemeChoice('Light')).toBe('light')
    expect(parseThemeChoice(' dark ')).toBe('dark')
    expect(parseThemeChoice('system')).toBe('system')
    expect(parseThemeChoice('sepia')).toBeNull()
    expect(parseThemeChoice(null)).toBeNull()
  })

  it('reads ?theme= from a search string', () => {
    expect(themeFromQuery('?theme=light')).toBe('light')
    expect(themeFromQuery('?run=1&theme=dark')).toBe('dark')
    expect(themeFromQuery('?theme=neon')).toBeNull()
    expect(themeFromQuery('')).toBeNull()
  })
})

describe('the order a choice is taken in', () => {
  it('takes the query over the tab, the server, the remembered pick and the system', () => {
    expect(resolveThemeChoice({ query: 'light', tab: 'dark', server: 'dark', stored: 'dark' })).toBe('light')
    expect(resolveThemeChoice({ tab: 'light', server: 'dark', stored: 'dark' })).toBe('light')
    expect(resolveThemeChoice({ server: 'light', stored: 'dark' })).toBe('light')
    expect(resolveThemeChoice({ stored: 'light' })).toBe('light')
    expect(resolveThemeChoice({})).toBe('system')
  })

  it('resolves system from the operating system and leaves an explicit pick alone', () => {
    expect(resolveTheme('system', true)).toBe('dark')
    expect(resolveTheme('system', false)).toBe('light')
    expect(resolveTheme('light', true)).toBe('light')
    expect(resolveTheme('dark', false)).toBe('dark')
  })
})

describe('applying a theme', () => {
  it('toggles html.dark and html.light and sets color-scheme', () => {
    const root = fakeRoot(['dark'])

    applyTheme(root, 'light')
    expect([...root.classes]).toEqual(['light'])
    expect(root.style.colorScheme).toBe('light')
    expect(root.attributes['data-theme']).toBe('light')

    applyTheme(root, 'dark')
    expect([...root.classes]).toEqual(['dark'])
    expect(root.style.colorScheme).toBe('dark')
  })
})

describe('initTheme', () => {
  it('follows the operating system when nothing chose', () => {
    const { env, colours } = environment({ prefersDark: fakeMedia(true) })

    expect(initTheme(env)).toBe('system')
    expect(useTheme().resolved.value).toBe('dark')
    expect((env.root as ReturnType<typeof fakeRoot>).classes.has('dark')).toBe(true)
    expect(colours[colours.length - 1]).toBe('#0b1421')
  })

  it('follows the operating system as it changes', () => {
    const media = fakeMedia(false)
    const { env } = environment({ prefersDark: media })
    initTheme(env)
    const root = env.root as ReturnType<typeof fakeRoot>
    expect(root.classes.has('light')).toBe(true)

    media.change(true)

    expect(root.classes.has('dark')).toBe(true)
    expect(root.classes.has('light')).toBe(false)
  })

  it('takes the remembered pick over the operating system', () => {
    const { env, colours } = environment({
      local: new FakeStorage({ [THEME_STORAGE_KEY]: 'light' }),
      prefersDark: fakeMedia(true),
    })

    expect(initTheme(env)).toBe('light')
    expect(colours[colours.length - 1]).toBe('#fbf9f4')
  })

  it('takes bobcat ui --theme over the remembered pick', () => {
    const { env } = environment({ serverChoice: 'light', local: new FakeStorage({ [THEME_STORAGE_KEY]: 'dark' }) })

    expect(initTheme(env)).toBe('light')
  })

  it('takes ?theme= over the server and the remembered pick, and keeps it for the tab', () => {
    const session = new FakeStorage()
    const { env } = environment({
      search: '?theme=light',
      serverChoice: 'dark',
      local: new FakeStorage({ [THEME_STORAGE_KEY]: 'dark' }),
      session,
    })

    expect(initTheme(env)).toBe('light')
    expect(session.getItem(THEME_TAB_KEY)).toBe('light')

    // A reload without the query, in the same tab, keeps it.
    expect(initTheme({ ...env, search: '' })).toBe('light')
  })

  it('remembers a pick for the browser and the tab, and applies it at once', () => {
    const { env } = environment({ serverChoice: 'dark' })
    initTheme(env)

    setThemeChoice('light')

    expect((env.local as FakeStorage).getItem(THEME_STORAGE_KEY)).toBe('light')
    expect((env.session as FakeStorage).getItem(THEME_TAB_KEY)).toBe('light')
    expect((env.root as ReturnType<typeof fakeRoot>).classes.has('light')).toBe(true)
    // The tab's pick holds over the server's force on a reload.
    expect(initTheme(env)).toBe('light')
  })

  it('still applies a theme where storage throws', () => {
    const throwing = {
      getItem: () => {
        throw new Error('denied')
      },
      setItem: () => {
        throw new Error('denied')
      },
    }
    const { env } = environment({ local: throwing, session: throwing, search: '?theme=dark' })

    expect(initTheme(env)).toBe('dark')
    expect(() => setThemeChoice('light')).not.toThrow()
    expect((env.root as ReturnType<typeof fakeRoot>).classes.has('light')).toBe(true)
  })
})

describe('the theme switch', () => {
  it('shows the choice in force and switches on a click', async () => {
    const { env } = environment({ search: '?theme=dark' })
    initTheme(env)
    const wrapper = mount(ThemeSwitch)

    expect(wrapper.get('[data-theme-choice="dark"]').attributes('aria-pressed')).toBe('true')

    await wrapper.get('[data-theme-choice="light"]').trigger('click')

    expect(wrapper.get('[data-theme-choice="light"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.get('[data-theme-choice="dark"]').attributes('aria-pressed')).toBe('false')
    expect((env.root as ReturnType<typeof fakeRoot>).classes.has('light')).toBe(true)
    expect((env.local as FakeStorage).getItem(THEME_STORAGE_KEY)).toBe('light')
  })
})

describe('an embedded view', () => {
  it('reads the host page by the common conventions', () => {
    expect(hostThemeOf(fakeRoot(['dark']))).toBe('dark')
    expect(hostThemeOf(fakeRoot(['light']))).toBe('light')
    expect(hostThemeOf(fakeRoot([], { 'data-theme': 'light' }))).toBe('light')
    expect(hostThemeOf(fakeRoot(['dark'], { 'data-theme': 'light' }))).toBe('light')
    expect(hostThemeOf(fakeRoot())).toBeNull()
  })

  it('takes its attribute, then the page query, then the host page, then the system', () => {
    expect(embeddedTheme('light', '?theme=dark', 'dark', true)).toBe('light')
    expect(embeddedTheme('system', '', 'dark', false)).toBe('light')
    expect(embeddedTheme(undefined, '?theme=light', 'dark', true)).toBe('light')
    expect(embeddedTheme(undefined, '', 'light', true)).toBe('light')
    expect(embeddedTheme(undefined, '', null, true)).toBe('dark')
    expect(embeddedTheme('sepia', '', null, false)).toBe('light')
  })
})
