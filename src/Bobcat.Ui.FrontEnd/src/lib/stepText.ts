/**
 * A step's text with a value of several lines in it (bobcat#1007): the sentence is the first line, and the
 * value is the lines under it. Bobcat.StepText splits it the same way on the C# side.
 */
export function sentenceOf(text: string): string {
  const end = text.indexOf('\n')
  return end < 0 ? text : text.slice(0, end)
}

/** The lines under the sentence, or null for a step that is only a sentence. */
export function blockOf(text: string): string | null {
  const end = text.indexOf('\n')
  return end < 0 ? null : text.slice(end + 1)
}
