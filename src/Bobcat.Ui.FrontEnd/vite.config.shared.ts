/**
 * The CSS target every build of the page shares (the board, the results page, the embed).
 *
 * The colour tokens are light-dark() pairs (bobcat#899), resolved against a color-scheme that
 * src/lib/theme.ts sets from script — on the root for the board and the results page, inline on the
 * embed's own root. Below these versions Lightning CSS lowers light-dark() into variables keyed on a
 * color-scheme declared in a stylesheet, which a scheme set from script never reaches, so every page
 * would sit in one theme whatever was picked. These are the first releases with light-dark() itself.
 */
export const cssTarget = ['chrome123', 'edge123', 'firefox120', 'safari17.5']
