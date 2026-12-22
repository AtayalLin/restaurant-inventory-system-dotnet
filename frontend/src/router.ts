// ==========================================================================
// 路由與選單：每一頁要有的權限；各身分的排列順序不同（老闆先看經營數字、店長先看門市作業、店員只放現場作業）。
// 能不能顯示只看權限清單，排列看身分。沒有權限的網址導回首頁（資料仍由 API 擋下）
// ==========================================================================
import { createRouter, createWebHashHistory, type RouteRecordRaw } from 'vue-router'
import { useSession } from '@/stores/session'
import type { Role } from '@/api/types'
// 頁面直接載入（不延遲載入）：登入後立刻開始載入資料，載入中標記不會在中間短暫消失（E2E 測試依賴這一點）
import HomeView from '@/views/HomeView.vue'
import ServeView from '@/views/ServeView.vue'
import StockView from '@/views/StockView.vue'
import OrdersView from '@/views/OrdersView.vue'
import ReceiveView from '@/views/ReceiveView.vue'
import WasteView from '@/views/WasteView.vue'
import CountView from '@/views/CountView.vue'
import ProductsView from '@/views/ProductsView.vue'
import ReportsView from '@/views/ReportsView.vue'
import VarianceView from '@/views/VarianceView.vue'
import PnlView from '@/views/PnlView.vue'
import PoliciesView from '@/views/PoliciesView.vue'
import CampaignsView from '@/views/CampaignsView.vue'
import SettingsView from '@/views/SettingsView.vue'

type Session = ReturnType<typeof useSession>

// icon：圖示名稱（對應 components/Icon.vue 的線條圖示）
export interface NavItem { key: string; icon: string; text: (s: Session) => string; show: (s: Session) => boolean }

export const NAV: NavItem[] = [
  { key: 'home', icon: 'home', text: () => '首頁', show: () => true },
  { key: 'serve', icon: 'serve', text: s => s.business.serveTitle, show: s => s.can('serve') },
  { key: 'stock', icon: 'stock', text: () => '庫存', show: s => s.can('ingredients.view') },
  { key: 'orders', icon: 'orders', text: () => '叫貨單', show: s => s.can('purchaseOrders.view') },
  { key: 'receive', icon: 'receive', text: () => '收貨', show: s => s.can('receipts.create') },
  { key: 'waste', icon: 'waste', text: () => '損耗', show: s => s.can('waste.log') },
  { key: 'count', icon: 'count', text: () => '盤點', show: s => s.can('inventoryCounts.count') || s.can('inventoryCounts.confirm') },
  { key: 'products', icon: 'products', text: () => '商品與配方', show: s => s.can('products.view') && s.me?.role !== 'Staff' },
  { key: 'reports', icon: 'reports', text: () => '營運報表', show: s => s.can('reports.operations') },
  { key: 'variance', icon: 'variance', text: () => '食材差異', show: s => s.can('reports.operations') },
  { key: 'pnl', icon: 'pnl', text: () => '損益表', show: s => s.can('reports.operations') && s.can('costs.view') },
  { key: 'policies', icon: 'policies', text: () => '核准規則', show: s => s.can('approvalPolicies.view') },
  { key: 'campaigns', icon: 'campaigns', text: () => '庫存活動', show: s => s.can('stockLevels.manage') },
  { key: 'settings', icon: 'settings', text: () => '餐廳設定', show: s => s.can('settings.manage') },
]

const ORDER: Record<Role, string[]> = {
  Owner: ['home', 'pnl', 'variance', 'orders', 'reports', 'count', 'stock', 'products', 'policies', 'campaigns', 'receive', 'waste', 'settings'],
  Manager: ['home', 'stock', 'orders', 'receive', 'waste', 'count', 'reports', 'variance', 'pnl', 'products', 'campaigns', 'policies'],
  Staff: ['home', 'serve', 'waste', 'receive', 'count', 'stock'],
}

/** 目前身分看得到的選單（依身分排列） */
export function visibleNav(s: Session): NavItem[] {
  const order = s.me ? ORDER[s.me.role] ?? ['home'] : []
  return order.map(key => NAV.find(n => n.key === key)!).filter(item => item.show(s))
}

const routes: RouteRecordRaw[] = [
  { path: '/', redirect: '/home' },
  { path: '/home', name: 'home', component: HomeView },
  { path: '/serve', name: 'serve', component: ServeView },
  { path: '/stock', name: 'stock', component: StockView },
  { path: '/orders', name: 'orders', component: OrdersView },
  { path: '/receive', name: 'receive', component: ReceiveView },
  { path: '/waste', name: 'waste', component: WasteView },
  { path: '/count', name: 'count', component: CountView },
  { path: '/products', name: 'products', component: ProductsView },
  { path: '/reports', name: 'reports', component: ReportsView },
  { path: '/variance', name: 'variance', component: VarianceView },
  { path: '/pnl', name: 'pnl', component: PnlView },
  { path: '/policies', name: 'policies', component: PoliciesView },
  { path: '/campaigns', name: 'campaigns', component: CampaignsView },
  { path: '/settings', name: 'settings', component: SettingsView },
  { path: '/:pathMatch(.*)*', redirect: '/home' },
]

export const router = createRouter({ history: createWebHashHistory(), routes })

router.beforeEach(to => {
  const session = useSession()
  if (!session.me) return true   // 還沒登入：App 顯示登入畫面
  const item = NAV.find(n => n.key === to.name)
  return item && !item.show(session) ? { name: 'home' } : true
})
