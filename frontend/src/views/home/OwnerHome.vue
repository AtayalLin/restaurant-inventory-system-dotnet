<script setup lang="ts">
// 老闆首頁（總部儀表板）
// 上排：重點數字（營業額附 14 天走勢與昨日比較、成本率附目標量尺）
// 中段：各門市營業額排行、近 14 天趨勢；下段：營業額去向、損益摘要、門市比較
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { CompanyPnl, DailySummary, PurchaseOrder, StoreComparisonRow, WasteReport } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtMoney, fmtPct, taipeiDate } from '@/lib/format'
import { changeBadge, salesBreakdown, targetBadge } from '@/lib/viz'
import { pageState, withLoading } from '@/lib/ui'
import KpiCard from '@/components/KpiCard.vue'
import BarList from '@/components/BarList.vue'
import LineChart from '@/components/LineChart.vue'
import PnlTable from '@/components/PnlTable.vue'
import StackBar from '@/components/StackBar.vue'
import Icon from '@/components/Icon.vue'

const session = useSession()
const s = computed(() => session.settings!)
pageState.subtitle = `${session.scale.label}・${session.business.label}｜${session.period?.name ?? ''}｜目標：食材 ${session.settings?.targetFoodCostPercent}%、主要成本 ${session.settings?.targetPrimeCostPercent}%`
const today = ref<DailySummary | null>(null)
const trend = ref<DailySummary | null>(null)
const stores = ref<StoreComparisonRow[]>([])
const ownerPending = ref(0)
const pnl = ref<CompanyPnl | null>(null)
const waste = ref<WasteReport | null>(null)
const prime = computed(() => pnl.value?.totals.find(l => l.key === 'primeCost'))
const costOver = computed(() => today.value?.total.foodCostPercent != null && today.value.total.foodCostPercent > s.value.targetFoodCostPercent)
const sortedStores = computed(() => [...stores.value].sort((a, b) => b.sales - a.sales))
// 近 14 天的每日營業額：卡片迷你趨勢、和昨天比較都用這組資料
const days = computed(() => trend.value?.days ?? [])
const salesBadge = computed(() => days.value.length > 1 ? changeBadge(days.value.at(-1)!.sales, days.value.at(-2)!.sales) : null)
const breakdown = computed(() => pnl.value ? salesBreakdown(pnl.value) : null)

withLoading(async () => {
  const d = taipeiDate()
  const start = session.period?.start ?? d
  const [t, tr, st, p, pl, w] = await Promise.all([
    api<DailySummary>('GET', `/api/reports/daily-summary?from=${d}&to=${d}`),
    api<DailySummary>('GET', `/api/reports/daily-summary?from=${taipeiDate(-13)}&to=${d}`),
    api<StoreComparisonRow[]>('GET', `/api/reports/store-comparison?from=${start}&to=${d}`),
    api<PurchaseOrder[]>('GET', '/api/purchase-orders?status=Pending&take=100'),
    api<CompanyPnl>('GET', `/api/reports/profit-and-loss?periodStart=${start}`),
    api<WasteReport>('GET', `/api/reports/waste?from=${start}&to=${d}`),
  ])
  today.value = t.ok ? t.data : null
  trend.value = tr.ok ? tr.data : null
  stores.value = st.ok ? st.data : []
  ownerPending.value = p.ok ? p.data.filter(o => o.approvalLevel === 'Owner').length : 0
  pnl.value = pl.ok ? pl.data : null
  waste.value = w.ok ? w.data : null
})
</script>

