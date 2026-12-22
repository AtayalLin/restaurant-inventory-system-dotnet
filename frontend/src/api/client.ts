// ==========================================================================
// API 呼叫：自動帶 Token、統一錯誤訊息、401 時通知外框回到登入畫面
// 這個前端不含業務規則：能不能做依後端回傳的權限清單；真正的檢查在每支 API
// ==========================================================================

const TOKEN_KEY = 'inventory.token'

export interface ApiResult<T> { ok: boolean; status: number; data: T }

/** ProblemDetails 或欄位驗證錯誤 */
interface Problem { title?: string; errors?: Record<string, string[]> }

export async function api<T = unknown>(method: string, path: string, body?: unknown, extraHeaders: Record<string, string> = {}): Promise<ApiResult<T>> {
  const headers: Record<string, string> = { 'Content-Type': 'application/json', ...extraHeaders }
  const token = readToken()
  if (token) headers.Authorization = `Bearer ${token}`
  // 線上示範（GitHub Pages 版，建置時 VITE_DEMO=true）：改由瀏覽器內的假 API 回應，資料是示範用假資料。
  // 一般建置時這個條件在編譯期就是 false，假 API 的程式不會被打包進去
  if (import.meta.env.VITE_DEMO === 'true') {
    const { demoApi } = await import('@/demo/server')
    const result = await demoApi(method, path, body, headers)
    if (result.status === 401 && path !== '/api/auth/login') { clearToken(); window.dispatchEvent(new Event('auth:expired')) }
    return result as ApiResult<T>
  }
  let response: Response
  try {
    response = await fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) })
  } catch {
    return { ok: false, status: 0, data: { title: '連線失敗，請確認網路或伺服器是否啟動' } as T }
  }
  const text = await response.text()
  let data: unknown = null
  try { data = text ? JSON.parse(text) : null } catch { data = { title: text } }
  if (response.status === 401 && path !== '/api/auth/login') {
    clearToken()
    window.dispatchEvent(new Event('auth:expired'))
  }
  return { ok: response.ok, status: response.status, data: data as T }
}

/** 失敗時顯示給使用者的訊息：第一個欄位驗證錯誤，或 ProblemDetails 的 title */
export function errorText(result: ApiResult<unknown>): string {
  const data = (result.data ?? {}) as Problem
  if (data.errors) {
    const first = Object.values(data.errors).flat()[0]
    if (first) return first
  }
  return data.title || `操作失敗（${result.status}）`
}

/** 刪除用的 If-Match 標頭：rowVersion 加上雙引號（強 ETag，RFC 9110） */
export const ifMatch = (rowVersion: string) => ({ 'If-Match': `"${rowVersion}"` })

export function readToken(): string | null { try { return sessionStorage.getItem(TOKEN_KEY) } catch { return null } }
export function saveToken(token: string) { try { sessionStorage.setItem(TOKEN_KEY, token) } catch { /* 隱私模式：只存在記憶體 */ } }
export function clearToken() { try { sessionStorage.removeItem(TOKEN_KEY) } catch { /* 忽略 */ } }
