<script setup lang="ts">
// 損益表（USAR）與費用輸入：老闆看公司合計（扣總部費用）或單一門市；店長看自己門市
import { computed, ref } from 'vue'
import { api, errorText } from '@/api/client'
import type { CompanyPnl, Expenses, ReportingPeriod, StorePnl } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtMoney, fmtPct, taipeiDate } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import KpiCard from '@/components/KpiCard.vue'
import PnlTable from '@/components/PnlTable.vue'

const session = useSession()
pageState.subtitle = `依美國餐飲業統一會計制度（USAR）；${session.scale.label}做到「${session.scale.pnlLabel}」`
const periods = ref<ReportingPeriod[]>([])
const periodStart = ref('')
const view = ref<string>(session.isOwner ? 'company' : String(session.me?.storeId))
const company = ref<CompanyPnl | null>(null)
const store = ref<StorePnl | null>(null)
const expenses = ref<Expenses | null>(null)
const amounts = ref<Record<string, number | ''>>({})
const error = ref('')
const expenseStore = computed(() => view.value === 'company' ? null : Number(view.value))
const groups = computed(() => [...new Set(expenses.value?.items.map(i => i.group) ?? [])])

async function loadReport() {
  const q = `periodStart=${periodStart.value}`
  const r = await api<CompanyPnl | StorePnl>('GET', `/api/reports/profit-and-loss?${q}${view.value === 'company' ? '' : `&storeId=${view.value}`}`)
  error.value = r.ok ? '' : errorText(r)
  company.value = r.ok && view.value === 'company' ? r.data as CompanyPnl : null
  store.value = r.ok && view.value !== 'company' ? r.data as StorePnl : null
  const e = await api<Expenses>('GET', `/api/expenses?${q}${expenseStore.value ? `&storeId=${expenseStore.value}` : ''}`)
  expenses.value = e.ok ? e.data : null
  amounts.value = Object.fromEntries((expenses.value?.items ?? []).map(i => [i.category, i.amount || '']))
}
withLoading(async () => {
  const r = await api<ReportingPeriod[]>('GET', `/api/reporting-periods?from=${taipeiDate(-186)}&to=${taipeiDate()}`)
  periods.value = r.ok ? [...r.data].reverse() : []
  periodStart.value = periods.value[0]?.start ?? taipeiDate()
  await loadReport()
})
const reload = () => withLoading(loadReport)
const cell = (s: StorePnl, key: string) => s.lines.find(x => x.key === key)

async function saveExpenses(e: SubmitEvent) {
  const items = Object.entries(amounts.value).map(([category, amount]) => ({ category, amount: Number(amount || 0) }))
  const body: Record<string, unknown> = { periodStart: periodStart.value, items }
  if (expenseStore.value) body.storeId = expenseStore.value
  if ((await run(e.submitter, () => api('PUT', '/api/expenses', body), '已儲存費用')).ok) await reload()
}
</script>

<template>
  <div class="row">
    <label>期間<select id="p-period" v-model="periodStart" @change="reload"><option v-for="p in periods" :key="p.start" :value="p.start">{{ p.name }}</option></select></label>
    <label v-if="session.isOwner">檢視<select id="p-view" v-model="view" @change="reload">
      <option value="company">公司合計（含總部費用）</option>
      <option v-for="s in session.stores" :key="s.storeId" :value="String(s.storeId)">{{ s.storeName }}</option>
    </select></label>
  </div>
  <div class="grid grid-2">
    <div class="stack">
      <p v-if="error" class="callout danger">{{ error }}</p>
      <template v-if="company">
        <div class="kpis">
          <KpiCard label="公司利潤" :value="fmtMoney(company.companyProfit)" :sub="`利潤率 ${fmtPct(company.companyProfitPercent)}`" :kind="company.companyProfit < 0 ? 'alert' : 'good'"
            :badge="company.companyProfit < 0 ? { text: '虧損', tone: 'alert' } : { text: '獲利', tone: 'good' }" />
          <KpiCard label="總部費用" :value="fmtMoney(company.headquartersOverhead)" sub="四牆利潤之後才扣" />
        </div>
        <div class="card"><h3>全部門市合計 <span class="muted">{{ company.periodName }}</span></h3><PnlTable :lines="company.totals" /></div>
        <div class="card"><h3>各門市</h3>
          <div class="table-wrap"><table>
            <thead><tr><th>門市</th><th v-for="t in company.totals" :key="t.key" class="num">{{ t.name }}</th></tr></thead>
            <tbody><tr v-for="s in company.stores" :key="s.storeId">
              <td><a href="#" :data-store-link="s.storeId" @click.prevent="view = String(s.storeId); reload()">{{ s.storeName }}</a></td>
              <!-- 單店沒輸入人事的門市少了人事、主要成本兩行：依合計的欄位對齊 -->
              <td v-for="t in company.totals" :key="t.key" class="num" :class="{ low: cell(s, t.key)?.overTarget, muted: !cell(s, t.key) }">
                {{ cell(s, t.key) ? fmtMoney(cell(s, t.key)!.amount) : '—' }}</td>
            </tr></tbody>
          </table></div>
        </div>
      </template>
      <div v-if="store" class="card"><h3>{{ store.storeName }} <span class="muted">{{ store.periodName }}{{ store.foodCostClosed ? '｜食材成本已結算' : '' }}</span></h3>
        <PnlTable :lines="store.lines" with-details /></div>
    </div>
    <div class="card">
      <h3>{{ expenseStore ? '輸入本期費用' : '總部費用' }} <span v-if="expenses?.closed" class="pill ok">已結算</span></h3>
      <form v-if="expenses" id="expense-form" class="stack" @submit.prevent="saveExpenses($event as SubmitEvent)">
        <template v-for="g in groups" :key="g">
          <h4>{{ g }}</h4>
          <div class="row">
            <label v-for="i in expenses.items.filter(x => x.group === g)" :key="i.category">{{ i.name }}
              <input v-model.number="amounts[i.category]" type="number" min="0" step="1" :name="i.category" :disabled="expenses.closed"></label>
          </div>
        </template>
        <p v-if="expenses.closed" class="muted">已結算的期間不能修改</p>
        <button v-else class="btn btn-primary">儲存費用</button>
      </form>
      <p class="muted">人事與費用先手動輸入（之後可串接排班與薪資系統）。勞健保等隱形成本約為薪資的 18%～25%。</p>
    </div>
  </div>
</template>
