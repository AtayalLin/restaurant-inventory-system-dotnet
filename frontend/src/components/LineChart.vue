<script setup lang="ts">
// 趨勢圖（純 SVG，不依賴圖表套件）
// - 依容器實際寬度繪製（ResizeObserver），文字不會被縮放變形
// - 淡色水平格線＋左側刻度、虛線＝期間平均、最高點與最新值直接標數字
// - 滑鼠移動或用方向鍵：十字線＋提示框顯示當天日期與金額
import { computed, onBeforeUnmount, onMounted, ref, useId } from 'vue'
import { fmtMoney } from '@/lib/format'

const props = withDefaults(defineProps<{
  points: { label: string; value: number }[]
  format?: (v: number) => string
  summary?: boolean          // 圖上方顯示合計、平均、最高
  summaryLabel?: string      // 合計的名稱（例如「14 天營業額」）
}>(), { format: fmtMoney, summary: false, summaryLabel: '合計' })

const root = ref<HTMLElement>()
const width = ref(600)
const h = 230
const pad = { top: 22, right: 64, bottom: 28, left: 52 }
const gradId = `lc-${useId()}`
let ro: ResizeObserver | undefined
onMounted(() => {
  ro = new ResizeObserver(([e]) => { if (e) width.value = Math.max(e.contentRect.width, 240) })
  if (root.value) ro.observe(root.value)
})
onBeforeUnmount(() => ro?.disconnect())

const values = computed(() => props.points.map(p => p.value))
const total = computed(() => values.value.reduce((a, b) => a + b, 0))
const avg = computed(() => values.value.length ? total.value / values.value.length : 0)
const peakIndex = computed(() => values.value.reduce((best, v, i, a) => v > a[best]! ? i : best, 0))

