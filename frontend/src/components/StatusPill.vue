<script setup lang="ts">
// 狀態標籤：[文字, 樣式]，樣式為 ok／warn／danger／accent／空字串
defineProps<{ status: [string, string] | undefined }>()
</script>

<template>
  <span v-if="status" class="pill" :class="status[1]">{{ status[0] }}</span>
</template>
