<script setup lang="ts">
// 目標量尺（子彈圖）：用在「越低越好」的百分比，例如食材成本率、主要成本率
// - 綠色長條＝目標以內的部分；超過目標的那一段改成紅色斜紋
// - 黑色刻度＝目標位置，下方標出目標數字
import { computed } from 'vue'
import { fmtPct } from '@/lib/format'

const props = defineProps<{ value: number; target: number }>()
// 刻度上限：目標的 1.6 倍或實際值（取大者），讓目標刻度落在量尺中段、超標時也畫得下
const max = computed(() => Math.max(props.target * 1.6, props.value * 1.05, 1))
const pct = (v: number) => `${Math.min(Math.max(v / max.value * 100, 0), 100).toFixed(2)}%`
const within = computed(() => Math.min(props.value, props.target))
const over = computed(() => Math.max(props.value - props.target, 0))
</script>

<template>
  <div class="meter" role="img" :aria-label="`實際 ${fmtPct(value)}，目標 ${fmtPct(target)}`">
    <div class="meter-track">
      <div class="meter-fill" :style="{ width: pct(within) }" />
      <div v-if="over > 0" class="meter-over" :style="{ left: pct(target), width: `calc(${pct(value)} - ${pct(target)})` }" />
      <div class="meter-target" :style="{ left: pct(target) }" />
    </div>
    <div class="meter-scale"><span>0%</span><span class="t" :style="{ left: pct(target) }">{{ fmtPct(target) }}</span></div>
  </div>
</template>
