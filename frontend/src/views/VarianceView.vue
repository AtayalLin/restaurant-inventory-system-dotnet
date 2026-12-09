<script setup lang="ts">
// 食材差異與期間結算：實際用量＝理論（出餐）＋已登記損耗＋無法解釋（盤點短少）；結算後數字固定
import { computed, ref } from 'vue'
import { api, errorText } from '@/api/client'
import type { FoodVariance, ReportingPeriod } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtMoney, fmtPct, fmtQty, fmtTime, taipeiDate } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import KpiCard from '@/components/KpiCard.vue'
import StoreSelect from '@/components/StoreSelect.vue'

const session = useSession()
pageState.subtitle = '實際用量 ＝ 理論（出餐）＋ 已登記損耗 ＋ 無法解釋的差異（盤點短少）'
const periods = ref<ReportingPeriod[]>([])
const periodStart = ref('')
const storeId = ref(session.defaultStoreId)
const v = ref<FoodVariance | null>(null)
const error = ref('')
const period = computed(() => periods.value.find(p => p.start === periodStart.value))
const ended = computed(() => !!period.value && period.value.end < taipeiDate())
const total = computed(() => Math.max(v.value?.actualCost ?? 0, 0.0001))

async function loadReport() {
  if (!period.value) return
  const to = period.value.end > taipeiDate() ? taipeiDate() : period.value.end
  const r = await api<FoodVariance>('GET', `/api/reports/food-variance?from=${period.value.start}&to=${to}${session.isOwner ? `&storeId=${storeId.value}` : ''}`)
  v.value = r.ok ? r.data : null
  error.value = r.ok ? '' : errorText(r)
}
withLoading(async () => {
  const r = await api<ReportingPeriod[]>('GET', `/api/reporting-periods?from=${taipeiDate(-186)}&to=${taipeiDate()}`)
  periods.value = r.ok ? [...r.data].reverse() : []
  periodStart.value = periods.value[0]?.start ?? ''
  await loadReport()
})
const reload = () => withLoading(loadReport)

async function close(e: MouseEvent) {
  if (!period.value || !confirm(`結算 ${period.value.name}？結算後這一期的數字固定，費用也不能再修改。`)) return
  const body: Record<string, unknown> = { periodStart: period.value.start }
  if (session.isOwner) body.storeId = storeId.value
  if ((await run(e.currentTarget, () => api('POST', '/api/period-closings', body), '已結算')).ok) await reload()
}
</script>

<template>
  <div class="row">
    <label>期間<select id="v-period" v-model="periodStart" @change="reload"><option v-for="p in periods" :key="p.start" :value="p.start">{{ p.name }}</option></select></label>
    <StoreSelect v-if="session.isOwner" id="v-store" v-model="storeId" @update:model-value="reload" />
    <span v-if="v?.closed" class="pill ok">已結算（{{ v.closed.closedBy.username }} {{ fmtTime(v.closed.closedBy.at) }}）</span>
    <button v-else id="v-close" class="btn btn-primary" :disabled="!ended" :title="ended ? '' : '期間結束後才能結算'" @click="close">結算這一期</button>
  </div>
  <p v-if="error" class="callout danger">{{ error }}</p>
  <template v-if="v">
    <div class="kpis">
      <KpiCard label="營業額" :value="fmtMoney(v.sales)" />
      <KpiCard label="理論食材成本率" :value="fmtPct(v.theoreticalFoodCostPercent)" :sub="fmtMoney(v.theoreticalCost)" />
      <KpiCard label="實際食材成本率" :value="fmtPct(v.actualFoodCostPercent)" :sub="`目標 ${v.targetFoodCostPercent}%`"
        :kind="(v.actualFoodCostPercent ?? 0) > v.targetFoodCostPercent ? 'alert' : 'good'" />
      <KpiCard label="差異（占營業額）" :value="fmtPct(v.variancePercent)" :sub="v.varianceAlertPercent ? `提醒門檻 ${v.varianceAlertPercent}%` : '未設提醒門檻'" :kind="v.varianceAlert ? 'alert' : ''" />
    </div>
    <p v-if="session.settings?.requireFullCountToClose && !v.hasClosingFullCount && !v.closed" class="callout warn">這家店設定要求期末全盤：期間最後 7 天內還沒有完成的全盤，結算會被拒絕</p>
    <div class="card"><h3>實際食材成本的組成</h3>
      <div class="stacked" aria-label="實際食材成本組成">
        <span :style="{ width: `${v.theoreticalCost / total * 100}%`, background: 'var(--accent)' }" title="理論" />
        <span :style="{ width: `${v.wasteCost / total * 100}%`, background: '#f0a830' }" title="已登記損耗" />
        <span :style="{ width: `${Math.max(v.unexplainedCost, 0) / total * 100}%`, background: 'var(--danger)' }" title="無法解釋" />
      </div>
      <div class="legend">
        <span><i style="background:var(--accent)" />理論 {{ fmtMoney(v.theoreticalCost) }}</span>
        <span><i style="background:#f0a830" />已登記損耗 {{ fmtMoney(v.wasteCost) }}</span>
        <span><i style="background:var(--danger)" />無法解釋 {{ fmtMoney(v.unexplainedCost) }}</span>
      </div>
    </div>
    <div class="card"><h3>各食材 <span class="muted">依實際成本排序</span></h3>
      <div class="table-wrap"><table>
        <thead><tr><th>食材</th><th class="num">期初</th><th class="num">進貨</th><th class="num">期末</th><th class="num">理論</th><th class="num">損耗</th><th class="num">無法解釋</th><th class="num">實際成本</th></tr></thead>
        <tbody><tr v-for="x in v.rows" :key="x.ingredientId"><td>{{ x.name }}</td><td class="num">{{ fmtQty(x.openingQty) }}</td><td class="num">{{ fmtQty(x.purchasedQty) }}</td>
          <td class="num">{{ fmtQty(x.closingQty) }}</td><td class="num">{{ fmtQty(x.theoreticalQty) }}</td><td class="num">{{ fmtQty(x.wasteQty) }}</td>
          <td class="num" :class="{ low: x.unexplainedQty > 0 }">{{ fmtQty(x.unexplainedQty) }}</td><td class="num">{{ fmtMoney(x.actualCost) }}</td></tr>
          <tr v-if="!v.rows.length"><td colspan="8" class="empty">沒有資料</td></tr></tbody>
      </table></div>
    </div>
  </template>
</template>