<template>
  <div class="kpis">
    <KpiCard label="今日營業額（全部門市）" :value="fmtMoney(today?.total.sales)" :sub="`${today?.total.servings ?? 0} ${session.business.unit}・近 14 天走勢`"
      :badge="salesBadge" :spark="days.map(x => x.sales)" />
    <KpiCard label="今日食材成本率" :value="fmtPct(today?.total.foodCostPercent)" :sub="`目標 ${s.targetFoodCostPercent}% 以下`" :kind="costOver ? 'alert' : 'good'"
      :badge="targetBadge(today?.total.foodCostPercent, s.targetFoodCostPercent)" :meter="{ value: today?.total.foodCostPercent, target: s.targetFoodCostPercent }" />
    <KpiCard v-if="prime" label="本期主要成本率" :value="fmtPct(prime.percentOfSales)" :sub="`食材＋人事，目標 ${s.targetPrimeCostPercent}% 以下`" :kind="prime.overTarget ? 'alert' : 'good'"
      :badge="targetBadge(prime.percentOfSales, s.targetPrimeCostPercent)" :meter="{ value: prime.percentOfSales, target: s.targetPrimeCostPercent }" />
    <KpiCard v-if="pnl" label="本期公司利潤" :value="fmtMoney(pnl.companyProfit)" :sub="`${session.scale.pnlLabel}${pnl.headquartersOverhead ? '、已扣總部費用' : ''}`"
      :kind="pnl.companyProfit < 0 ? 'alert' : ''"
      :badge="pnl.companyProfitPercent == null ? null : { text: `利潤率 ${fmtPct(pnl.companyProfitPercent)}`, tone: pnl.companyProfit < 0 ? 'alert' : 'good' }" />
    <KpiCard label="待老闆核准" :value="String(ownerPending)" sub="超出規則的叫貨單" :kind="ownerPending ? 'alert' : ''"
      :badge="ownerPending ? { text: '要處理', tone: 'alert' } : { text: '沒有待辦', tone: 'good' }" />
    <KpiCard v-if="session.business.focus === 'waste' && waste" label="本期損耗占營業額" :value="fmtPct(waste.wastePercentOfSales)"
      sub="吃到飽最該盯的數字" :kind="(waste.wastePercentOfSales ?? 0) > 3 ? 'alert' : ''" :badge="targetBadge(waste.wastePercentOfSales, 3)" />
  </div>
  <div class="grid grid-2">
    <div class="card"><h3>各門市本期營業額 <span class="muted">{{ session.period?.name }}</span></h3>
      <BarList :rows="sortedStores" :label="r => r.storeName" :value="r => r.sales" share /></div>
    <div class="card"><h3>近 14 天營業額（全部門市）</h3>
      <LineChart :points="days.map(d => ({ label: d.date.slice(5), value: d.sales }))" summary summary-label="14 天合計" /></div>
  </div>
  <div v-if="breakdown" class="card">
    <h3>本期每 100 元營業額的去向 <span class="muted">{{ pnl?.periodName }}・依損益表</span></h3>
    <StackBar :parts="breakdown" name="本期營業額的去向" />
  </div>
  <div v-if="pnl" class="card">
    <h3>本期損益摘要 <RouterLink class="btn btn-sm" to="/pnl">完整損益表 →</RouterLink></h3>
    <PnlTable :lines="pnl.totals" />
    <p class="muted">總部費用 {{ fmtMoney(pnl.headquartersOverhead) }}；公司利潤 <strong>{{ fmtMoney(pnl.companyProfit) }}</strong>（{{ fmtPct(pnl.companyProfitPercent) }}）</p>
  </div>
  <div v-if="s.scale !== 'SingleStore'" class="card"><h3>門市比較</h3>
    <div class="table-wrap"><table>
      <thead><tr><th>門市</th><th class="num">營業額</th><th class="num">食材成本率</th><th class="num">進貨</th><th class="num">庫存價值</th><th class="num">拒收筆數</th></tr></thead>
      <tbody><tr v-for="r in sortedStores" :key="r.storeId"><td>{{ r.storeName }}</td><td class="num">{{ fmtMoney(r.sales) }}</td>
        <td class="num" :class="{ low: (r.foodCostPercent ?? 0) > s.targetFoodCostPercent }">{{ fmtPct(r.foodCostPercent) }}<Icon v-if="(r.foodCostPercent ?? 0) > s.targetFoodCostPercent" class="icon-inline" name="alert" label="超過目標" /></td>
        <td class="num">{{ fmtMoney(r.purchaseAmount) }}</td><td class="num">{{ fmtMoney(r.inventoryValue) }}</td>
        <td class="num"><span v-if="r.rejectedReceiptLines" class="pill warn">{{ r.rejectedReceiptLines }}</span><span v-else class="muted">0</span></td></tr></tbody>
    </table></div>
  </div>
</template>
