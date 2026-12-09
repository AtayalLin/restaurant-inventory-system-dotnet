<script setup lang="ts">
// 叫貨單：列表、內容、核准（店長只能核准規則內的單）、取消、短收結案、建立
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { Ingredient, PurchaseOrder } from '@/api/types'
import { useSession } from '@/stores/session'
import { PO_STATUS } from '@/lib/business'
import { fmtMoney, fmtQty, fmtTime } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'

const session = useSession()
pageState.subtitle = session.can('costs.view') ? '店長可以核准規則內的單；超出規則的單要老闆核准' : '看得到單據狀態，看不到金額'
const orders = ref<PurchaseOrder[]>([])
const ingredients = ref<Ingredient[]>([])
const selected = ref<PurchaseOrder | null>(null)
const closeReason = ref('')
const lines = ref([{ ingredientId: 0, quantity: 0 }])
const note = ref('')
const storeIngredients = computed(() => ingredients.value.filter(i => session.me?.storeId || i.storeId === session.defaultStoreId))

const load = () => withLoading(async () => {
  const [o, i] = await Promise.all([api<PurchaseOrder[]>('GET', '/api/purchase-orders?take=50'), api<Ingredient[]>('GET', '/api/ingredients')])
  orders.value = o.ok ? o.data : []
  ingredients.value = i.ok ? i.data : []
  if (!lines.value[0]!.ingredientId && storeIngredients.value[0]) lines.value[0]!.ingredientId = storeIngredients.value[0].id
  if (selected.value) selected.value = orders.value.find(x => x.id === selected.value!.id) ?? selected.value
})
load()

const canApprove = (o: PurchaseOrder) => o.status === 'Pending' && session.can('purchaseOrders.approve')
  && (o.approvalLevel === 'Manager' || session.can('purchaseOrders.approveOwnerLevel'))

async function act(o: PurchaseOrder, action: 'approve' | 'cancel' | 'close', e: MouseEvent) {
  const body = action === 'approve' ? { rowVersion: o.rowVersion } : action === 'cancel' ? { reason: '畫面取消' } : { reason: closeReason.value }
  const r = await run<PurchaseOrder>(e.currentTarget, () => api('POST', `/api/purchase-orders/${o.id}/${action}`, body),
    { approve: '已核准', cancel: '已取消', close: '已短收結案' }[action])
  if (r.ok) { selected.value = r.data; await load() }
}

async function create(e: SubmitEvent) {
  const body: Record<string, unknown> = { note: note.value || null, lines: lines.value }
  if (session.isOwner) body.storeId = session.defaultStoreId
  const r = await run<PurchaseOrder>(e.submitter, () => api('POST', '/api/purchase-orders', body), d => `已建立叫貨單 #${d.id}`)
  if (r.ok) { selected.value = r.data; note.value = ''; lines.value = [{ ingredientId: storeIngredients.value[0]?.id ?? 0, quantity: 0 }]; await load() }
}
</script>

<template>
  <div class="grid grid-2">
    <div class="card"><h3>叫貨單 <span class="muted">最新 50 張</span></h3>
      <div class="table-wrap"><table>
        <thead><tr><th>#</th><th>狀態</th><th>核准層級</th><th class="num">金額</th><th>建立</th></tr></thead>
        <tbody>
          <tr v-for="o in orders" :key="o.id" class="clickable" :class="{ selected: selected?.id === o.id }" :data-id="o.id" @click="selected = o">
            <td>#{{ o.id }}</td><td><StatusPill :status="PO_STATUS[o.status]" /></td>
            <td><StatusPill v-if="o.approvalLevel === 'Owner'" :status="['需要老闆', 'warn']" /><template v-else>店長</template></td>
            <td class="num">{{ fmtMoney(o.totalAmount) }}</td><td>{{ o.created.username }} {{ fmtTime(o.created.at) }}</td>
          </tr>
          <tr v-if="!orders.length"><td colspan="5" class="empty">還沒有叫貨單</td></tr>
        </tbody>
      </table></div>
    </div>
    <div class="stack">
      <div id="order-detail" class="card">
        <template v-if="selected">
          <h3>叫貨單 #{{ selected.id }} <StatusPill :status="PO_STATUS[selected.status]" /></h3>
          <p v-if="selected.approvalReason" class="callout">{{ selected.approvalReason }}</p>
          <p v-for="w in selected.warnings" :key="w" class="callout warn">{{ w }}</p>
          <div class="table-wrap"><table>
            <thead><tr><th>食材</th><th class="num">叫貨</th><th class="num">已收</th><th class="num">金額</th></tr></thead>
            <tbody><tr v-for="l in selected.lines" :key="l.ingredientId"><td>{{ l.ingredientName }}</td>
              <td class="num">{{ fmtQty(l.orderedQty) }} {{ l.unit }}</td><td class="num">{{ fmtQty(l.receivedQty) }}</td><td class="num">{{ fmtMoney(l.amount) }}</td></tr></tbody>
          </table></div>
          <p class="muted">合計 {{ fmtMoney(selected.totalAmount) }}｜建立：{{ selected.created.username }}<template v-if="selected.approved">｜核准：{{ selected.approved.username }}</template></p>
          <div class="row">
            <button v-if="canApprove(selected)" class="btn btn-primary" data-act="approve" @click="act(selected, 'approve', $event)">核准</button>
            <span v-if="selected.status === 'Pending' && selected.approvalLevel === 'Owner' && !session.can('purchaseOrders.approveOwnerLevel')" class="pill warn">等待老闆核准</span>
            <button v-if="['Pending', 'Approved'].includes(selected.status) && session.can('purchaseOrders.cancel')" class="btn btn-danger" data-act="cancel" @click="act(selected, 'cancel', $event)">取消</button>
            <template v-if="selected.status === 'PartiallyReceived' && session.can('purchaseOrders.close')">
              <input id="close-reason" v-model="closeReason" placeholder="短收結案原因"><button class="btn" data-act="close" @click="act(selected, 'close', $event)">短收結案</button>
            </template>
          </div>
        </template>
        <template v-else><h3>單據內容</h3><p class="muted">點左邊的叫貨單查看</p></template>
      </div>
      <div v-if="session.can('purchaseOrders.create')" class="card"><h3>建立叫貨單</h3>
        <form id="new-order" class="stack" @submit.prevent="create($event as SubmitEvent)">
          <div v-for="(line, idx) in lines" :key="idx" class="row">
            <label>食材<select v-model.number="line.ingredientId">
              <option v-for="i in storeIngredients" :key="i.id" :value="i.id">{{ i.name }}（{{ i.unit }}）{{ i.suggestedOrderQty ? `｜建議 ${fmtQty(i.suggestedOrderQty)}` : '' }}</option>
            </select></label>
            <label>數量<input v-model.number="line.quantity" type="number" min="0.01" step="0.01" required></label>
          </div>
          <div class="row"><button type="button" class="btn btn-sm" @click="lines.push({ ingredientId: storeIngredients[0]?.id ?? 0, quantity: 0 })">＋ 加一項</button></div>
          <label>備註<input v-model="note" maxlength="200"></label>
          <button class="btn btn-primary">送出叫貨單</button>
        </form>
      </div>
    </div>
  </div>
</template>