// 刻度：取「好讀」的間距（1、2、5 × 10 的次方），最多 4 格
const ticks = computed(() => {
  const max = Math.max(...values.value, 1)
  const raw = max / 4
  const mag = 10 ** Math.floor(Math.log10(raw))
  const step = [1, 2, 5, 10].map(m => m * mag).find(s => s >= raw) ?? raw
  const top = Math.ceil(max / step) * step
  return Array.from({ length: Math.round(top / step) + 1 }, (_, i) => i * step)
})
const yMax = computed(() => ticks.value[ticks.value.length - 1] || 1)
const innerW = computed(() => width.value - pad.left - pad.right)
const x = (i: number) => pad.left + (props.points.length === 1 ? innerW.value / 2 : i * innerW.value / (props.points.length - 1))
const y = (v: number) => h - pad.bottom - v / yMax.value * (h - pad.top - pad.bottom)
const path = computed(() => props.points.map((p, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(p.value).toFixed(1)}`).join(' '))
const area = computed(() => props.points.length
  ? `${path.value} L${x(props.points.length - 1).toFixed(1)},${h - pad.bottom} L${x(0).toFixed(1)},${h - pad.bottom} Z` : '')
// 軸標籤最多 7 個，最後一天一定標
const every = computed(() => Math.ceil(props.points.length / Math.max(Math.floor(innerW.value / 70), 2)))
const showLabel = (i: number) => i === props.points.length - 1 || (i % every.value === 0 && props.points.length - 1 - i >= every.value / 2)
const short = (v: number) => v >= 10000 ? `${+(v / 10000).toFixed(1)}萬` : v >= 1000 ? `${+(v / 1000).toFixed(1)}k` : String(v)
const last = computed(() => props.points.length - 1)
const showPeak = computed(() => peakIndex.value !== last.value && values.value[peakIndex.value]! > 0)

// 互動：游標最近的一天
const hover = ref<number | null>(null)
function onMove(e: PointerEvent) {
  const box = (e.currentTarget as SVGElement).getBoundingClientRect()
  const px = e.clientX - box.left
  const i = props.points.length === 1 ? 0 : Math.round((px - pad.left) / innerW.value * (props.points.length - 1))
  hover.value = Math.min(Math.max(i, 0), last.value)
}
function onKey(e: KeyboardEvent) {
  if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return
  e.preventDefault()
  const cur = hover.value ?? last.value
  hover.value = Math.min(Math.max(cur + (e.key === 'ArrowRight' ? 1 : -1), 0), last.value)
}
const tip = computed(() => hover.value == null ? null : props.points[hover.value]!)
const tipDiff = computed(() => {
  if (hover.value == null || avg.value === 0) return ''
  const d = (props.points[hover.value]!.value - avg.value) / avg.value * 100
  return `${d >= 0 ? '高於' : '低於'}平均 ${Math.abs(d).toFixed(0)}%`
})
</script>

<template>
  <p v-if="!points.length" class="empty">還沒有資料</p>
  <div v-else ref="root" class="chart">
    <div v-if="summary" class="chart-head">
      <div class="chart-stat"><b>{{ format(total) }}</b><span>{{ summaryLabel }}</span></div>
      <div class="chart-stat"><b>{{ format(Math.round(avg)) }}</b><span>每日平均</span></div>
      <div class="chart-stat"><b>{{ format(values[peakIndex]!) }}</b><span>最高（{{ points[peakIndex]!.label }}）</span></div>
    </div>
    <div class="chart-plot">
    <svg :viewBox="`0 0 ${width} ${h}`" :style="{ height: `${h}px` }" role="img" tabindex="0"
      :aria-label="`趨勢圖：${points.length} 天，合計 ${format(total)}，平均 ${format(Math.round(avg))}，最高 ${format(values[peakIndex]!)}（${points[peakIndex]!.label}）`"
      @pointermove="onMove" @pointerleave="hover = null" @keydown="onKey" @blur="hover = null">
      <defs>
        <linearGradient :id="gradId" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stop-color="var(--accent)" stop-opacity=".24" />
          <stop offset="100%" stop-color="var(--accent)" stop-opacity="0" />
        </linearGradient>
      </defs>
      <!-- 格線與左側刻度 -->
      <g v-for="t in ticks" :key="t">
        <line :class="t === 0 ? 'baseline' : 'grid-line'" :x1="pad.left" :x2="width - pad.right" :y1="y(t)" :y2="y(t)" />
        <text class="y-label" :x="pad.left - 8" :y="y(t) + 3.5">{{ short(t) }}</text>
      </g>
      <!-- 面積＋折線 -->
      <path :d="area" :fill="`url(#${gradId})`" />
      <path class="line" :d="path" />
      <!-- 平均線 -->
      <template v-if="avg > 0">
        <line class="avg-line" :x1="pad.left" :x2="width - pad.right" :y1="y(avg)" :y2="y(avg)" />
        <text class="avg-label" :x="width - pad.right + 6" :y="y(avg) + 3.5">平均</text>
      </template>
      <!-- 日期 -->
      <template v-for="(p, i) in points" :key="i">
        <text v-if="showLabel(i)" :x="x(i)" :y="h - 8" text-anchor="middle">{{ p.label }}</text>
      </template>
      <!-- 最高點、最新值直接標數字 -->
      <g v-if="showPeak">
        <circle class="peak" :cx="x(peakIndex)" :cy="y(values[peakIndex]!)" r="4" />
        <text class="end-label" :x="x(peakIndex)" :y="y(values[peakIndex]!) - 10" text-anchor="middle">{{ format(values[peakIndex]!) }}</text>
      </g>
      <circle class="peak" :cx="x(last)" :cy="y(values[last]!)" r="4.5" />
      <text class="end-label" :x="x(last) + 9" :y="y(values[last]!) + 4">{{ format(values[last]!) }}</text>
      <!-- 滑鼠十字線 -->
      <g v-if="hover != null">
        <line class="cross" :x1="x(hover)" :x2="x(hover)" :y1="pad.top - 6" :y2="h - pad.bottom" />
        <circle class="hover-dot" :cx="x(hover)" :cy="y(values[hover]!)" r="5" />
      </g>
      <rect class="hit" :x="pad.left - 10" :y="0" :width="innerW + 20" :height="h" />
    </svg>
    <div v-if="tip && hover != null" class="viz-tip" :style="{ left: `${x(hover)}px`, top: `${y(tip.value)}px` }">
      <span>{{ tip.label }}</span><b>{{ format(tip.value) }}</b><span>{{ tipDiff }}</span>
    </div>
    </div>
  </div>
</template>
