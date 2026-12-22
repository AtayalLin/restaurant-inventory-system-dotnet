<script setup lang="ts">
// 迷你趨勢線：放在重點數字卡片裡，只看走勢、不標刻度；最後一點加圓點表示「今天」
import { computed } from 'vue'

const props = defineProps<{ values: number[] }>()
const w = 200, h = 34
const max = computed(() => Math.max(...props.values, 1))
const pts = computed(() => props.values.map((v, i) => [i * w / (props.values.length - 1), h - 2 - v / max.value * (h - 6)] as const))
const line = computed(() => pts.value.map(([x, y], i) => `${i ? 'L' : 'M'}${x.toFixed(1)},${y.toFixed(1)}`).join(' '))
const area = computed(() => `${line.value} L${w},${h} L0,${h} Z`)
const end = computed(() => pts.value[pts.value.length - 1]!)
</script>

<template>
  <!-- 線條用 SVG 拉伸填滿寬度；末端圓點另外用 HTML 定位，避免被拉成橢圓 -->
  <div class="spark-wrap" aria-hidden="true">
    <svg class="spark" :viewBox="`0 0 ${w} ${h}`" preserveAspectRatio="none">
      <path class="s-area" :d="area" />
      <path class="s-line" :d="line" vector-effect="non-scaling-stroke" />
    </svg>
    <span class="s-end" :style="{ left: `${end[0] / w * 100}%`, top: `${end[1] / h * 100}%` }" />
  </div>
</template>
