<script setup lang="ts">
// 外框：登入畫面、側欄（依身分排列的選單）、頂部標題、手機分頁列、通知。
// body 上標記目前的身分、業態、規模：CSS 依此切換主題，E2E 測試也讀得到
import { computed, nextTick, onMounted, ref, watchEffect } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useSession } from '@/stores/session'
import { NAV, visibleNav } from '@/router'
import { ROLE_TEXT } from '@/lib/business'
import { pageState, toastState, withLoading } from '@/lib/ui'
import { readToken } from '@/api/client'
import { taipeiDate } from '@/lib/format'
import { theme, toggleTheme } from '@/lib/theme'
import Icon from '@/components/Icon.vue'
import DemoBanner from '@/demo/DemoBanner.vue'
import { DEMO_MODE } from '@/demo/mode'

const session = useSession()
const route = useRoute()
const router = useRouter()
const ready = ref(false)
const username = ref('')
const password = ref('')
const loginError = ref('')
const submitting = ref(false)
const passwordInput = ref<HTMLInputElement>()

const nav = computed(() => visibleNav(session))
const today = taipeiDate().replaceAll('-', ' / ')
const title = computed(() => NAV.find(n => n.key === route.name)?.text(session) ?? '')

watchEffect(() => {
  document.body.dataset.role = session.me?.role ?? 'guest'
  document.body.dataset.type = session.settings?.businessType ?? 'FullService'
  document.body.dataset.scale = session.settings?.scale ?? 'SingleStore'
})

async function submit() {
  loginError.value = ''
  submitting.value = true
  // 載入中標記涵蓋「登入 → 外框出現 → 首頁開始載入」：中間不會短暫消失
  await withLoading(async () => {
    loginError.value = (await session.login(username.value.trim(), password.value)) ?? ''
    if (!loginError.value) { await router.replace({ name: 'home' }); await nextTick() }
  })
  submitting.value = false
}

function pick(user: string) { username.value = user; passwordInput.value?.focus() }

// 線上示範版的一鍵登入：示範 API 不檢查密碼，直接以該身分進入
const DEMO_LOGINS = [
  { user: 'boss', label: '老闆', hint: '三家門市的經營數字、損益表，核准超出規則的叫貨單' },
  { user: 'manager1', label: '店長', hint: '高雄總店的叫貨、收貨、盤點確認、食材差異' },
  { user: 'staff1', label: '店員', hint: '出餐扣庫存、收貨、盲盤輸入，看不到任何金額' },
]
function demoLogin(user: string) { username.value = user; password.value = 'demo'; submit() }

function logout() { session.logout(); router.replace('/home') }

onMounted(async () => {
  window.addEventListener('auth:expired', () => { session.logout(); loginError.value = '登入已過期，請重新登入' })
  // 回到這個分頁時重新取得權限（老闆在別處改了設定，選單會跟著更新）
  document.addEventListener('visibilitychange', () => { if (!document.hidden && session.me) session.refresh() })
  if (readToken()) await withLoading(async () => { await session.load(); await nextTick() })
  ready.value = true
})
</script>

