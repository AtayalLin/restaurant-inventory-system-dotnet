<script setup lang="ts">
// 盤點：盲盤（盤點的人看不到系統數量）、送出後由店長或老闆檢視差異並確認、退回重盤或取消
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { Ingredient, InventoryCount, InventoryCountSummary } from '@/api/types'
import { useSession } from '@/stores/session'
import { COUNT_STATUS } from '@/lib/business'
import { fmtMoney, fmtPct, fmtQty, fmtTime } from '@/lib/format'
import { pageState, run, toast, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'
import Icon from '@/components/Icon.vue'

const session = useSession()
const reviewer = session.can('inventoryCounts.confirm')
pageState.subtitle = reviewer ? '盲盤：盤點的人看不到系統數量；送出後由你檢視差異並確認' : '盲盤：只輸入實際數到的數量，看不到系統數量'
const storeId = session.defaultStoreId
const history = ref<InventoryCountSummary[]>([])
const current = ref<InventoryCount | null>(null)
const ingredients = ref<Ingredient[]>([])
const scope = ref<number | ''>('')
const entered = ref<Record<number, number | ''>>({})
const editable = computed(() => current.value?.status === 'InProgress' && session.can('inventoryCounts.count'))
const reviewing = computed(() => !!current.value?.lines.some(l => l.systemQty != null))

const load = () => withLoading(async () => {
  const list = await api<InventoryCountSummary[]>('GET', '/api/inventory-counts?take=20')
  const all = list.ok ? list.data.filter(c => session.me?.storeId || c.storeId === storeId) : []
  const open = all.find(c => c.status === 'InProgress' || c.status === 'Submitted')
  history.value = all.filter(c => c !== open)
  current.value = open ? (await api<InventoryCount>('GET', `/api/inventory-counts/${open.id}`)).data : null
  entered.value = Object.fromEntries((current.value?.lines ?? []).map(l => [l.ingredientId, l.countedQty ?? '']))
  if (!open && session.can('inventoryCounts.manage')) {
    const r = await api<Ingredient[]>('GET', '/api/ingredients')
    ingredients.value = r.ok ? r.data.filter(i => session.me?.storeId || i.storeId === storeId) : []
  }
})
load()

async function start(e: SubmitEvent) {
  const body: Record<string, unknown> = scope.value ? { ingredientIds: [scope.value] } : {}
  if (session.isOwner) body.storeId = storeId
  if ((await run<{ id: number }>(e.submitter, () => api('POST', '/api/inventory-counts', body), d => `已開始盤點 #${d.id}`)).ok) await load()
}
async function save(e: MouseEvent) {
  const lines = Object.entries(entered.value).filter(([, v]) => v !== '').map(([k, v]) => ({ ingredientId: Number(k), countedQty: Number(v) }))
  if (!lines.length) { toast('請先輸入數量', true); return }
  if ((await run(e.currentTarget, () => api('PUT', `/api/inventory-counts/${current.value!.id}/lines`, { lines }), `已儲存 ${lines.length} 項`)).ok) await load()
}
async function post(e: MouseEvent, action: string, body: object, message: string) {
  if ((await run(e.currentTarget, () => api('POST', `/api/inventory-counts/${current.value!.id}/${action}`, body), message)).ok) await load()
}
function withReason(e: MouseEvent, action: 'return' | 'cancel', label: string, preset = '') {
  const reason = prompt(`${label}原因（必填）`, preset)
  if (reason) post(e, action, { reason, rowVersion: current.value!.rowVersion }, action === 'return' ? '已退回重盤' : '已取消盤點')
}
</script>

<template>
  <div v-if="!current" class="card"><h3>目前沒有進行中的盤點</h3>
    <form v-if="session.can('inventoryCounts.manage')" id="start-count" class="row" @submit.prevent="start($event as SubmitEvent)">
      <label>盤點範圍<select v-model="scope" name="scope">
        <option value="">全部食材（全盤，月底結算用）</option>
        <option v-for="i in ingredients" :key="i.id" :value="i.id">只盤 {{ i.name }}（循環盤點）</option>
      </select></label>
      <button class="btn btn-primary">開始盤點</button>
    </form>
    <p v-else class="muted">等店長開始盤點</p>
  </div>
  <div v-else class="card">
    <h3>盤點單 #{{ current.id }}（{{ current.scope === 'Full' ? '全盤' : '部分盤點' }}） <StatusPill :status="COUNT_STATUS[current.status]" />
      <span class="muted">已盤 {{ current.countedLineCount }}／{{ current.lineCount }} 項</span></h3>
    <p v-if="reviewing && current.requiresOwnerApproval" class="callout danger"><Icon class="icon-inline" name="alert" /> 差異超過門檻（或盤點中有人改過別人的數量），需要老闆確認</p>
    <p v-if="reviewing" class="callout">系統庫存價值 {{ fmtMoney(current.systemValue) }}，差異金額 <strong>{{ fmtMoney(current.varianceValue) }}</strong>（{{ fmtPct(current.variancePercent) }}）</p>
    <div class="table-wrap"><table>
      <thead><tr><th>食材</th><th class="num">盤點數量</th><template v-if="reviewing"><th class="num">系統數量</th><th class="num">差異</th><th class="num">差異金額</th></template><th>輸入</th></tr></thead>
      <tbody><tr v-for="l in current.lines" :key="l.ingredientId"><td>{{ l.name }}</td>
        <td class="num"><template v-if="editable"><input v-model.number="entered[l.ingredientId]" type="number" min="0" step="0.01" :data-line="l.ingredientId"> {{ l.unit }}</template>
          <template v-else>{{ fmtQty(l.countedQty) }} {{ l.unit }}</template></td>
        <template v-if="reviewing"><td class="num">{{ fmtQty(l.systemQty) }}</td>
          <td class="num" :class="{ low: (l.varianceQty ?? 0) < 0 }">{{ (l.varianceQty ?? 0) > 0 ? '+' : '' }}{{ fmtQty(l.varianceQty) }}</td><td class="num">{{ fmtMoney(l.varianceValue) }}</td></template>
        <td class="muted">{{ l.countedBy ? `${l.countedBy} ${fmtTime(l.countedAt)}` : '—' }}</td></tr></tbody>
    </table></div>
    <div class="row" style="margin-top:12px">
      <template v-if="editable"><button id="save-count" class="btn" @click="save">儲存數量</button>
        <button id="submit-count" class="btn btn-primary" @click="post($event, 'submit', {}, '已送出，等待確認')">送出</button></template>
      <template v-if="current.status === 'Submitted' && reviewer">
        <button id="confirm-count" class="btn btn-primary" @click="post($event, 'confirm', { rowVersion: current.rowVersion }, '已確認，庫存依差異調整')">確認並調整庫存</button>
        <button id="return-count" class="btn" @click="withReason($event, 'return', '退回', '差異太大，請再數一次')">退回重盤</button></template>
      <button v-if="reviewer" id="cancel-count" class="btn btn-danger" @click="withReason($event, 'cancel', '取消')">取消盤點</button>
    </div>
  </div>
  <div class="card"><h3>盤點紀錄</h3>
    <div class="table-wrap"><table>
      <thead><tr><th>#</th><th>範圍</th><th>狀態</th><th>開始</th><th>確認</th></tr></thead>
      <tbody><tr v-for="c in history" :key="c.id"><td>#{{ c.id }}</td><td>{{ c.scope === 'Full' ? '全盤' : '部分' }}</td>
        <td><StatusPill :status="COUNT_STATUS[c.status]" /></td><td>{{ c.started.username }} {{ fmtTime(c.started.at) }}</td><td>{{ fmtTime(c.confirmedAt) }}</td></tr>
        <tr v-if="!history.length"><td colspan="5" class="empty">還沒有盤點紀錄</td></tr></tbody>
    </table></div>
  </div>
</template>
