import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { cssTarget, singleFile } from './vite.config.shared.ts'

/**
 * The HTML results page (bobcat#541) as ONE file: dist-results/results.html, with its script and
 * styles inlined, which the bobcat tool embeds and fills with a run's results. It is an archived
 * artifact opened from disk or a CI download, so it may reference nothing: no chunk, no stylesheet,
 * no font, no favicon.
 *
 * The SPA's own build (vite.config.ts) is unchanged; this shares its components, not its bundle,
 * so the page carries neither Element Plus nor the router.
 */
export default defineConfig({
  plugins: [vue(), singleFile()],
  build: {
    cssTarget,
    outDir: 'dist-results',
    emptyOutDir: true,
    copyPublicDir: false,
    // Everything into one script and one stylesheet, both inlined below.
    cssCodeSplit: false,
    assetsInlineLimit: Number.MAX_SAFE_INTEGER,
    modulePreload: false,
    rollupOptions: {
      input: fileURLToPath(new URL('./results.html', import.meta.url)),
    },
  },
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
})
