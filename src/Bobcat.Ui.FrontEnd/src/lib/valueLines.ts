/**
 * bobcat#979: a long `values` cell — `Email: "ada@example.com", RoomNumber: 101, CheckIn: 2026-09-10, …` — broken
 * into one line per member for a reader, so it no longer wraps mid-value. The same rule as Bobcat.Review.ValueLines
 * on the C# side, which `bobcat preview` uses for the terminal and Markdown.
 *
 * Presentation only: the cell's text stays one line on the wire and in the agent text. A cell breaks only past
 * `BREAK_AT` characters, and only between members — at a `, ` outside quotes, parentheses, brackets and braces, where
 * what follows is a member's name and a colon. A trailing `tagged […]` takes a line of its own.
 */
export const BREAK_AT = 60

export function valueLines(text: string | null | undefined): string[] {
  const value = text ?? ''
  if (value.length <= BREAK_AT) return [value]

  const lines: string[] = []
  let start = 0
  let depth = 0
  let quoted = false

  for (let i = 0; i < value.length; i++) {
    const c = value[i]
    if (quoted) {
      if (c === '\\') i++
      else if (c === '"') quoted = false
      continue
    }
    if (c === '"') {
      quoted = true
      continue
    }
    if (c === '(' || c === '[' || c === '{') {
      depth++
      continue
    }
    if (c === ')' || c === ']' || c === '}') {
      depth--
      continue
    }
    if (depth !== 0) continue

    if (c === ',' && value[i + 1] === ' ' && opensMember(value, i + 2)) {
      lines.push(value.slice(start, i + 1))
      start = i + 2
      i++
    } else if (c === ' ' && value.startsWith(' tagged ', i) && i > start) {
      lines.push(value.slice(start, i))
      start = i + 1
    }
  }

  lines.push(value.slice(start))
  return lines.length < 2 ? [value] : lines
}

// A member's name (dotted for a nested path) and a colon: "CheckIn: ", "Address.City: "
function opensMember(text: string, at: number): boolean {
  let i = at
  if (i >= text.length || !/[\p{L}_]/u.test(text[i]!)) return false
  while (i < text.length && /[\p{L}\p{N}_.]/u.test(text[i]!)) i++
  return text[i] === ':' && text[i + 1] === ' '
}
