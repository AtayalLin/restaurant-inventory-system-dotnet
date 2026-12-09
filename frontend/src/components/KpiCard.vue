<script setup lang="ts">
// 重點數字卡片：kind = alert（超過目標，紅色）、good（達標，綠色）
defineProps<{ label: string; value: string; sub?: string; kind?: '' | 'alert' | 'good' }>()
</script>

<template>
  <div class="kpi" :class="kind">
    <div class="label">{{ label }}</div>
    <div class="value">{{ value }}</div>
    <div class="sub">{{ sub }}</div>
  </div>
</template>
