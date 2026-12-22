<script setup lang="ts">
// 出餐：操作方式依業態不同（速食快捷份數、飲料出杯盤、正餐依份數、吃到飽備餐批次）
import { computed, reactive, ref } from 'vue'
import { api } from '@/api/client'
import type { Product, Shortage } from '@/api/types'
import { useSession } from '@/stores/session'
import { fmtMoney, fmtQty } from '@/lib/format'
import { pageState, run, toast, withLoading } from '@/lib/ui'
import Icon from '@/components/Icon.vue'

const session = useSession()
const b = computed(() => session.business)
pageState.subtitle = b.value.hint
const products = ref<Product[]>([])
const qty = reactive<Record<number, number>>({})
const tray = reactive(new Map<number, number>())
const cups = computed(() => [...tray.values()].reduce((a, n) => a + n, 0))

withLoading(async () => {
  const r = await api<Product[]>('GET', '/api/products')
  products.value = r.ok ? r.data.filter(p => p.isActive && (!session.me?.storeId || p.storeId === session.me.storeId)) : []
  products.value.forEach(p => { qty[p.id] = 1 })
})

const recipe = (p: Product) => p.recipe.map(r => `${r.ingredientName} ${fmtQty(r.quantity)}${r.unit}`).join('、')

async function serve(p: Product, quantity: number, button: EventTarget | null): Promise<boolean> {
  const r = await run<{ shortages?: Shortage[] }>(button, () => api('POST', `/api/products/${p.id}/serve`, { quantity }))
  if (r.ok) toast(`已${b.value.serveTitle}：${p.name} × ${quantity} ${b.value.unit}`)
  else if (r.status === 422 && r.data?.shortages)
    toast('庫存不足：' + r.data.shortages.map(s => `${s.name} 需要 ${fmtQty(s.required)}${s.available == null ? '' : `、只有 ${fmtQty(s.available)}`}`).join('；'), true)
  return r.ok
}

function pick(p: Product) { tray.set(p.id, (tray.get(p.id) ?? 0) + 1) }

async function sendTray(e: Event) {
  for (const [id, n] of [...tray]) {
    const p = products.value.find(x => x.id === id)!
    if (await serve(p, n, e.currentTarget)) tray.delete(id)
    else break
  }
}
</script>

<template>
  <div v-if="!products.length" class="card empty">還沒有可以出餐的商品</div>
  <template v-else>
    <div class="serve-grid">
      <template v-if="b.serveMode === 'tray'">
        <div v-for="p in products" :key="p.id" class="serve-item" :class="{ picked: tray.get(p.id) }" :data-pick="p.id" role="button" tabindex="0"
          @click="pick(p)" @keydown.enter.prevent="pick(p)" @keydown.space.prevent="pick(p)">
          <span v-if="tray.get(p.id)" class="count" :data-count="p.id">{{ tray.get(p.id) }}</span>
          <Icon class="serve-cup" name="cup" />
          <span class="name">{{ p.name }}</span><span class="price">{{ fmtMoney(p.price) }}</span>
        </div>
      </template>
      <template v-else>
        <div v-for="p in products" :key="p.id" class="serve-item">
          <span class="name">{{ p.name }}</span>
          <span class="price">{{ fmtMoney(p.price) }}｜{{ recipe(p) }}</span>
          <div class="actions">
            <template v-if="b.quick.length">
              <button v-for="q in b.quick" :key="q" class="btn" :class="{ 'btn-primary': q === 1 }" :data-serve="p.id" :data-qty="q"
                @click="serve(p, q, $event.currentTarget)">{{ q }}{{ b.serveMode === 'batch' ? ' 批' : '' }}</button>
            </template>
            <template v-else>
              <input v-model.number="qty[p.id]" type="number" min="1" max="1000" :data-qty-input="p.id" style="width:80px" :aria-label="`${p.name} 份數`">
              <button class="btn btn-primary" :data-serve="p.id" @click="serve(p, qty[p.id] ?? 1, $event.currentTarget)">出餐</button>
            </template>
          </div>
        </div>
      </template>
    </div>
    <div v-if="b.serveMode === 'tray'" class="tray">
      <span id="tray-text">{{ cups ? `出杯盤：${cups} 杯` : '出杯盤是空的' }}</span>
      <span class="row">
        <button id="tray-clear" class="btn btn-ghost" style="color:#fff" @click="tray.clear()">清空</button>
        <button id="tray-send" class="btn btn-primary" :disabled="!cups" @click="sendTray">送出</button>
      </span>
    </div>
  </template>
</template>
