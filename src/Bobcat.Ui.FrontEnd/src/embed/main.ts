import { defineCustomElement } from 'vue'

import BobcatSpec from './BobcatSpec.vue'
import variables from '../styles/variables.css?inline'

/**
 * The `<bobcat-spec>` element (bobcat#553): one script a documentation page includes.
 *
 * Built by vite.config.embed.ts into dist-embed/bobcat-spec.js with every component's styles inside
 * it (the whole build compiles in custom-element mode, so a child component's `<style>` lands in the
 * shadow root too — Vue 3.5). The board's colour tokens are declared on `:root` and `html.dark` for
 * the page; a shadow root sees neither, so the same sheet is re-addressed to `:host`. Each token is a
 * light-dark() pair (bobcat#899), resolved against the color-scheme BobcatSpec.vue sets on its root
 * from its `theme` attribute or the host page.
 */
export const ELEMENT_NAME = 'bobcat-spec'

/** The board's stylesheet re-addressed to a shadow host: what was declared on `:root` and on `html.dark` is declared on `:host`. */
export function hostTheme(stylesheet: string): string {
  return stylesheet.replace(/:root\b/g, ':host').replace(/html\.dark\b/g, ':host')
}

/**
 * The board's tokens first, then the component's own `<style>`. Passing `styles` here REPLACES the
 * root component's styles rather than adding to them, so they are carried over by hand — without
 * this the element's own rules (its border, ground and header spacing) never reached the shadow
 * root, while its children's did.
 */
export function elementStyles(tokens: string, own: readonly string[] | undefined): string[] {
  return [hostTheme(tokens), ...(own ?? [])]
}

export const BobcatSpecElement = defineCustomElement(BobcatSpec, {
  styles: elementStyles(variables, (BobcatSpec as { styles?: string[] }).styles),
})

// By shape rather than through the DOM lib: the Vitest project compiles without one, and this
// module is imported by its test. Defined once, so a page that includes the script twice is fine.
interface Registry {
  get(name: string): unknown
  define(name: string, constructor: new () => object): void
}

const registry = (globalThis as { customElements?: Registry }).customElements
if (registry && !registry.get(ELEMENT_NAME)) {
  registry.define(ELEMENT_NAME, BobcatSpecElement as unknown as new () => object)
}
