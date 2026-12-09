<script setup lang="ts">
// 損耗：原因只能從固定清單選；每次登記帶請求編號，網路重送只會扣一次（成功才換新編號）
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { Ingredient, WasteEntry } from '@/api/types'
import { useSession } from '@/stores/session'
import { WASTE_REASONS } from '@/lib/business'
import { fmtMoney, fmtQty, fmtTime, taipeiDate, uuid } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'

const session = useSession()
pageState.subtitle = '原因只能從固定清單選：每個原因對應一個要改善的流程'
const ingredients = ref<Ingredient[]>([])
const entries = ref<WasteEntry[]>([])
const form = ref({ ingredientId: 0, quantity: 0, reason: session.business.focus === 'waste' ? 'OverPrep' : 'Expired', note: '' })
let requestId = uuid()
const mine = computed(() => ingredients.value.filter(i => session.me?.storeId || i.storeId === session.defaultStoreId))

const load = () => withLoading(async () => {
  const d = taipeiDate()
  const [i, w] = await Promise.all([api<Ingredient[]>('GET', '/api/ingredients'), api<{ items: WasteEntry[] }>('GET', `/api/waste?from=${d}&to=${d}`)])
  ingredients.value = i.ok ? i.data : []
  entries.value = w.ok ? w.data.items : []
  if (!form.value.ingredientId && mine.value[0]) form.value.ingredientId = mine.value[0].id
})
load()

async function submit(e: SubmitEvent) {
  const f = form.value
  const body: Record<string, unknown> = { requestId, lines: [{ ingredientId: f.ingredientId, quantity: f.quantity, reason: f.reason, note: f.note || null }] }
  if (session.isOwner) body.storeId = session.defaultStoreId
  if ((await run(e.submitter, () => api('POST', '/api/waste', body), '已登記損耗')).ok) {
    requestId = uuid()   // 成功才換新的請求編號：失敗重送沿用同一個，伺服器只會扣一次
    f.quantity = 0; f.note = ''
    await load()
  }
}
</script>

<template>
  <div class="grid grid-2">
    <div class="card"><h3>登記損耗</h3>
      <form id="waste-form" class="stack" @submit.prevent="submit($event as SubmitEvent)">
        <label>食材<select v-model.number="form.ingredientId" name="ingredient"><option v-for="i in mine" :key="i.id" :value="i.id">{{ i.name }}（{{ i.unit }}）</option></select></label>
        <label>數量<input v-model.number="form.quantity" name="qty" type="number" min="0.01" step="0.01" required></label>
        <label>原因<select v-model="form.reason" name="reason"><option v-for="[v, t] in WASTE_REASONS" :key="v" :value="v">{{ t }}</option></select></label>
        <label>備註<input v-model="form.note" name="note" maxlength="200" placeholder="例如：冷藏太久"></label>
        <button class="btn btn-primary btn-lg">登記</button>
      </form>
    </div>
    <div class="card"><h3>今天的損耗</h3>
      <div class="table-wrap"><table>
        <thead><tr><th>時間</th><th>食材</th><th class="num">數量</th><th>原因</th><th v-if="session.can('costs.view')" class="num">金額</th></tr></thead>
        <tbody>
          <tr v-for="w in entries" :key="w.id"><td>{{ fmtTime(w.createdAt) }}</td><td>{{ w.ingredientName }}</td><td class="num">{{ fmtQty(w.quantity) }} {{ w.unit }}</td>
            <td>{{ w.reasonText }}{{ w.note ? `（${w.note}）` : '' }}</td><td v-if="session.can('costs.view')" class="num">{{ fmtMoney(w.cost) }}</td></tr>
          <tr v-if="!entries.length"><td colspan="5" class="empty">今天還沒有損耗</td></tr>
        </tbody>
      </table></div>
    </div>
  </div>
</template>
