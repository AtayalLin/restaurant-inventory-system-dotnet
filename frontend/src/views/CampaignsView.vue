<script setup lang="ts">
// 庫存活動：活動期間（尾牙、連假）暫時調高安全庫存與最大庫存量，建議叫貨量跟著改變；結束後自動恢復
import { computed, ref, watch } from 'vue'
import { api, ifMatch } from '@/api/client'
import type { Campaign, Ingredient } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtQty, taipeiDate } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'
import StoreSelect from '@/components/StoreSelect.vue'

const session = useSession()
pageState.subtitle = '活動期間（例如尾牙、連假）暫時調高安全庫存與最大庫存量，建議叫貨量跟著改變；結束後自動恢復'
const storeId = ref(session.defaultStoreId)
const campaigns = ref<Campaign[]>([])
const ingredients = ref<Ingredient[]>([])
const today = taipeiDate()
const form = ref({ name: '', startDate: today, endDate: '', items: [{ ingredientId: 0, safetyStock: 0, maxStockQty: 0 }] })
const mine = computed(() => ingredients.value.filter(i => i.storeId === storeId.value))

const load = () => withLoading(async () => {
  const [c, i] = await Promise.all([api<Campaign[]>('GET', `/api/stock-level-campaigns${session.isOwner ? `?storeId=${storeId.value}` : ''}`), api<Ingredient[]>('GET', '/api/ingredients')])
  campaigns.value = c.ok ? c.data : []
  ingredients.value = i.ok ? i.data : []
  form.value.items.forEach(item => { if (!mine.value.some(x => x.id === item.ingredientId)) item.ingredientId = mine.value[0]?.id ?? 0 })
})
load()
watch(storeId, load)

const status = (c: Campaign): [string, string] => c.endDate < today ? ['已結束', ''] : c.startDate <= today ? ['進行中', 'ok'] : ['未開始', 'accent']

async function create(e: SubmitEvent) {
  const body: Record<string, unknown> = { ...form.value }
  if (session.isOwner) body.storeId = storeId.value
  if ((await run(e.submitter, () => api('POST', '/api/stock-level-campaigns', body), '已新增庫存活動')).ok) {
    form.value = { name: '', startDate: today, endDate: '', items: [{ ingredientId: mine.value[0]?.id ?? 0, safetyStock: 0, maxStockQty: 0 }] }
    await load()
  }
}
async function remove(c: Campaign, e: MouseEvent) {
  if (!confirm(`刪除活動「${c.name}」？`)) return
  if ((await run(e.currentTarget, () => api('DELETE', `/api/stock-level-campaigns/${c.id}`, undefined, ifMatch(c.rowVersion)), '已刪除活動')).ok) await load()
}
</script>

<template>
  <div v-if="session.isOwner" class="row"><StoreSelect id="c-store" v-model="storeId" /></div>
  <div class="grid grid-2">
    <div class="card"><h3>庫存活動</h3>
      <div class="table-wrap"><table>
        <thead><tr><th>名稱</th><th>期間</th><th>狀態</th><th>品項</th><th /></tr></thead>
        <tbody>
          <tr v-for="c in campaigns" :key="c.id"><td>{{ c.name }}</td><td>{{ c.startDate }}～{{ c.endDate }}</td><td><StatusPill :status="status(c)" /></td>
            <td>{{ c.items.map(i => `${i.ingredientName} 安全 ${fmtQty(i.safetyStock)}／最大 ${fmtQty(i.maxStockQty)}`).join('、') }}</td>
            <td><button class="btn btn-sm btn-danger" :data-del="c.id" @click="remove(c, $event)">刪除</button></td></tr>
          <tr v-if="!campaigns.length"><td colspan="5" class="empty">目前沒有庫存活動</td></tr>
        </tbody>
      </table></div>
    </div>
    <div class="card"><h3>新增活動</h3>
      <form id="campaign-form" class="stack" @submit.prevent="create($event as SubmitEvent)">
        <div class="row"><label>名稱<input v-model="form.name" required maxlength="100" placeholder="例如：尾牙備貨"></label></div>
        <div class="row"><label>開始<input v-model="form.startDate" type="date" required></label><label>結束<input v-model="form.endDate" type="date" required></label></div>
        <div v-for="(item, idx) in form.items" :key="idx" class="row">
          <label>食材<select v-model.number="item.ingredientId">
            <option v-for="i in mine" :key="i.id" :value="i.id">{{ i.name }}（平常 安全 {{ fmtQty(i.safetyStock) }}／最大 {{ fmtQty(i.maxStockQty) }}）</option></select></label>
          <label>活動安全庫存<input v-model.number="item.safetyStock" type="number" min="0" step="0.01" required></label>
          <label>活動最大庫存量<input v-model.number="item.maxStockQty" type="number" min="0" step="0.01" required></label>
        </div>
        <div class="row"><button type="button" class="btn btn-sm" @click="form.items.push({ ingredientId: mine[0]?.id ?? 0, safetyStock: 0, maxStockQty: 0 })">＋ 加一項食材</button>
          <button class="btn btn-primary">新增活動</button></div>
      </form>
    </div>
  </div>
</template>
