<script setup lang="ts">
// 線上示範版的頁首提示：固定在畫面頂端，捲動時也看得到「示範用假資料」，避免把畫面上的數字誤認為真實營運數據
// 「還原」重新整理頁面：示範資料只存在瀏覽器記憶體，重新載入就回到初始狀態
import { onBeforeUnmount, onMounted, ref } from 'vue'

const bar = ref<HTMLElement>()
// 把提示列的高度寫到 --demo-h：側欄（sticky）改成固定在提示列下方，不會被蓋住；換行（手機）時高度跟著更新
const observer = new ResizeObserver(([entry]) =>
  document.documentElement.style.setProperty('--demo-h', `${Math.ceil(entry!.target.getBoundingClientRect().height)}px`))
onMounted(() => observer.observe(bar.value!))
onBeforeUnmount(() => observer.disconnect())

function restore() { sessionStorage.clear(); location.reload() }
</script>

<template>
  <div id="demo-banner" ref="bar" class="demo-banner" role="note">
    <strong>線上示範</strong>
    <span>畫面上的門市、商品與金額都是<b>示範用假資料</b>，不是真實營運數據；資料在瀏覽器內產生，不連後端與資料庫。</span>
    <button type="button" class="demo-reset" @click="restore">還原示範資料</button>
  </div>
</template>

<style scoped>
/* 示範提示列：用警示色底，和系統本身的主色（依業態變化）區分開來 */
.demo-banner {
  position: sticky; top: 0; z-index: 30;
  display: flex; flex-wrap: wrap; align-items: center; gap: 6px 12px; padding: 8px 16px;
  background: var(--warn-soft); color: var(--ink); border-bottom: 1px solid var(--line-strong); font-size: 13px; line-height: 1.5;
}
.demo-banner strong { background: var(--warn); color: #fff; border-radius: 999px; padding: 1px 10px; font-size: 12px; letter-spacing: .04em; }
.demo-banner b { color: var(--warn); }
.demo-reset {
  margin-left: auto; border: 1px solid var(--line-strong); background: var(--card); color: var(--ink);
  border-radius: 999px; padding: 3px 12px; font-size: 12px; cursor: pointer;
}
.demo-reset:hover { border-color: var(--warn); color: var(--warn); }
</style>
