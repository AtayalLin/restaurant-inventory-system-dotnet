<script setup lang="ts">
// 線條圖示（取代 emoji）：統一 24×24、線寬 1.8、顏色跟著文字色（currentColor），在各平台長得一樣
// 用法：<Icon name="stock" />；選單、店員首頁大按鈕、警示標記都用這一組
import { computed } from 'vue'

const props = defineProps<{ name: string; label?: string }>()
// 每個圖示是一組 SVG path（只畫線，不填色）
const PATHS: Record<string, string[]> = {
  home: ['M3 10.5 12 3l9 7.5', 'M5 9.5V21h14V9.5', 'M10 21v-6h4v6'],
  serve: ['M3 18h18', 'M5 18a7 7 0 0 1 14 0', 'M12 8V6', 'M10 6h4'],
  stock: ['M3 7.5 12 3l9 4.5v9L12 21l-9-4.5z', 'M3 7.5 12 12l9-4.5', 'M12 12v9'],
  orders: ['M6 3h12v18l-3-2-3 2-3-2-3 2z', 'M9 8h6', 'M9 12h6', 'M9 16h3'],
  receive: ['M2 6h11v10H2z', 'M13 9h4l4 4v3h-8z', 'M6.5 19a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3z', 'M17.5 19a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3z'],
  waste: ['M4 7h16', 'M9 7V4h6v3', 'M6 7l1 14h10l1-14', 'M10 11v6', 'M14 11v6'],
  count: ['M8 4h8v3H8z', 'M6 5H5v16h14V5h-1', 'M9 12l2 2 4-4', 'M9 17h6'],
  products: ['M4 11h16l-1.5 9h-13z', 'M7 11a5 5 0 0 1 10 0', 'M12 4v2'],
  reports: ['M4 20V10', 'M10 20V4', 'M16 20v-7', 'M3 20h18'],
  variance: ['M12 3v18', 'M7 21h10', 'M5 7h14', 'M5 7l-3 7a3 3 0 0 0 6 0z', 'M19 7l-3 7a3 3 0 0 0 6 0z'],
  pnl: ['M12 2v20', 'M17 6.5A4 4 0 0 0 13.5 5h-3a3.5 3.5 0 0 0 0 7h3a3.5 3.5 0 0 1 0 7h-3A4 4 0 0 1 7 17.5'],
  policies: ['M12 3 4 6v6c0 4.5 3.4 8 8 9 4.6-1 8-4.5 8-9V6z', 'M8.5 12l2.5 2.5 4.5-5'],
  campaigns: ['M3 17l6-6 4 4 8-8', 'M15 7h6v6'],
  settings: ['M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z', 'M12 2v3M12 19v3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M2 12h3M19 12h3M4.9 19.1 7 17M17 7l2.1-2.1'],
  cup: ['M6 8h12l-1.5 13h-9z', 'M5 8h14', 'M12 8l2-5h3'],
  lock: ['M6 11h12v10H6z', 'M8.5 11V7.5a3.5 3.5 0 0 1 7 0V11'],
  alert: ['M12 3 2 20h20z', 'M12 10v4', 'M12 17.2v.1'],
  check: ['M5 12.5l4.5 4.5L19 7.5'],
}
const paths = computed(() => PATHS[props.name] ?? [])
</script>

<template>
  <svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"
    :role="label ? 'img' : undefined" :aria-label="label" :aria-hidden="label ? undefined : 'true'">
    <path v-for="d in paths" :key="d" :d="d" />
  </svg>
</template>
