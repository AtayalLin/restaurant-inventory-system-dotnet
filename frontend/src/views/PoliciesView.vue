<script setup lang="ts">
// 核准規則：店長在規則內可以自行核准叫貨單；超過金額或每週上限轉給老闆（活動規則優先於平常規則）
import { reactive, ref } from 'vue'
import { api, ifMatch } from '@/api/client'
import type { ApprovalPolicy } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtMoney } from '@/lib/format'
import { pageState, run, withLoading } from '@/lib/ui'
import StatusPill from '@/components/StatusPill.vue'

const session = useSession()
pageState.subtitle = '店長在規則內可以自行核准叫貨單；超過金額或每週上限轉給老闆（活動規則優先於平常規則）'
const manage = session.can('approvalPolicies.manage')
const policies = ref<ApprovalPolicy[]>([])
const editing = ref<ApprovalPolicy | null>(null)
const empty = () => ({ name: '', maxOrderAmount: '' as number | '', maxWeeklyAmount: '' as number | '', tolerance: 0, startDate: '', endDate: '',
  storeIds: session.stores.map(s => s.storeId) })
const form = reactive(empty())
const storeName = (id: number) => session.stores.find(s => s.storeId === id)?.storeName ?? `門市 ${id}`

const load = () => withLoading(async () => {
  const r = await api<ApprovalPolicy[]>('GET', '/api/approval-policies')
  policies.value = r.ok ? r.data : []
})
load()

function edit(p: ApprovalPolicy) {
  editing.value = p
  Object.assign(form, { name: p.name ?? '', maxOrderAmount: p.maxOrderAmount, maxWeeklyAmount: p.maxWeeklyAmount ?? '',
    tolerance: p.overReceiptTolerancePercent, startDate: p.startDate ?? '', endDate: p.endDate ?? '' })
}

async function submit(e: SubmitEvent) {
  const body = { name: form.name || null, maxOrderAmount: Number(form.maxOrderAmount),
    maxWeeklyAmount: form.maxWeeklyAmount === '' ? null : Number(form.maxWeeklyAmount), overReceiptTolerancePercent: Number(form.tolerance || 0),
    startDate: form.startDate || null, endDate: form.endDate || null }
  const p = editing.value
  const r = p
    ? await run(e.submitter, () => api('PUT', `/api/approval-policies/${p.id}`, { ...body, rowVersion: p.rowVersion }), '已修改規則')
    : await run(e.submitter, () => api('POST', '/api/approval-policies', { ...body, storeIds: form.storeIds }), '已新增規則')
  if (r.ok) { editing.value = null; Object.assign(form, empty()); await load() }
}

async function remove(p: ApprovalPolicy, e: MouseEvent) {
  if (!confirm(`刪除「${p.name ?? '平常規則'}」？刪除後資料保留供稽核，但不再用來判斷。`)) return
  if ((await run(e.currentTarget, () => api('DELETE', `/api/approval-policies/${p.id}`, undefined, ifMatch(p.rowVersion)), '已刪除規則')).ok) await load()
}
</script>

<template>
  <div class="grid grid-2">
    <div class="card"><h3>核准規則</h3>
      <div class="table-wrap"><table>
        <thead><tr><th>門市</th><th>名稱</th><th class="num">單張上限</th><th class="num">每週上限</th><th class="num">超收容差</th><th>期間</th><th /></tr></thead>
        <tbody>
          <tr v-for="p in policies" :key="p.id"><td>{{ storeName(p.storeId) }}</td><td>{{ p.name ?? '平常規則' }}</td><td class="num">{{ fmtMoney(p.maxOrderAmount) }}</td>
            <td class="num">{{ p.maxWeeklyAmount == null ? '不限' : fmtMoney(p.maxWeeklyAmount) }}</td><td class="num">{{ p.overReceiptTolerancePercent }}%</td>
            <td><template v-if="p.startDate"><StatusPill :status="['活動', 'accent']" /> {{ p.startDate }}～{{ p.endDate }}</template><template v-else>平常</template></td>
            <td><template v-if="manage"><button class="btn btn-sm" :data-edit="p.id" @click="edit(p)">修改</button>
              <button class="btn btn-sm btn-danger" :data-del="p.id" @click="remove(p, $event)">刪除</button></template></td></tr>
          <tr v-if="!policies.length"><td colspan="7" class="empty">還沒有核准規則：所有叫貨單都要老闆核准</td></tr>
        </tbody>
      </table></div>
    </div>
    <div v-if="manage" id="policy-form-card" class="card">
      <h3 id="policy-form-title">{{ editing ? `修改規則（${storeName(editing.storeId)}）` : '新增規則' }}</h3>
      <form id="policy-form" class="stack" @submit.prevent="submit($event as SubmitEvent)">
        <fieldset v-if="!editing" class="row" style="border:1px solid var(--line);border-radius:10px;padding:10px"><legend>套用到哪些門市</legend>
          <label v-for="s in session.stores" :key="s.storeId" style="flex-direction:row;align-items:center;gap:6px">
            <input v-model="form.storeIds" type="checkbox" name="store" :value="s.storeId">{{ s.storeName }}</label>
        </fieldset>
        <div class="row"><label>名稱（活動規則請命名，例如「尾牙」）<input v-model="form.name" name="name" maxlength="100"></label></div>
        <div class="row">
          <label>單張金額上限<input v-model.number="form.maxOrderAmount" name="maxOrderAmount" type="number" min="0" step="1" required></label>
          <label>每週累計上限（空白＝不限）<input v-model.number="form.maxWeeklyAmount" name="maxWeeklyAmount" type="number" min="0" step="1"></label>
          <label>超收容差 %<input v-model.number="form.tolerance" name="tolerance" type="number" min="0" max="100" step="0.1"></label>
        </div>
        <div class="row">
          <label>活動開始（平常規則留白）<input v-model="form.startDate" name="startDate" type="date"></label>
          <label>活動結束<input v-model="form.endDate" name="endDate" type="date"></label>
        </div>
        <div class="row"><button class="btn btn-primary">{{ editing ? '儲存修改' : '新增規則' }}</button>
          <button v-if="editing" type="button" class="btn" @click="editing = null; Object.assign(form, empty())">取消修改</button></div>
      </form>
    </div>
    <div v-else class="card"><h3>說明</h3><p class="muted">核准規則由老闆設定；店長在規則內的叫貨單可以自行核准。</p></div>
  </div>
</template>
