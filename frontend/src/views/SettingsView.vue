<script setup lang="ts">
// 餐廳設定（老闆）：選規模與業態帶入建議值（畫面主題與出餐方式跟著改變），再個別調整
import { reactive, ref } from 'vue'
import { api } from '@/api/client'
import type { BusinessType, RestaurantScale, Settings } from '@/api/types'
import { useSession } from '@/stores/session'
import { BUSINESS, SCALE } from '@/lib/business'
import { pageState, run, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'

const session = useSession()
pageState.subtitle = '先選規模與業態，系統帶入建議值；每一項仍可以個別調整'
const s = ref<Settings | null>(null)
const pickScale = ref<RestaurantScale>('SingleStore')
const pickType = ref<BusinessType>('FullService')
const form = reactive({ targetFoodCostPercent: 0, targetLaborCostPercent: 0, countVarianceApprovalPercent: 0, foodVarianceAlertPercent: 0,
  ownerCanCreatePurchaseOrders: true, requireSeparateCountConfirmer: false, requireFullCountToClose: false })

async function loadSettings() {
  const r = await api<Settings>('GET', '/api/settings')
  if (!r.ok) return
  s.value = r.data
  pickScale.value = r.data.scale
  pickType.value = r.data.businessType
  Object.assign(form, {
    targetFoodCostPercent: r.data.targetFoodCostPercent, targetLaborCostPercent: r.data.targetLaborCostPercent,
    countVarianceApprovalPercent: r.data.countVarianceApprovalPercent, foodVarianceAlertPercent: r.data.foodVarianceAlertPercent,
    ownerCanCreatePurchaseOrders: r.data.ownerCanCreatePurchaseOrders, requireSeparateCountConfirmer: r.data.requireSeparateCountConfirmer,
    requireFullCountToClose: r.data.requireFullCountToClose,
  })
}
withLoading(loadSettings)

async function applyPreset(e: MouseEvent) {
  const r = await run(e.currentTarget, () => api('POST', '/api/settings/preset', { scale: pickScale.value, businessType: pickType.value }), '已套用建議值，畫面已切換')
  if (r.ok) await withLoading(async () => { await session.refresh(); await loadSettings() })
}
async function save(e: SubmitEvent) {
  if ((await run(e.submitter, () => api('PUT', '/api/settings', { ...form }), '已儲存設定')).ok)
    await withLoading(async () => { await session.refresh(); await loadSettings() })
}
</script>

<template>
  <template v-if="s">
    <div class="card"><h3>餐廳規模</h3>
      <div class="choice-grid">
        <button v-for="(v, k) in SCALE" :key="k" class="choice" :class="{ active: pickScale === k }" :data-scale="k" @click="pickScale = k">
          <strong>{{ v.label }}</strong><small>{{ v.description }}</small></button>
      </div>
    </div>
    <div class="card"><h3>業態 <span class="muted">決定成本目標與出餐畫面</span></h3>
      <div class="choice-grid">
        <button v-for="(v, k) in BUSINESS" :key="k" class="choice" :class="{ active: pickType === k }" :data-type="k" @click="pickType = k">
          <strong>{{ v.label }}</strong><small>{{ v.costTarget }}</small></button>
      </div>
      <div class="row" style="margin-top:12px">
        <button id="apply-preset" class="btn btn-primary" @click="applyPreset">套用建議值</button>
        <span class="muted">會重設：老闆可否叫貨、成本目標、盤點管控、差異提醒；不會改報表期間</span>
      </div>
    </div>
    <div class="card">
      <h3>個別調整 <StatusPill :status="s.customizations.length ? [`已自訂 ${s.customizations.length} 項`, 'warn'] : ['都是建議值', 'ok']" /></h3>
      <form id="settings-form" class="stack" @submit.prevent="save($event as SubmitEvent)">
        <div class="row">
          <label>食材成本率目標（%）<input v-model.number="form.targetFoodCostPercent" type="number" step="0.1" min="0" max="100"></label>
          <label>人事成本率目標（%）<input v-model.number="form.targetLaborCostPercent" type="number" step="0.1" min="0" max="100"></label>
          <label>盤點差異門檻（%，0＝不設）<input v-model.number="form.countVarianceApprovalPercent" type="number" step="0.1" min="0" max="100"></label>
          <label>食材差異提醒（%，0＝不設）<input v-model.number="form.foodVarianceAlertPercent" type="number" step="0.1" min="0" max="100"></label>
        </div>
        <div class="row">
          <label style="flex-direction:row;align-items:center;gap:8px"><input v-model="form.ownerCanCreatePurchaseOrders" type="checkbox">老闆參與日常作業（叫貨、收貨、損耗、盤點）</label>
          <label style="flex-direction:row;align-items:center;gap:8px"><input v-model="form.requireSeparateCountConfirmer" type="checkbox">盤點與確認分開</label>
          <label style="flex-direction:row;align-items:center;gap:8px"><input v-model="form.requireFullCountToClose" type="checkbox">期末沒有全盤不能結算</label>
        </div>
        <button class="btn btn-primary">儲存</button>
      </form>
    </div>
  </template>
</template>
