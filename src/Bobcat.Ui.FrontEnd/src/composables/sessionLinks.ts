import { computed, reactive, type Ref } from 'vue'

/**
 * Who ran a run (bobcat#906). A run carries the agent session that started it (`Session`, from
 * `CLAUDE_CODE_SESSION_ID`), and that id alone means nothing to a reader. Bobcat cannot know what a
 * host calls a session or where its page is, so it asks: `GET /api/session-links/{session}` answers
 * the label and link a composing host supplied through `AddBobcatUi`'s `DescribeSession`, or nulls
 * when none did — and then the page shows the id, shortened, with the whole id as its tooltip.
 */
export interface SessionLink {
  session: string
  label: string | null
  url: string | null
}

// One answer per session for the page's life: a session's title rarely changes, and a board of
// fifty runs from three sessions makes three requests, not fifty.
const answers = reactive(new Map<string, SessionLink | null>())
const asked = new Set<string>()

/** For tests: forget every answer. */
export function forgetSessionLinks(): void {
  answers.clear()
  asked.clear()
}

/** A session id is a GUID; its first eight characters tell two sessions apart on one board. */
export function shortSession(session: string): string {
  return session.length > 12 ? session.slice(0, 8) : session
}

/**
 * Only a link the page can follow safely: one on this host (`/agents/…`) or an http(s) address.
 * The server applies the same rule; this is the second line, for an older server.
 */
export function safeSessionUrl(url: string | null | undefined): string | null {
  if (!url) return null
  if (url.startsWith('/') && !url.startsWith('//')) return url
  return /^https?:\/\//i.test(url) ? url : null
}

async function ask(session: string): Promise<void> {
  if (asked.has(session)) return
  asked.add(session)
  try {
    const response = await fetch(`/api/session-links/${encodeURIComponent(session)}`)
    const body = response.ok ? ((await response.json()) as Partial<SessionLink> | null) : null
    answers.set(session, {
      session,
      label: typeof body?.label === 'string' && body.label.trim() ? body.label : null,
      url: safeSessionUrl(body?.url),
    })
  } catch {
    // An older console without the route, or none at all: the id is the answer.
    answers.set(session, null)
  }
}

export interface SessionDisplay {
  /** What the page shows: the host's label, else the shortened id. */
  text: string
  /** Where it links, when the host said; null otherwise. */
  url: string | null
  /** The tooltip: always the whole id, beside the label when there is one. */
  title: string
}

export function describeSession(session: string, answer: SessionLink | null | undefined): SessionDisplay {
  const label = answer?.label ?? null
  return {
    text: label ?? shortSession(session),
    url: answer?.url ?? null,
    title: label ? `${label}\nsession ${session}` : `session ${session}`,
  }
}

/** The run's session as the page shows it, or null for a run no agent session started. */
export function useSessionDisplay(session: Ref<string | null | undefined>) {
  return computed<SessionDisplay | null>(() => {
    const id = session.value
    if (!id) return null
    if (!asked.has(id)) void ask(id)
    return describeSession(id, answers.get(id))
  })
}
