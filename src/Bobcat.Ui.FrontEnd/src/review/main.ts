import { createApp } from 'vue'

import ReviewPage from './ReviewPage.vue'
import { initTheme } from '../lib/theme'
import type { SpecificationsPayload } from '../lib/specReview'

import '../styles/variables.css'

// bobcat#967: the specification review as one file, no server. `bobcat preview --html` inlines the
// specifications it read from the build into this element, and this bundle into the same file.
export const REVIEW_ELEMENT_ID = 'bobcat-review'

initTheme()

let data: SpecificationsPayload = { suites: [], searched: [] }
let error: string | null = null
try {
  data = JSON.parse(document.getElementById(REVIEW_ELEMENT_ID)?.textContent ?? '{}') as SpecificationsPayload
  data.suites ??= []
  data.searched ??= []
} catch (e) {
  error = `This page's specifications could not be read: ${e instanceof Error ? e.message : String(e)}`
}

createApp(ReviewPage, { data, error }).mount('#app')
