<script setup lang="ts">
// 商品的門市售價、上下架與刪除（總部商品的名稱與配方由總部管理）
import { ref } from 'vue'
import { api } from '@/api/client'
import type { Product } from '@/api/types'
import { useSession } from '@/stores/session'
import { run } from '@/lib/ui'
import StatusPill from './StatusPill.vue'

const props = defineProps<{ product: Product }>()
const emit = defineEmits<{ done: [changed: boolean] }>()
const session = useSession()
const p = props.product
const price = ref(p.price)
const active = ref(p.isActive)
const canDelete = p.source !== 'Headquarters' || session.isOwner

async function save(e: SubmitEvent) {
  if ((await run(e.submitter, () => api('PATCH', `/api/products/${p.id}/store-settings`, { price: price.value, isActive: active.value }), '已儲存')).ok) emit('done', true)
}
async function remove(e: MouseEvent) {
  if (!confirm(`刪除「${p.name}」？`)) return
  if ((await run(e.currentTarget, () => api('DELETE', `/api/products/${p.id}`), '已刪除商品')).ok) emit('done', true)
}
</script>

<template>
  <h3>{{ p.name }} <StatusPill :status="p.source === 'Headquarters' ? ['總部商品', 'accent'] : ['店限定', '']" />
    <button id="pe-close" class="btn btn-sm btn-ghost" @click="emit('done', false)">關閉</button></h3>
  <form id="pe-form" class="row" @submit.prevent="save($event as SubmitEvent)">
    <label>門市售價<input v-model.number="price" name="price" type="number" min="0" step="1"></label>
    <label style="flex-direction:row;align-items:center;gap:6px"><input v-model="active" type="checkbox">上架中</label>
    <button class="btn btn-primary">儲存售價與上下架</button>
  </form>
  <p class="muted">{{ canDelete ? '已有出餐紀錄的商品不能刪除，請改為下架。' : '總部商品的名稱與配方由總部管理，門市可以調整售價與上下架。' }}</p>
  <button v-if="canDelete" id="pe-delete" class="btn btn-danger" @click="remove">刪除商品</button>
</template>
