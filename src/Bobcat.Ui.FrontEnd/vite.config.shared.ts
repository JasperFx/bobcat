import type { Plugin } from 'vite'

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

/**
 * Replaces the built page's script and stylesheet references with their contents and drops the
 * files, failing the build if anything external is left behind — a page that silently needs a
 * sibling file is exactly what an archived artifact must not be.
 */
export function singleFile(): Plugin {
  return {
    name: 'bobcat-single-file',
    enforce: 'post',
    generateBundle(_, bundle) {
      const html = Object.values(bundle).find((f) => f.type === 'asset' && f.fileName.endsWith('.html'))
      if (!html || html.type !== 'asset') return

      let page = String(html.source)
      for (const [name, file] of Object.entries(bundle)) {
        if (file === html) continue
        const reference = new RegExp(`<script[^>]*src="[^"]*${escape(name)}"[^>]*></script>|<link[^>]*href="[^"]*${escape(name)}"[^>]*>`)
        if (!reference.test(page)) continue

        if (file.type === 'chunk') {
          // `</script` inside the code would end the inline element early.
          const code = file.code.replace(/<\/script/gi, '<\\/script')
          page = page.replace(reference, () => `<script type="module">${code}</script>`)
        } else {
          page = page.replace(reference, () => `<style>${String(file.source)}</style>`)
        }
        delete bundle[name]
      }

      const leftover = page.match(/<(?:script|link)[^>]*(?:src|href)="[^"]*"[^>]*>/)
      if (leftover) this.error(`The page still references a file: ${leftover[0]}`)

      html.source = page
    },
  }
}

function escape(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
}
