<script setup lang="ts">
// 損益表：小計列加粗、超過目標標紅與 ⚠、可以展開費用細項
import type { PnlLine } from '@/api/types'
import { fmtMoney, fmtPct } from '@/lib/format'

defineProps<{ lines: PnlLine[]; withDetails?: boolean }>()
const subtotal = new Set(['grossProfit', 'primeCost', 'controllableProfit', 'operatingProfit', 'fourWallEbitda', 'netProfit'])
</script>

<template>
  <div class="table-wrap">
    <table class="pnl">
      <thead><tr><th>科目</th><th class="num">金額</th><th class="num">占營業額</th><th class="num">目標</th></tr></thead>
      <tbody>
        <template v-for="l in lines" :key="l.key">
          <tr :class="{ subtotal: subtotal.has(l.key) }">
            <td>{{ l.name }}</td>
            <td class="num">{{ fmtMoney(l.amount) }}</td>
            <td class="num" :class="{ low: l.overTarget }">{{ fmtPct(l.percentOfSales) }}</td>
            <td class="num">{{ l.targetPercent == null ? '' : fmtPct(l.targetPercent) }}{{ l.overTarget ? ' ⚠' : '' }}</td>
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
