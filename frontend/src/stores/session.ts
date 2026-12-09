// ==========================================================================
// 登入狀態（Pinia）：目前使用者、權限、系統設定、報表期間、老闆看得到的門市
// 畫面依這裡的 role（排列）、permissions（能不能顯示）、businessType 與 scale（客製化）調整
// ==========================================================================
import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { api, clearToken, readToken, saveToken, errorText } from '@/api/client'
import type { CurrentUser, LoginResponse, ReportingPeriod, Settings, StoreComparisonRow } from '@/api/types'
import { BUSINESS, SCALE } from '@/lib/business'
import { taipeiDate } from '@/lib/format'

export const useSession = defineStore('session', () => {
  const me = ref<CurrentUser | null>(null)
  const settings = ref<Settings | null>(null)
  const period = ref<ReportingPeriod | null>(null)
  const stores = ref<{ storeId: number; storeName: string }[]>([])

  const can = (permission: string) => !!me.value?.permissions.includes(permission)
  const isOwner = computed(() => me.value?.role === 'Owner')
  const business = computed(() => BUSINESS[settings.value?.businessType ?? 'FullService'])
  const scale = computed(() => SCALE[settings.value?.scale ?? 'SingleStore'])
  /** 預設操作的門市：店長、員工是自己的門市；老闆用第一家（示範用總店） */
  const defaultStoreId = computed(() => me.value?.storeId ?? stores.value[0]?.storeId ?? 1)

  async function login(username: string, password: string): Promise<string | null> {
    const result = await api<LoginResponse>('POST', '/api/auth/login', { username, password })
    if (!result.ok) return result.status === 401 ? '帳號或密碼錯誤' : errorText(result)
    saveToken(result.data.accessToken)
    return (await load()) ? null : '登入後載入資料失敗'
  }

  /** 登入後（或重新整理頁面時）載入身分、設定、期間與門市 */
  async function load(): Promise<boolean> {
    if (!readToken()) return false
    const current = await api<CurrentUser>('GET', '/api/auth/me')
    if (!current.ok) return false
    const user = current.data
    const s = await api<Settings>('GET', '/api/settings')
    settings.value = s.ok ? s.data : null
    if (user.role !== 'Staff') {
      const periods = await api<ReportingPeriod[]>('GET', `/api/reporting-periods?from=${taipeiDate()}&to=${taipeiDate()}`)
      period.value = periods.ok ? periods.data[0] ?? null : null
    }
    if (user.role === 'Owner') {
      const from = period.value?.start ?? taipeiDate(-30)
      const comparison = await api<StoreComparisonRow[]>('GET', `/api/reports/store-comparison?from=${from}&to=${taipeiDate()}`)
      stores.value = comparison.ok ? comparison.data.map(r => ({ storeId: r.storeId, storeName: r.storeName })) : []
    }
    // 最後才設定使用者：設定之後外框與首頁立刻出現並開始載入資料，這時期間、門市必須已經準備好
    me.value = user
    return true
  }

  /** 設定改變後（例如老闆換了業態）重新取得權限與設定，主題與選單跟著更新 */
  async function refresh() {
    const [current, s] = await Promise.all([api<CurrentUser>('GET', '/api/auth/me'), api<Settings>('GET', '/api/settings')])
    if (current.ok) me.value = current.data
    if (s.ok) settings.value = s.data
  }

  function logout() {
    clearToken()
    me.value = null
    settings.value = null
    stores.value = []
  }

  return { me, settings, period, stores, can, isOwner, business, scale, defaultStoreId, login, load, refresh, logout }
})
