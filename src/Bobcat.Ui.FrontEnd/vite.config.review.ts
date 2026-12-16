import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { cssTarget, singleFile } from './vite.config.shared.ts'

/**
 * bobcat#967: the specification review as ONE file, dist-review/review.html, with its script and styles inlined.
 * `bobcat preview --html` fills it with the specifications read from a build; it is opened from disk, attached to a
 * pull request or published beside the docs, so it may reference nothing. It renders through the Specifications
 * tab's own components (ReviewList), so the page and the tab read a spec the same way.
 */
export default defineConfig({
  plugins: [vue(), singleFile()],
  build: {
    cssTarget,
    outDir: 'dist-review',
    emptyOutDir: true,
    copyPublicDir: false,
    // Everything into one script and one stylesheet, both inlined below.
    cssCodeSplit: false,
    assetsInlineLimit: Number.MAX_SAFE_INTEGER,
    modulePreload: false,
    rollupOptions: {
      input: fileURLToPath(new URL('./review.html', import.meta.url)),
    },
  },
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
})
