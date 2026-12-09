<script setup lang="ts">
// 庫存：食材清單（員工看不到金額；盲盤時盤點中的食材不顯示數字）、新增食材、修改與刪除
import { computed, ref, watch } from 'vue'
import { api } from '@/api/client'
import type { Ingredient } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtQty } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'
import StoreSelect from '@/components/StoreSelect.vue'
import IngredientEditor from '@/components/IngredientEditor.vue'

const session = useSession()
const showCost = session.can('costs.view')
const manage = session.can('ingredients.manage')
pageState.subtitle = showCost ? '單價由總部設定；建議叫貨量＝最大庫存量 − 庫存 − 在途' : '數量資訊（金額只有店長、老闆看得到）'
const storeId = ref(session.defaultStoreId)
const all = ref<Ingredient[]>([])
const search = ref('')
const editing = ref<Ingredient | null>(null)
const form = ref({ name: '', unit: 'g', stock: 0, safetyStock: 0 })
const rows = computed(() => all.value.filter(i => (session.me?.storeId || i.storeId === storeId.value) && (!search.value || i.name.includes(search.value.trim()))))

const load = () => withLoading(async () => {
  const r = await api<Ingredient[]>('GET', '/api/ingredients')
  all.value = r.ok ? r.data : []
})
load()
watch(storeId, () => { editing.value = null })

async function create(e: SubmitEvent) {
  const body: Record<string, unknown> = { ...form.value }
  if (session.isOwner) body.storeId = storeId.value
  if ((await run(e.submitter, () => api('POST', '/api/ingredients', body), '已新增食材')).ok) {
    form.value = { name: '', unit: 'g', stock: 0, safetyStock: 0 }
    await load()
  }
}

async function closeEditor(changed: boolean) { editing.value = null; if (changed) await load() }
</script>

<template>
  <div v-if="session.isOwner" class="row"><StoreSelect id="stock-store" v-model="storeId" /></div>
  <div class="card">
    <h3>食材與庫存 <input id="stock-search" v-model="search" placeholder="搜尋食材" style="max-width:220px"></h3>
    <div class="table-wrap"><table>
      <thead><tr><th>食材</th><th class="num">庫存</th><th class="num">安全庫存</th>
        <template v-if="showCost"><th class="num">單價</th><th class="num">建議叫貨</th></template><th>狀態</th><th v-if="manage">操作</th></tr></thead>
      <tbody>
        <tr v-for="i in rows" :key="i.id" :data-name="i.name">
          <td>{{ i.name }}</td>
          <td class="num" :class="{ low: i.belowSafetyStock }">{{ i.stockHiddenForCount ? '🔒 盤點中' : `${fmtQty(i.stock)} ${i.unit}` }}</td>
          <td class="num">{{ fmtQty(i.stockLevel.safetyStock) }}</td>
          <template v-if="showCost"><td class="num">{{ i.unitCost ?? '—' }}</td><td class="num">{{ fmtQty(i.suggestedOrderQty) }}</td></template>
          <td><StatusPill :status="i.belowSafetyStock ? ['該補貨', 'danger'] : ['正常', 'ok']" />
            <template v-if="i.stockLevel.campaignName"> <StatusPill :status="[i.stockLevel.campaignName, 'accent']" /></template></td>
          <td v-if="manage"><button class="btn btn-sm" :data-edit-ingredient="i.id" @click="editing = i">編輯</button></td>
        </tr>
        <tr v-if="!rows.length"><td colspan="8" class="empty">沒有資料</td></tr>
      </tbody>
    </table></div>
  </div>
  <div v-if="editing" class="card" id="ingredient-editor"><IngredientEditor :ingredient="editing" @done="closeEditor" /></div>
  <div v-if="manage" class="card"><h3>新增食材</h3>
    <form id="new-ingredient" class="row" @submit.prevent="create($event as SubmitEvent)">
      <label>名稱<input v-model="form.name" required maxlength="100"></label>
      <label>單位<input v-model="form.unit" required maxlength="10"></label>
      <label>期初庫存<input v-model.number="form.stock" type="number" min="0" step="0.01"></label>
      <label>安全庫存<input v-model.number="form.safetyStock" type="number" min="0" step="0.01"></label>
      <button class="btn btn-primary">新增</button>
    </form>
  </div>
</template>
