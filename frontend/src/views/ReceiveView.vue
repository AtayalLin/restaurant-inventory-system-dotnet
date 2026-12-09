<script setup lang="ts">
// 收貨：選擇已核准（或部分到貨）的叫貨單，輸入實收與拒收；拒收不入庫，要寫原因
import { ref } from 'vue'
import { api } from '@/api/client'
import type { PurchaseOrder } from '@/api/types'
import { PO_STATUS } from '@/lib/business'
import { fmtQty } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'

pageState.subtitle = '實收入庫；壞掉的拒收並寫原因（拒收不入庫）'
const orders = ref<PurchaseOrder[]>([])
const selected = ref<PurchaseOrder | null>(null)
const inputs = ref<{ ingredientId: number; name: string; unit: string; remain: number; accepted: number; rejected: number; reason: string }[]>([])

const load = () => withLoading(async () => {
  const [a, p] = await Promise.all([api<PurchaseOrder[]>('GET', '/api/purchase-orders?status=Approved&take=50'), api<PurchaseOrder[]>('GET', '/api/purchase-orders?status=PartiallyReceived&take=50')])
  orders.value = [...(a.ok ? a.data : []), ...(p.ok ? p.data : [])]
})
load()

function choose(o: PurchaseOrder) {
  selected.value = o
  inputs.value = o.lines.map(l => {
    const remain = Math.max(l.orderedQty - l.receivedQty, 0)
    return { ingredientId: l.ingredientId, name: l.ingredientName, unit: l.unit, remain, accepted: remain, rejected: 0, reason: '' }
  })
}

async function receive(e: SubmitEvent) {
  const o = selected.value!
  const lines = inputs.value.filter(l => l.accepted > 0 || l.rejected > 0)
    .map(l => ({ ingredientId: l.ingredientId, acceptedQty: l.accepted, rejectedQty: l.rejected, rejectReason: l.reason || null }))
  if ((await run(e.submitter, () => api('POST', `/api/purchase-orders/${o.id}/receipts`, { rowVersion: o.rowVersion, lines }), '已收貨入庫')).ok) {
    selected.value = null
    await load()
  }
}
</script>

<template>
  <div class="grid grid-2">
    <div class="card"><h3>可以收貨的叫貨單</h3>
      <div class="table-wrap"><table>
        <thead><tr><th>#</th><th>狀態</th><th>品項</th></tr></thead>
        <tbody>
          <tr v-for="o in orders" :key="o.id" class="clickable" :class="{ selected: selected?.id === o.id }" :data-id="o.id" @click="choose(o)">
            <td>#{{ o.id }}</td><td><StatusPill :status="PO_STATUS[o.status]" /></td><td>{{ o.lines.map(l => l.ingredientName).join('、') }}</td>
          </tr>
          <tr v-if="!orders.length"><td colspan="3" class="empty">目前沒有待收貨的單</td></tr>
        </tbody>
      </table></div>
    </div>
    <div id="receipt-form" class="card">
      <template v-if="selected">
        <h3>叫貨單 #{{ selected.id }} 點收</h3>
        <form class="stack" @submit.prevent="receive($event as SubmitEvent)">
          <fieldset v-for="l in inputs" :key="l.ingredientId" class="row" style="border:1px solid var(--line);border-radius:10px;padding:10px">
            <legend>{{ l.name }}（還沒到 {{ fmtQty(l.remain) }} {{ l.unit }}）</legend>
            <label>實收<input v-model.number="l.accepted" name="accepted" type="number" min="0" step="0.01"></label>
            <label>拒收<input v-model.number="l.rejected" name="rejected" type="number" min="0" step="0.01"></label>
            <label>拒收原因<input v-model="l.reason" name="reason" maxlength="200"></label>
          </fieldset>
          <button class="btn btn-primary btn-lg">確認收貨</button>
        </form>
      </template>
      <template v-else><h3>點收</h3><p class="muted">點左邊的叫貨單開始點收</p></template>
    </div>
  </div>
</template>
