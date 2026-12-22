<script setup lang="ts" generic="T">
// 橫條圖（純 CSS）：依 value 的比例畫長條
// - 左側名次、第一名用主色加深，其他用淡一階的主色
// - 右側金額＋占合計的百分比（share 為 true 時）
// - 滑鼠移上整列會淡淡反白；title 顯示完整數字
import { computed } from 'vue'
import { fmtMoney } from '@/lib/format'

const props = defineProps<{ rows: T[]; label: (row: T) => string; value: (row: T) => number; format?: (v: number) => string; share?: boolean }>()
const max = computed(() => Math.max(...props.rows.map(props.value), 1))
const sum = computed(() => props.rows.reduce((a, r) => a + Math.max(props.value(r), 0), 0))
const show = (v: number) => (props.format ?? fmtMoney)(v)
const shareOf = (v: number) => sum.value > 0 ? `${(v / sum.value * 100).toFixed(1)}%` : '—'
</script>

<template>
  <p v-if="!rows.length" class="empty">還沒有資料</p>
  <div v-else class="bars">
    <div v-for="(row, i) in rows" :key="i" class="bar-row" :class="{ lead: i === 0 && value(row) > 0 }"
      :title="`${label(row)}：${show(value(row))}${share ? `（${shareOf(value(row))}）` : ''}`">
      <span class="bar-rank">{{ String(i + 1).padStart(2, '0') }}</span>
      <span class="bar-name">{{ label(row) }}</span>
      <div class="bar-track"><div class="bar-fill" :style="{ width: `${(Math.max(value(row), 0) / max * 100).toFixed(1)}%` }" /></div>
      <span class="bar-val"><span class="num">{{ show(value(row)) }}</span><small v-if="share">{{ shareOf(value(row)) }}</small></span>
    </div>
  </div>
</template>
