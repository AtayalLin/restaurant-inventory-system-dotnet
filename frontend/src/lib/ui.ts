// ==========================================================================
// 畫面共用：通知（toast）、執行會改資料的操作、頁面載入中標記
// ==========================================================================
import { reactive } from 'vue'
import { errorText, type ApiResult } from '@/api/client'

export const toastState = reactive({ message: '', error: false, visible: false })
let toastTimer: ReturnType<typeof setTimeout> | undefined

export function toast(message: string, error = false) {
  toastState.message = message
  toastState.error = error
  toastState.visible = true
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => { toastState.visible = false }, 3200)
}

/**
 * 執行一個會改資料的操作：按鈕在送出期間停用（避免連點），成功或失敗都顯示通知。
 * successMessage 可以是字串或依回應產生訊息的函式
 */
export async function run<T>(button: EventTarget | null, action: () => Promise<ApiResult<T>>,
  successMessage?: string | ((data: T) => string)): Promise<ApiResult<T>> {
  const el = button instanceof HTMLButtonElement ? button : null
  if (el) el.disabled = true
  try {
    const result = await action()
    if (result.ok) {
      if (successMessage) toast(typeof successMessage === 'function' ? successMessage(result.data) : successMessage)
    } else toast(errorText(result), true)
    return result
  } finally {
    if (el) el.disabled = false
  }
}

/**
 * 頁面載入中：在 body 標上 data-loading，載入完移除。
 * 各區塊陸續填入資料時版面會移動，E2E 測試與畫面截圖等載入完才操作
 */
let loadingCount = 0
export async function withLoading<T>(work: () => Promise<T>): Promise<T> {
  loadingCount++
  document.body.dataset.loading = '1'
  try {
    return await work()
  } finally {
    loadingCount--
    if (loadingCount === 0) delete document.body.dataset.loading
  }
}

/** 目前頁面的副標題（各頁面設定，顯示在頂部標題下方） */
export const pageState = reactive({ subtitle: '' })
