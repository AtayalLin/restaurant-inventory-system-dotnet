<script setup lang="ts">
// 商品與配方：食材成本率與目標比較；新增商品；門市售價、上下架、刪除
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { Ingredient, Product } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtMoney, fmtPct, fmtQty } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'
import ProductEditor from '@/components/ProductEditor.vue'

const session = useSession()
pageState.subtitle = '總部商品各店份量一致；店限定商品由門市自己管理'
const products = ref<Product[]>([])
const ingredients = ref<Ingredient[]>([])
const editing = ref<Product | null>(null)
const form = ref({ name: '', price: 0, recipe: [{ ingredientId: 0, quantity: 0 }] })
const storeId = session.defaultStoreId
const mine = computed(() => ingredients.value.filter(i => session.me?.storeId || i.storeId === storeId))
const rows = computed(() => products.value.filter(p => session.me?.storeId || p.storeId === storeId))
const target = computed(() => session.settings?.targetFoodCostPercent ?? 0)
const cost = (p: Product) => p.recipe.reduce((s, r) => s + r.quantity * (mine.value.find(i => i.id === r.ingredientId)?.unitCost ?? 0), 0)

const load = () => withLoading(async () => {
  const [p, i] = await Promise.all([api<Product[]>('GET', '/api/products'), api<Ingredient[]>('GET', '/api/ingredients')])
  products.value = p.ok ? p.data : []
  ingredients.value = i.ok ? i.data : []
  if (!form.value.recipe[0]!.ingredientId && mine.value[0]) form.value.recipe[0]!.ingredientId = mine.value[0].id
})
load()

async function create(e: SubmitEvent) {
  const body: Record<string, unknown> = { ...form.value }
  if (session.isOwner) body.storeId = storeId
  if ((await run(e.submitter, () => api('POST', '/api/products', body), '已新增商品')).ok) {
    form.value = { name: '', price: 0, recipe: [{ ingredientId: mine.value[0]?.id ?? 0, quantity: 0 }] }
    await load()
  }
}
async function closeEditor(changed: boolean) { editing.value = null; if (changed) await load() }
</script>

<template>
  <div class="card"><h3>商品</h3>
    <div class="table-wrap"><table>
      <thead><tr><th>商品</th><th class="num">售價</th><template v-if="session.can('costs.view')"><th class="num">食材成本</th><th class="num">成本率</th></template>
        <th>配方</th><th>來源</th><th>狀態</th><th v-if="session.can('products.manage')">操作</th></tr></thead>
      <tbody>
        <tr v-for="p in rows" :key="p.id"><td>{{ p.name }}</td><td class="num">{{ fmtMoney(p.price) }}</td>
          <template v-if="session.can('costs.view')"><td class="num">{{ fmtMoney(cost(p)) }}</td>
            <td class="num" :class="{ low: p.price && cost(p) / p.price * 100 > target }">{{ fmtPct(p.price ? cost(p) / p.price * 100 : null) }}</td></template>
          <td>{{ p.recipe.map(r => `${r.ingredientName} ${fmtQty(r.quantity)}${r.unit}`).join('、') }}</td>
          <td><StatusPill v-if="p.source === 'Headquarters'" :status="['總部', 'accent']" /><template v-else>店限定</template></td>
          <td><StatusPill :status="p.isActive ? ['上架', 'ok'] : ['下架', '']" /></td>
          <td v-if="session.can('products.manage')"><button class="btn btn-sm" :data-edit-product="p.id" @click="editing = p">編輯</button></td></tr>
        <tr v-if="!rows.length"><td colspan="8" class="empty">沒有資料</td></tr>
      </tbody>
    </table></div>
  </div>
  <div v-if="editing" id="product-editor" class="card"><ProductEditor :product="editing" @done="closeEditor" /></div>
  <div v-if="session.can('products.manage')" class="card"><h3>新增商品</h3>
    <form id="new-product" class="stack" @submit.prevent="create($event as SubmitEvent)">
      <div class="row"><label>名稱<input v-model="form.name" required maxlength="100"></label><label>售價<input v-model.number="form.price" type="number" min="0" step="1" required></label></div>
      <div v-for="(r, idx) in form.recipe" :key="idx" class="row">
        <label>食材<select v-model.number="r.ingredientId"><option v-for="i in mine" :key="i.id" :value="i.id">{{ i.name }}（{{ i.unit }}）</option></select></label>
        <label>用量<input v-model.number="r.quantity" type="number" min="0.01" step="0.01" required></label>
      </div>
      <div class="row"><button type="button" class="btn btn-sm" @click="form.recipe.push({ ingredientId: mine[0]?.id ?? 0, quantity: 0 })">＋ 加一項食材</button>
        <button class="btn btn-primary">新增</button></div>
    </form>
  </div>
</template>