<template>
  <!-- 線上示範版（GitHub Pages）才顯示：標示畫面上的資料是示範用假資料 -->
  <DemoBanner v-if="DEMO_MODE" />
  <!-- 登入畫面 -->
  <section v-if="ready && !session.me" class="login-view">
    <aside class="login-hero" aria-hidden="true">
      <span class="eyebrow">Restaurant Inventory · Ledger</span>
      <div>
        <h2>每一克食材，<br>都記在<em>帳上</em>。</h2>
        <p class="lede">從叫貨、收貨、出餐扣庫存、損耗、盤點，到食材差異與損益表。單店、多店到連鎖，速食、飲料、正餐、吃到飽，同一套系統依業態調整畫面。</p>
      </div>
      <ul class="ledger-list">
        <li><b>01</b><span>出餐依配方自動扣庫存，低於安全量立即提醒</span></li>
        <li><b>02</b><span>叫貨核准、分批收貨、盤點結算，每筆異動都有紀錄</span></li>
        <li><b>03</b><span>理論用量對照實際用量，找出看不見的食材損失</span></li>
        <li><b>04</b><span>依規模呈現毛利、營業利益到四牆 EBITDA</span></li>
      </ul>
    </aside>
    <div class="login-panel">
    <div class="login-card">
      <div class="brand">
        <span class="brand-mark" aria-hidden="true">庫</span>
        <div>
          <h1>餐飲進銷存</h1>
          <p>叫貨、收貨、出餐、盤點到損益，一套系統依餐廳類型調整</p>
        </div>
      </div>
      <form class="stack" @submit.prevent="submit">
        <label>帳號<input id="login-username" v-model="username" autocomplete="username" required></label>
        <label>密碼<input id="login-password" ref="passwordInput" v-model="password" type="password" autocomplete="current-password" required></label>
        <button id="login-submit" type="submit" class="btn btn-primary btn-lg" :disabled="submitting">登入</button>
        <p id="login-error" class="form-error" role="alert">{{ loginError }}</p>
      </form>
      <div v-if="DEMO_MODE" id="demo-logins" class="demo-accounts">
        <p>選一個身分直接進入（示範用假資料，不需要密碼）</p>
        <div class="demo-logins">
          <button v-for="d in DEMO_LOGINS" :key="d.user" type="button" class="demo-login" :data-demo-login="d.user" :disabled="submitting" @click="demoLogin(d.user)">
            <strong>{{ d.label }}</strong><small>{{ d.hint }}</small>
          </button>
        </div>
      </div>
      <div v-else class="demo-accounts">
        <p>示範帳號（點一下帶入）</p>
        <div class="chips">
          <button type="button" class="chip" data-user="boss" @click="pick('boss')">老闆 boss</button>
          <button type="button" class="chip" data-user="manager1" @click="pick('manager1')">店長 manager1</button>
          <button type="button" class="chip" data-user="staff1" @click="pick('staff1')">店員 staff1</button>
        </div>
      </div>
    </div>
    </div>
  </section>

  <!-- 登入後的外框 -->
  <div v-else-if="session.me" class="app-view">
    <aside class="sidebar">
      <div class="sidebar-brand">
        <span class="brand-mark" aria-hidden="true">庫</span>
        <div>
          <strong>餐飲進銷存</strong>
          <small id="business-label">{{ session.settings ? `${session.scale.label}・${session.business.label}` : '' }}</small>
        </div>
      </div>
      <nav id="nav" class="nav" aria-label="主要功能">
        <RouterLink v-for="item in nav" :key="item.key" :to="`/${item.key}`" :data-page="item.key" active-class="active">
          <Icon class="ico" :name="item.icon" /><span>{{ item.text(session) }}</span>
        </RouterLink>
      </nav>
      <div class="sidebar-foot">
        <div class="whoami"><span class="role-badge">{{ ROLE_TEXT[session.me.role] }}</span><span id="who">{{ session.me.username }}</span></div>
        <button id="logout" class="btn btn-ghost btn-sm" @click="logout">登出</button>
      </div>
    </aside>
    <main class="main">
      <header class="topbar">
        <div>
          <h2 id="page-title">{{ title }}</h2>
          <p id="page-subtitle" class="muted">{{ pageState.subtitle }}</p>
        </div>
        <div class="topbar-right">
          <div class="topbar-date" aria-hidden="true">{{ today }}<br>{{ ROLE_TEXT[session.me.role] }}・{{ session.me.username }}</div>
          <!-- 淺色／深色切換：圖示顯示「按下去會變成」的主題 -->
          <button id="theme-toggle" type="button" class="theme-toggle" :aria-label="theme === 'dark' ? '切換成淺色' : '切換成深色'"
            :title="theme === 'dark' ? '切換成淺色' : '切換成深色'" @click="toggleTheme">
            <svg v-if="theme === 'dark'" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true">
              <circle cx="12" cy="12" r="4" /><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" /></svg>
            <svg v-else viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z" /></svg>
          </button>
        </div>
      </header>
      <div id="page" class="page">
        <RouterView :key="route.fullPath" />
      </div>
    </main>
    <nav id="tabbar" class="tabbar" aria-label="主要功能（手機）">
      <RouterLink v-for="item in nav" :key="item.key" :to="`/${item.key}`" :data-page="item.key" active-class="active">
        <Icon class="ico" :name="item.icon" /><span>{{ item.text(session) }}</span>
      </RouterLink>
    </nav>
  </div>

  <div id="toast" class="toast" :class="{ show: toastState.visible, error: toastState.error }" role="status" aria-live="polite">{{ toastState.message }}</div>
</template>
