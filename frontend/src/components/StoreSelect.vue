<script setup lang="ts">
// 老闆的門市選單（店長、員工固定是自己的門市，不顯示）
import { useSession } from '@/stores/session'

const model = defineModel<number>({ required: true })
defineProps<{ id: string }>()
const session = useSession()
</script>

<template>
  <label>門市
    <select :id="id" v-model.number="model">
      <option v-for="s in session.stores" :key="s.storeId" :value="s.storeId">{{ s.storeName }}</option>
    </select>
  </label>
</template>
