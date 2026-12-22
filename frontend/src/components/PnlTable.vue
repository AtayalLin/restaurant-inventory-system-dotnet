<script setup lang="ts">
// 損益表：小計列加粗、超過目標標紅與警示圖示、可以展開費用細項
// 「占營業額」欄附小長條：長度＝占比（0～100%），黑色刻度＝目標，超過目標整條變紅
// 利潤類小計若為負數，整列標紅（虧損一眼就看得到）
import type { PnlLine } from '@/api/types'
import { fmtMoney, fmtPct } from '@/lib/format'
import Icon from './Icon.vue'

defineProps<{ lines: PnlLine[]; withDetails?: boolean }>()
const subtotal = new Set(['grossProfit', 'primeCost', 'controllableProfit', 'operatingProfit', 'fourWallEbitda', 'netProfit'])
const profitKeys = new Set(['grossProfit', 'controllableProfit', 'operatingProfit', 'fourWallEbitda', 'netProfit'])
const clamp = (v: number | null) => `${Math.min(Math.max(v ?? 0, 0), 100).toFixed(1)}%`
</script>

<template>
  <div class="table-wrap">
    <table class="pnl">
      <thead><tr><th>科目</th><th class="num">金額</th><th class="num">占營業額</th><th class="num">目標</th></tr></thead>
      <tbody>
        <template v-for="l in lines" :key="l.key">
          <tr :class="{ subtotal: subtotal.has(l.key), loss: profitKeys.has(l.key) && l.amount < 0 }">
            <td>{{ l.name }}</td>
            <td class="num">{{ fmtMoney(l.amount) }}</td>
            <td class="num">
              <span class="cell-bar">
                <span v-if="l.key !== 'sales' && l.percentOfSales != null" class="track" aria-hidden="true">
                  <span class="fill" :class="{ over: l.overTarget }" :style="{ width: clamp(l.percentOfSales) }" />
                  <span v-if="l.targetPercent != null" class="tick" :style="{ left: clamp(l.targetPercent) }" />
                </span><span v-else />
                <span :class="{ low: l.overTarget }">{{ fmtPct(l.percentOfSales) }}</span>
              </span>
            </td>
            <td class="num">{{ l.targetPercent == null ? '' : fmtPct(l.targetPercent) }}<span v-if="l.overTarget" class="over-mark"><Icon class="icon-inline" name="alert" />超標</span></td>
          </tr>
          <template v-if="withDetails && l.details">
            <tr v-for="d in l.details.filter(x => x.amount)" :key="d.category" class="detail">
              <td>{{ d.name }}</td><td class="num">{{ fmtMoney(d.amount) }}</td><td /><td />
            </tr>
          </template>
        </template>
      </tbody>
    </table>
  </div>
</template>
