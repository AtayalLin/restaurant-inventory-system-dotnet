<script setup lang="ts" generic="T">
// 橫條圖（純 CSS）：依 value 的比例畫長條
import { computed } from 'vue'
import { fmtMoney } from '@/lib/format'

const props = defineProps<{ rows: T[]; label: (row: T) => string; value: (row: T) => number; format?: (v: number) => string }>()
const max = computed(() => Math.max(...props.rows.map(props.value), 1))
const show = (v: number) => (props.format ?? fmtMoney)(v)
</script>

<template>
  <p v-if="!rows.length" class="empty">還沒有資料</p>
  <div v-else class="bars">
    <div v-for="(row, i) in rows" :key="i" class="bar-row">
      <span :title="label(row)">{{ label(row) }}</span>
      <div class="bar-track"><div class="bar-fill" :style="{ width: `${(value(row) / max * 100).toFixed(1)}%` }" /></div>
      <span class="num">{{ show(value(row)) }}</span>
    </div>
  </div>
</template>
