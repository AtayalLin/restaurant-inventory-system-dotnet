// 淺色／深色主題：預設跟隨系統設定；使用者按過切換鈕後記在 localStorage，下次開啟沿用
// 實際配色在 app.css 的 html[data-theme] 與 prefers-color-scheme 區塊
import { ref } from 'vue'

const KEY = 'theme'
const media = window.matchMedia?.('(prefers-color-scheme: dark)')
const saved = (): 'light' | 'dark' | null => {
  const v = localStorage.getItem(KEY)
  return v === 'light' || v === 'dark' ? v : null
}
/** 目前實際顯示的主題（給切換鈕顯示圖示用） */
export const theme = ref<'light' | 'dark'>(saved() ?? (media?.matches ? 'dark' : 'light'))

/** 啟動時套用已儲存的選擇（在掛載畫面前呼叫，避免閃一下淺色） */
export function applySavedTheme() {
  const v = saved()
  if (v) document.documentElement.dataset.theme = v
  // 沒有手動選過時，系統切換深淺色也跟著換圖示
  media?.addEventListener('change', e => { if (!saved()) theme.value = e.matches ? 'dark' : 'light' })
}

export function toggleTheme() {
  theme.value = theme.value === 'dark' ? 'light' : 'dark'
  document.documentElement.dataset.theme = theme.value
  localStorage.setItem(KEY, theme.value)
}
