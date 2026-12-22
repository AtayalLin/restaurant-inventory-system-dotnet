<script setup lang="ts">
import { ref } from 'vue'
import { api } from '@/api/client'
import type { InventoryCountSummary, LowStockRow } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtQty } from '@/lib/format'
import { pageState, withLoading } from '@/lib/ui'
import Icon from '@/components/Icon.vue'

const session = useSession()
pageState.subtitle = `${session.business.label}・現場作業`
const low = ref<LowStockRow[]>([])
const openCount = ref<InventoryCountSummary | null>(null)

withLoading(async () => {
  const [l, c] = await Promise.all([api<LowStockRow[]>('GET', '/api/reports/low-stock'), api<InventoryCountSummary[]>('GET', '/api/inventory-counts?take=5')])
  low.value = l.ok ? l.data : []
  openCount.value = c.ok ? c.data.find(x => x.status === 'InProgress') ?? null : null
})
</script>

<template>
  <div class="tiles">
    <RouterLink class="tile" to="/serve"><Icon class="ico" name="serve" /><strong>{{ session.business.serveTitle }}</strong><span class="muted">{{ session.business.hint }}</span></RouterLink>
    <RouterLink class="tile" to="/waste"><Icon class="ico" name="waste" /><strong>登記損耗</strong><span class="muted">過期、掉落、做錯都要記</span></RouterLink>
    <RouterLink class="tile" to="/receive"><Icon class="ico" name="receive" /><strong>收貨</strong><span class="muted">點收實收與拒收</span></RouterLink>
    <RouterLink class="tile" to="/count"><Icon class="ico" name="count" /><strong>盤點</strong>
      <span class="muted"><span v-if="openCount" class="pill accent">盤點單 #{{ openCount.id }} 進行中</span><template v-else>目前沒有盤點</template></span></RouterLink>
  </div>
  <div class="card">
    <h3>該補貨的食材 <span class="muted">低於安全庫存</span></h3>
    <div class="table-wrap"><table>
      <thead><tr><th>食材</th><th class="num">庫存</th><th class="num">安全庫存</th></tr></thead>
      <tbody>
        <tr v-for="r in low" :key="r.ingredientId"><td>{{ r.name }}</td>
          <td class="num low">{{ r.stockHiddenForCount ? '盤點中' : `${fmtQty(r.stock)} ${r.unit}` }}</td><td class="num">{{ fmtQty(r.safetyStock) }}</td></tr>
        <tr v-if="!low.length"><td colspan="3" class="empty">目前都夠</td></tr>
      </tbody>
    </table></div>
  </div>
</template>
