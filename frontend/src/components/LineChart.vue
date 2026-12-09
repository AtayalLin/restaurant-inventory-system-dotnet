<script setup lang="ts">
// 趨勢線（純 SVG，不依賴圖表套件）；滑鼠移到點上顯示數字
import { computed } from 'vue'
import { fmtMoney } from '@/lib/format'

const props = defineProps<{ points: { label: string; value: number }[] }>()
const w = 600, h = 180, pad = 26
const max = computed(() => Math.max(...props.points.map(p => p.value), 1))
const x = (i: number) => pad + (props.points.length === 1 ? (w - 2 * pad) / 2 : i * (w - 2 * pad) / (props.points.length - 1))
const y = (v: number) => h - pad - v / max.value * (h - 2 * pad)
const path = computed(() => props.points.map((p, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(p.value).toFixed(1)}`).join(' '))
const area = computed(() => props.points.length
  ? `${path.value} L${x(props.points.length - 1).toFixed(1)},${h - pad} L${x(0).toFixed(1)},${h - pad} Z` : '')
const showLabel = (i: number) => i % Math.ceil(props.points.length / 7) === 0 || i === props.points.length - 1
</script>

<template>
  <p v-if="!points.length" class="empty">還沒有資料</p>
  <div v-else class="chart">
    <svg :viewBox="`0 0 ${w} ${h}`" role="img" aria-label="趨勢圖">
      <line class="axis" :x1="pad" :y1="h - pad" :x2="w - pad" :y2="h - pad" />
      <path class="area" :d="area" />
      <path class="line" :d="path" />
      <template v-for="(p, i) in points" :key="i">
        <circle class="dot" :cx="x(i)" :cy="y(p.value)" r="3"><title>{{ p.label }}：{{ fmtMoney(p.value) }}</title></circle>
        <text v-if="showLabel(i)" :x="x(i)" :y="h - 8" text-anchor="middle">{{ p.label }}</text>
      </template>
    </svg>
  </div>
</template>
