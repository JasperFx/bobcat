import { createApp } from 'vue'
import { createPinia } from 'pinia'
import ElementPlus from 'element-plus'

import App from './App.vue'
import router from './router'
import { initTheme } from './lib/theme'

import 'element-plus/dist/index.css'
// The dark sheet declares Element Plus's html.dark variables; variables.css (loaded after) overrides
// both themes' with the Ember on Ink tokens. initTheme sets html.dark or html.light (bobcat#899).
import 'element-plus/theme-chalk/dark/css-vars.css'
import './styles/variables.css'

// Before the mount, so the first paint is already in the chosen theme.
initTheme()

const app = createApp(App)

app.use(createPinia())
app.use(router)
app.use(ElementPlus)

app.mount('#app')
