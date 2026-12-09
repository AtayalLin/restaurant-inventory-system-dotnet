import { createApp } from 'vue'
import { createPinia } from 'pinia'
import App from './App.vue'
import { router } from './router'
// 字型自架（打包進建置結果，不依賴外部 CDN）：Fraunces 用在標題與大數字，IBM Plex Mono 用在帳本數字
import '@fontsource-variable/fraunces'
import '@fontsource/ibm-plex-mono/latin-400.css'
import '@fontsource/ibm-plex-mono/latin-600.css'
import './styles/app.css'

createApp(App).use(createPinia()).use(router).mount('#app')
