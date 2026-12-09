<script setup lang="ts">
// 營運報表：每日快報、商品排行、損耗（金額用當時的單價與售價）
import { ref } from 'vue'
import { api, errorText } from '@/api/client'
import type { DailySummary, ProductSalesRow, WasteReport } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtMoney, fmtPct, fmtQty, taipeiDate } from '@/lib/format'
import { pageState, withLoading } from '@/lib/ui'
import BarList from '@/components/BarList.vue'
import LineChart from '@/components/LineChart.vue'

const session = useSession()
pageState.subtitle = '依期間查詢；金額用當時的單價與售價計算'
const tab = ref<'daily' | 'products' | 'waste'>('daily')
const from = ref(session.period?.start ?? taipeiDate(-6))
const to = ref(taipeiDate())
const daily = ref<DailySummary | null>(null)
const products = ref<ProductSalesRow[]>([])
const waste = ref<WasteReport | null>(null)
const error = ref('')

const load = () => withLoading(async () => {
  error.value = ''
  const q = `from=${from.value}&to=${to.value}`
  if (tab.value === 'daily') { const r = await api<DailySummary>('GET', `/api/reports/daily-summary?${q}`); daily.value = r.ok ? r.data : null; if (!r.ok) error.value = errorText(r) }
  else if (tab.value === 'products') { const r = await api<ProductSalesRow[]>('GET', `/api/reports/product-sales?${q}`); products.value = r.ok ? r.data : []; if (!r.ok) error.value = errorText(r) }
  else { const r = await api<WasteReport>('GET', `/api/reports/waste?${q}`); waste.value = r.ok ? r.data : null; if (!r.ok) error.value = errorText(r) }
})
load()
function select(t: typeof tab.value) { tab.value = t; load() }
</script>

<template>
  <div class="row">
    <div class="tabs">
      <button v-for="[k, t] in ([['daily', '每日快報'], ['products', '商品排行'], ['waste', '損耗']] as const)" :key="k" :data-tab="k" :class="{ active: tab === k }" @click="select(k)">{{ t }}</button>
    </div>
    <label>從<input id="r-from" v-model="from" type="date"></label><label>到<input id="r-to" v-model="to" type="date"></label>
    <button id="r-go" class="btn" @click="load">查詢</button>
  </div>
  <div class="card">
    <p v-if="error" class="callout danger">{{ error }}</p>
    <template v-else-if="tab === 'daily' && daily">
      <LineChart :points="daily.days.map(d => ({ label: d.date.slice(5), value: d.sales }))" />
      <div class="table-wrap"><table>
        <thead><tr><th>日期</th><th class="num">份數</th><th class="num">營業額</th><th class="num">食材成本</th><th class="num">成本率</th><th class="num">進貨</th><th class="num">比上週</th></tr></thead>
        <tbody><tr v-for="d in daily.days" :key="d.date"><td>{{ d.date }}</td><td class="num">{{ d.servings }}</td><td class="num">{{ fmtMoney(d.sales) }}</td>
          <td class="num">{{ fmtMoney(d.foodCost) }}</td><td class="num">{{ fmtPct(d.foodCostPercent) }}</td><td class="num">{{ fmtMoney(d.purchaseAmount) }}</td><td class="num">{{ fmtPct(d.salesChangePercent) }}</td></tr></tbody>
      </table></div>
    </template>
    <div v-else-if="tab === 'products'" class="table-wrap"><table>
      <thead><tr><th>商品</th><th class="num">份數</th><th class="num">營業額</th><th class="num">成本率</th><th class="num">毛利</th><th class="num">占比</th></tr></thead>
      <tbody><tr v-for="p in products" :key="p.productId"><td>{{ p.name }}</td><td class="num">{{ p.servings }}</td><td class="num">{{ fmtMoney(p.sales) }}</td>
        <td class="num">{{ fmtPct(p.foodCostPercent) }}</td><td class="num">{{ fmtMoney(p.grossProfit) }}</td><td class="num">{{ fmtPct(p.salesSharePercent) }}</td></tr>
        <tr v-if="!products.length"><td colspan="6" class="empty">沒有資料</td></tr></tbody>
    </table></div>
    <template v-else-if="tab === 'waste' && waste">
      <p class="callout">損耗合計 <strong>{{ fmtMoney(waste.totalCost) }}</strong>，占營業額 {{ fmtPct(waste.wastePercentOfSales) }}</p>
      <BarList :rows="waste.byReason" :label="x => x.reasonText" :value="x => x.cost" />
      <h4 style="margin:16px 0 8px">依食材</h4>
      <div class="table-wrap"><table>
        <thead><tr><th>食材</th><th class="num">數量</th><th class="num">金額</th></tr></thead>
        <tbody><tr v-for="x in waste.byIngredient" :key="x.ingredientId"><td>{{ x.name }}</td><td class="num">{{ fmtQty(x.quantity) }} {{ x.unit }}</td><td class="num">{{ fmtMoney(x.cost) }}</td></tr></tbody>
      </table></div>
    </template>
  </div>
</template>
