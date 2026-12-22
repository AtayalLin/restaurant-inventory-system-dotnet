<script setup lang="ts">
// 組成長條（100% 堆疊）：看「一筆錢由哪些部分組成」
// - 各段之間留 2px 縫；段夠寬時直接在段內標百分比
// - 下方圖例＝色塊＋名稱＋金額＋占比（數字用文字色，不用系列色）
// - hatch：斜紋，標示需要注意的那一段（例如「無法解釋的差異」），不只靠顏色
import { computed } from 'vue'
import { fmtMoney } from '@/lib/format'
import Icon from './Icon.vue'

const props = defineProps<{
  parts: { label: string; value: number; color: string; hatch?: boolean }[]
  format?: (v: number) => string
  name: string               // 給螢幕閱讀器的名稱
}>()
const total = computed(() => props.parts.reduce((a, p) => a + Math.max(p.value, 0), 0))
const share = (v: number) => total.value > 0 ? Math.max(v, 0) / total.value * 100 : 0
const show = (v: number) => (props.format ?? fmtMoney)(v)
</script>

<template>
  <div class="stack-bar" role="img" :aria-label="`${name}：${parts.map(p => `${p.label} ${show(p.value)}`).join('、')}`">
    <span v-for="p in parts.filter(x => share(x.value) > 0)" :key="p.label" :class="{ hatch: p.hatch }"
      :style="{ flex: `${share(p.value)} 1 0`, background: p.color }" :title="`${p.label}：${show(p.value)}（${share(p.value).toFixed(1)}%）`">
      {{ share(p.value) >= 9 ? `${share(p.value).toFixed(0)}%` : '' }}</span>
  </div>
  <div class="stack-legend">
    <div v-for="p in parts" :key="p.label">
      <i :style="{ background: p.color }" :class="{ hatch: p.hatch }" />
      <span>{{ p.label }}<Icon v-if="p.hatch" class="icon-inline warn-mark" name="alert" label="需要追查" /></span>
      <b>{{ show(p.value) }}<small>{{ share(p.value).toFixed(1) }}%</small></b>
    </div>
  </div>
</template>
