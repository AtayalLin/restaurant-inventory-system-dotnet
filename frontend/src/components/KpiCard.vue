<script setup lang="ts">
// 重點數字卡片（儀表板最上排）
// - kind：alert（超過目標，紅色）、good（達標，綠色）
// - badge：底列的狀態徽章（顏色＋箭頭圖示＋文字，色弱也看得出來）
// - meter：目標量尺，顯示實際值與目標刻度（成本率類「越低越好」的數字）
// - spark：迷你趨勢線（例如近 14 天營業額）
import { computed } from 'vue'
import TargetMeter from './TargetMeter.vue'
import Sparkline from './Sparkline.vue'
import Icon from './Icon.vue'

const props = defineProps<{
  label: string; value: string; sub?: string; kind?: '' | 'alert' | 'good'
  badge?: { text: string; tone: 'up' | 'down' | 'flat' | 'alert' | 'good' } | null
  meter?: { value: number | null | undefined; target: number } | null
  spark?: number[]
}>()
// 徽章的符號：上升 ▲、下降 ▼、持平 ＝（文字符號）；超標、達標用線條圖示
const icon = computed(() => ({ up: '▲', down: '▼', flat: '＝', alert: '', good: '' })[props.badge?.tone ?? 'flat'])
</script>

<template>
  <div class="kpi" :class="kind">
    <div class="label">{{ label }}</div>
    <div class="value">{{ value }}</div>
    <TargetMeter v-if="meter && meter.value != null" :value="meter.value" :target="meter.target" />
    <Sparkline v-else-if="spark && spark.length > 1" :values="spark" />
    <!-- 底列：狀態徽章＋說明文字 -->
    <div class="kpi-foot">
      <span v-if="badge" class="kpi-badge" :class="badge.tone"><Icon v-if="badge.tone === 'alert' || badge.tone === 'good'" class="icon-inline" :name="badge.tone === 'alert' ? 'alert' : 'check'" /><span v-else aria-hidden="true">{{ icon }}</span>{{ badge.text }}</span>
      <span class="sub">{{ sub }}</span>
    </div>
  </div>
</template>
