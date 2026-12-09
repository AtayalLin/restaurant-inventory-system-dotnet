<script setup lang="ts">
// 食材的修改與刪除：單價與最低訂購量只有老闆能改（後端判斷）；開啟盤點管控時店長不能改庫存（後端回 403，顯示原因）
import { reactive } from 'vue'
import { api } from '@/api/client'
import type { Ingredient } from '@/api/types'
import { useSession } from '@/stores/session'
import { run } from '@/lib/ui'

const props = defineProps<{ ingredient: Ingredient }>()
const emit = defineEmits<{ done: [changed: boolean] }>()
const session = useSession()
const i = props.ingredient
const f = reactive({ name: i.name, stock: i.stock, safetyStock: i.safetyStock, maxStockQty: i.maxStockQty,
  unitCost: i.unitCost ?? 0, minOrderQty: i.minOrderQty, enforce: i.enforceMinOrderQty })

async function save(e: SubmitEvent) {
  const body: Record<string, unknown> = { name: f.name, unit: i.unit, stock: i.stock == null ? i.stock : f.stock,
    safetyStock: f.safetyStock, maxStockQty: f.maxStockQty, rowVersion: i.rowVersion }
  if (session.isOwner) Object.assign(body, { unitCost: f.unitCost, minOrderQty: f.minOrderQty, enforceMinOrderQty: f.enforce })
  if ((await run(e.submitter, () => api('PUT', `/api/ingredients/${i.id}`, body), '已儲存食材')).ok) emit('done', true)
}

async function remove(e: MouseEvent) {
  if (!confirm(`刪除「${i.name}」？已用於配方、叫貨單、盤點或已有異動紀錄的食材不能刪除。`)) return
  if ((await run(e.currentTarget, () => api('DELETE', `/api/ingredients/${i.id}`), '已刪除食材')).ok) emit('done', true)
}
</script>

<template>
  <h3>修改食材：{{ i.name }} <button id="ie-close" class="btn btn-sm btn-ghost" @click="emit('done', false)">關閉</button></h3>
  <form id="ie-form" class="stack" @submit.prevent="save($event as SubmitEvent)">
    <div class="row">
      <label>名稱<input v-model="f.name" name="name" required maxlength="100"></label>
      <label>單位（建立後不能改）<input :value="i.unit" disabled></label>
    </div>
    <div class="row">
      <label>庫存<input v-model.number="f.stock" name="stock" type="number" min="0" step="0.01" :disabled="i.stock == null"></label>
      <label>安全庫存<input v-model.number="f.safetyStock" name="safetyStock" type="number" min="0" step="0.01"></label>
      <label>最大庫存量（0＝不設）<input v-model.number="f.maxStockQty" name="maxStockQty" type="number" min="0" step="0.01"></label>
    </div>
    <div v-if="session.isOwner" class="row">
      <label>單價<input v-model.number="f.unitCost" name="unitCost" type="number" min="0" step="0.0001"></label>
      <label>最低訂購量<input v-model.number="f.minOrderQty" name="minOrderQty" type="number" min="0" step="0.01"></label>
      <label style="flex-direction:row;align-items:center;gap:6px"><input v-model="f.enforce" type="checkbox">低於最低訂購量時拒絕叫貨</label>
    </div>
    <p v-else class="muted">單價與最低訂購量由總部設定。開啟盤點管控時，店長不能手動修改庫存（請透過盤點）。</p>
    <div class="row"><button class="btn btn-primary">儲存</button><button id="ie-delete" type="button" class="btn btn-danger" @click="remove">刪除食材</button></div>
  </form>
</template>
