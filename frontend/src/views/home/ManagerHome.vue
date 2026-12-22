<script setup lang="ts">
// 店長首頁：今日重點數字（營業額附 14 天走勢、成本率附目標量尺）、待辦、近 14 天營業額
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { DailySummary, FoodVariance, InventoryCountSummary, LowStockRow, PurchaseOrder } from '@/api/types'
import { useSession } from '@/stores/session'
import { COUNT_STATUS } from '@/lib/business'
import { fmtMoney, fmtPct, taipeiDate } from '@/lib/format'
import { pageState, withLoading } from '@/lib/ui'
import { changeBadge, targetBadge } from '@/lib/viz'
import KpiCard from '@/components/KpiCard.vue'
import LineChart from '@/components/LineChart.vue'
import StatusPill from '@/components/StatusPill.vue'

const session = useSession()
pageState.subtitle = `${session.scale.label}・${session.business.label}｜${session.period?.name ?? ''}`
const today = ref<DailySummary | null>(null)
const trend = ref<DailySummary | null>(null)
const pending = ref(0)
const openCount = ref<InventoryCountSummary | null>(null)
const lowCount = ref(0)
const variance = ref<FoodVariance | null>(null)
const target = computed(() => session.settings?.targetFoodCostPercent ?? 0)
const days = computed(() => trend.value?.days ?? [])
const salesBadge = computed(() => days.value.length > 1 ? changeBadge(days.value.at(-1)!.sales, days.value.at(-2)!.sales) : null)
const costOver = computed(() => today.value?.total.foodCostPercent != null && today.value.total.foodCostPercent > target.value)

withLoading(async () => {
  const d = taipeiDate()
  const [t, tr, p, c, l, v] = await Promise.all([
    api<DailySummary>('GET', `/api/reports/daily-summary?from=${d}&to=${d}`),
    api<DailySummary>('GET', `/api/reports/daily-summary?from=${taipeiDate(-13)}&to=${d}`),
    api<PurchaseOrder[]>('GET', '/api/purchase-orders?status=Pending&take=50'),
    api<InventoryCountSummary[]>('GET', '/api/inventory-counts?take=5'),
    api<LowStockRow[]>('GET', '/api/reports/low-stock'),
    session.period ? api<FoodVariance>('GET', `/api/reports/food-variance?from=${session.period.start}&to=${d}`) : Promise.resolve(null),
  ])
  today.value = t.ok ? t.data : null
  trend.value = tr.ok ? tr.data : null
  pending.value = p.ok ? p.data.length : 0
  openCount.value = c.ok ? c.data.find(x => x.status === 'InProgress' || x.status === 'Submitted') ?? null : null
  lowCount.value = l.ok ? l.data.length : 0
  variance.value = v?.ok ? v.data : null
})
</script>

<template>
  <div class="kpis">
    <KpiCard label="今日營業額" :value="fmtMoney(today?.total.sales)" :sub="`${today?.total.servings ?? 0} ${session.business.unit}・近 14 天走勢`"
      :badge="salesBadge" :spark="days.map(x => x.sales)" />
    <KpiCard label="今日食材成本率" :value="fmtPct(today?.total.foodCostPercent)" :sub="`目標 ${target}% 以下`" :kind="costOver ? 'alert' : 'good'"
      :badge="targetBadge(today?.total.foodCostPercent, target)" :meter="{ value: today?.total.foodCostPercent, target }" />
    <KpiCard label="今日進貨" :value="fmtMoney(today?.total.purchaseAmount)" sub="拒收不計・近 14 天走勢" :spark="days.map(x => x.purchaseAmount)" />
    <KpiCard v-if="variance" label="本期食材差異" :value="fmtPct(variance.variancePercent)" sub="實際 − 理論，占營業額" :kind="variance.varianceAlert ? 'alert' : ''"
      :badge="variance.varianceAlert ? { text: '超過提醒門檻', tone: 'alert' } : variance.varianceAlertPercent ? { text: '在門檻內', tone: 'good' } : null" />
  </div>
  <div class="grid grid-2">
    <div class="card"><h3>待辦</h3>
      <div class="todo">
        <RouterLink to="/orders"><span>待核准的叫貨單</span><strong class="count-badge" :class="{ hot: pending }">{{ pending }}</strong></RouterLink>
        <RouterLink to="/count"><span>盤點</span>
          <span v-if="openCount"><StatusPill :status="COUNT_STATUS[openCount.status]" /> <span class="muted">#{{ openCount.id }}</span></span>
          <span v-else class="muted">本期記得盤點</span></RouterLink>
        <RouterLink to="/stock"><span>低於安全庫存</span><strong class="count-badge" :class="{ hot: lowCount }">{{ lowCount }}</strong></RouterLink>
        <RouterLink v-if="variance?.varianceAlert" to="/variance"><span>食材差異超過提醒門檻</span><span class="pill danger">要檢查</span></RouterLink>
      </div>
    </div>
    <div class="card"><h3>近 14 天營業額</h3><LineChart :points="days.map(d => ({ label: d.date.slice(5), value: d.sales }))" summary summary-label="14 天合計" /></div>
  </div>
</template>
