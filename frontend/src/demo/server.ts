// ==========================================================================
// 線上示範的假 API：只在 GitHub Pages 版本（VITE_DEMO=true）由 api/client.ts 呼叫，取代真正的 fetch
// 依網址與方法對應到下面的處理函式，回傳的格式與 ASP.NET Core 後端相同（camelCase、ProblemDetails）。
// 規則只做到「畫面操作看得出效果」的程度：真正的交易、併發、權限檢查仍在後端，由 543 項測試驗證
// ==========================================================================
import type { ApiResult } from '@/api/client'
import { taipeiDate } from '@/lib/format'
import { WASTE_REASONS } from '@/lib/business'
import { createDemoDb, DEMO_USERS, STORES, type DemoDb, type DemoUser, type Ing, type Po, type Prod } from './data'

let db: DemoDb = createDemoDb()

/** 重新產生示範資料（測試或「還原示範資料」用） */
export function resetDemo() { db = createDemoDb() }

// ---------- 小工具 ----------

type Body = Record<string, any>
type Query = URLSearchParams
interface Ctx { user: DemoUser; perms: string[]; body: Body; query: Query; headers: Record<string, string> }

const ok = <T>(data: T, status = 200): ApiResult<T> => ({ ok: true, status, data })
const fail = (status: number, title: string): ApiResult<any> => ({ ok: false, status, data: { title } })
const invalid = (field: string, message: string): ApiResult<any> => ({ ok: false, status: 400, data: { title: '欄位驗證失敗', errors: { [field]: [message] } } })
const round = (v: number, digits = 2) => Math.round(v * 10 ** digits) / 10 ** digits
const pct = (part: number, whole: number) => whole === 0 ? null : round(part / whole * 100, 1)
const rv = (version: number) => `demo-v${version}`
const nowIso = () => new Date().toISOString()

/** 與後端 Permissions.For 相同的角色 → 權限清單 */
const ALL_PERMS = ['serve', 'ingredients.view', 'ingredients.manage', 'ingredients.manageHeadquarters', 'costs.view', 'products.view', 'products.manage',
  'products.manageHeadquarters', 'purchaseOrders.view', 'purchaseOrders.create', 'purchaseOrders.approve', 'purchaseOrders.approveOwnerLevel',
  'purchaseOrders.cancel', 'purchaseOrders.close', 'receipts.create', 'waste.log', 'inventoryCounts.count', 'inventoryCounts.manage',
  'inventoryCounts.confirm', 'stockLevels.manage', 'approvalPolicies.view', 'approvalPolicies.manage', 'settings.manage', 'reports.lowStock',
  'reports.operations', 'reports.chain']
function permissionsFor(user: DemoUser): string[] {
  if (user.role === 'Owner') return db.settings.ownerCanCreatePurchaseOrders ? ALL_PERMS
    : ALL_PERMS.filter(p => !['purchaseOrders.create', 'receipts.create', 'waste.log', 'inventoryCounts.count', 'inventoryCounts.manage'].includes(p))
  if (user.role === 'Manager') return ALL_PERMS.filter(p => !['ingredients.manageHeadquarters', 'products.manageHeadquarters',
    'purchaseOrders.approveOwnerLevel', 'approvalPolicies.manage', 'settings.manage'].includes(p))
  return ['serve', 'ingredients.view', 'products.view', 'purchaseOrders.view', 'receipts.create', 'waste.log', 'inventoryCounts.count', 'reports.lowStock']
}

/** 這個人看得到哪些門市：老闆全部，店長、店員只有自己的門市；老闆可用 storeId 參數指定一家 */
function storeScope(c: Ctx, storeId?: number | null): number[] {
  if (c.user.storeId) return [c.user.storeId]
  return storeId ? [storeId] : STORES.map(s => s.id)
}
/** 建立資料時的門市：老闆用 body.storeId，其他人用自己的門市 */
const targetStore = (c: Ctx) => c.user.storeId ?? Number(c.body.storeId ?? 1)
const canSeeCost = (c: Ctx) => c.perms.includes('costs.view')
const ingredient = (id: number) => db.ingredients.find(i => i.id === id)
const storeName = (id: number) => STORES.find(s => s.id === id)?.name ?? `門市 ${id}`
const userStamp = (c: Ctx) => ({ userId: c.user.id, username: c.user.username, at: nowIso() })

/** from～to 之間的每一天（含頭尾） */
function eachDay(from: string, to: string): string[] {
  const days: string[] = []
  for (let d = new Date(`${from}T00:00:00Z`); d.toISOString().slice(0, 10) <= to && days.length < 400; d.setUTCDate(d.getUTCDate() + 1))
    days.push(d.toISOString().slice(0, 10))
  return days
}

/** 自然月期間（與後端 ReportingCalendar 的名稱格式相同） */
function monthOf(date: string) {
  const [y, m] = date.split('-').map(Number) as [number, number]
  const start = `${y}-${String(m).padStart(2, '0')}-01`
  const end = new Date(Date.UTC(y, m, 0)).toISOString().slice(0, 10)
  return { name: `${y} 年 ${m} 月`, start, end }
}

// ---------- 庫存標準量（活動期間套用活動的值）與食材回應 ----------

function activeCampaignItem(i: Ing) {
  const today = taipeiDate()
  for (const c of db.campaigns.filter(x => x.storeId === i.storeId && x.startDate <= today && x.endDate >= today)) {
    const item = c.items.find(x => x.ingredientId === i.id)
    if (item) return { campaign: c, item }
  }
  return null
}

function ingredientDto(i: Ing, c: Ctx) {
  const active = activeCampaignItem(i)
  const safety = active?.item.safetyStock ?? i.safetyStock
  const max = active?.item.maxStockQty ?? i.maxStockQty
  const openOrders = db.orders.filter(o => o.storeId === i.storeId)
  const pendingQty = openOrders.filter(o => o.status === 'Pending').flatMap(o => o.lines).filter(l => l.ingredientId === i.id).reduce((s, l) => s + l.orderedQty, 0)
  const inTransitQty = openOrders.filter(o => o.status === 'Approved' || o.status === 'PartiallyReceived').flatMap(o => o.lines)
    .filter(l => l.ingredientId === i.id).reduce((s, l) => s + Math.max(l.orderedQty - l.receivedQty, 0), 0)
  // 盲盤：店員在盤點進行中看不到系統數量
  const hidden = c.user.role === 'Staff' && db.counts.some(x => x.storeId === i.storeId && x.status === 'InProgress' && x.lines.some(l => l.ingredientId === i.id))
  return {
    // 最上層是平常的標準量；stockLevel 是目前生效的值（活動期間套用活動的值），與後端 IngredientResponse 相同
    id: i.id, storeId: i.storeId, name: i.name, unit: i.unit, stock: hidden ? null : i.stock, safetyStock: i.safetyStock, maxStockQty: i.maxStockQty,
    minOrderQty: i.minOrderQty, enforceMinOrderQty: i.enforceMinOrderQty, unitCost: canSeeCost(c) ? i.unitCost : null,
    stockLevel: { safetyStock: safety, maxStockQty: max, campaignId: active?.campaign.id ?? null, campaignName: active?.campaign.name ?? null },
    pendingQty, inTransitQty, suggestedOrderQty: hidden ? null : max > 0 ? Math.max(0, max - i.stock - pendingQty - inTransitQty) : null,
    belowSafetyStock: !hidden && i.stock < safety, stockHiddenForCount: hidden, rowVersion: rv(i.version),
  }
}

const productDto = (p: Prod) => ({
  id: p.id, storeId: p.storeId, name: p.name, price: p.price, source: p.source, isActive: p.isActive, rowVersion: rv(p.version),
  recipe: p.recipe.map(r => { const i = ingredient(r.ingredientId); return { ingredientId: r.ingredientId, ingredientName: i?.name ?? '', unit: i?.unit ?? '', quantity: r.quantity } }),
})
const recipeCost = (p: Prod) => p.recipe.reduce((s, r) => s + r.quantity * (ingredient(r.ingredientId)?.unitCost ?? 0), 0)

// ---------- 銷售與報表的共用計算 ----------

/** 某家門市某一天：份數、營業額、理論食材成本 */
function dayTotals(date: string, storeId: number) {
  const byProduct = db.sales.get(date)?.get(storeId)
  let servings = 0, sales = 0, foodCost = 0
  byProduct?.forEach((n, productId) => {
    const p = db.products.find(x => x.id === productId)
    if (!p) return
    servings += n; sales += n * p.price; foodCost += n * recipeCost(p)
  })
  return { servings, sales, foodCost }
}

/** 某家門市某一天的進貨金額：示範公式的定期進貨（每週一、三、五，約兩天多的用量；今天還沒進）＋ 當天實際收貨的叫貨單 */
function purchaseAmount(date: string, storeId: number) {
  const real = db.orders.filter(o => o.storeId === storeId && o.receivedOn === date)
    .reduce((s, o) => s + o.lines.reduce((a, l) => a + l.receivedQty * l.unitCost, 0), 0)
  const weekday = new Date(`${date}T00:00:00Z`).getUTCDay()
  const regular = date !== taipeiDate() && [1, 3, 5].includes(weekday) ? Math.round(dayTotals(date, storeId).foodCost * 2.3 / 10) * 10 : 0
  return regular + real
}

function dailySummary(from: string, to: string, stores: number[]) {
  const days = eachDay(from, to).map(date => {
    let servings = 0, sales = 0, foodCost = 0, purchase = 0
    for (const s of stores) {
      const t = dayTotals(date, s)
      servings += t.servings; sales += t.sales; foodCost += t.foodCost; purchase += purchaseAmount(date, s)
    }
    // 比上週同一天成長多少 %（與後端 DailySummaryBuilder 相同）；上週同一天沒有營業額時為 null
    const lastWeekDate = new Date(`${date}T00:00:00Z`); lastWeekDate.setUTCDate(lastWeekDate.getUTCDate() - 7)
    const lastWeek = stores.reduce((a, s) => a + dayTotals(lastWeekDate.toISOString().slice(0, 10), s).sales, 0)
    const change = lastWeek ? round((sales - lastWeek) / lastWeek * 100, 1) : null
    return { date, servings, sales: round(sales), foodCost: round(foodCost), foodCostPercent: pct(foodCost, sales), purchaseAmount: round(purchase), salesChangePercent: change }
  })
  const sum = (k: 'servings' | 'sales' | 'foodCost' | 'purchaseAmount') => round(days.reduce((s, d) => s + d[k], 0))
  return { days, total: { servings: sum('servings'), sales: sum('sales'), foodCost: sum('foodCost'), foodCostPercent: pct(sum('foodCost'), sum('sales')), purchaseAmount: sum('purchaseAmount') } }
}

function salesTotal(from: string, to: string, stores: number[]) {
  return eachDay(from, to).reduce((s, d) => s + stores.reduce((a, st) => a + dayTotals(d, st).sales, 0), 0)
}

const reasonText = (r: string) => WASTE_REASONS.find(([k]) => k === r)?.[1] ?? r

function wasteReport(from: string, to: string, stores: number[]) {
  const rows = db.waste.filter(w => stores.includes(w.storeId) && w.date >= from && w.date <= to)
  const cost = (w: typeof rows[number]) => w.quantity * (ingredient(w.ingredientId)?.unitCost ?? 0)
  const totalCost = round(rows.reduce((s, w) => s + cost(w), 0))
  const sales = round(salesTotal(from, to, stores))
  const byReason = new Map<string, number>()
  const byIngredient = new Map<string, { ingredientId: number; name: string; unit: string; quantity: number; cost: number }>()
  for (const w of rows) {
    byReason.set(w.reason, (byReason.get(w.reason) ?? 0) + cost(w))
    const i = ingredient(w.ingredientId)!
    const row = byIngredient.get(i.name) ?? { ingredientId: i.id, name: i.name, unit: i.unit, quantity: 0, cost: 0 }
    row.quantity += w.quantity; row.cost = round(row.cost + cost(w))
    byIngredient.set(i.name, row)
  }
  return {
    totalCost, sales, wastePercentOfSales: pct(totalCost, sales),
    byReason: [...byReason].map(([reason, c]) => ({ reason, reasonText: reasonText(reason), cost: round(c) })).sort((a, b) => b.cost - a.cost),
    byIngredient: [...byIngredient.values()].sort((a, b) => b.cost - a.cost),
  }
}

/** 食材差異：理論用量（出餐 × 配方）＋ 已登記損耗 ＋ 無法解釋的差異（示範用：理論用量的 0.5%～2.5%） */
function foodVariance(storeId: number, from: string, to: string) {
  const days = eachDay(from, to)
  const sales = salesTotal(from, to, [storeId])
  const rows = db.ingredients.filter(i => i.storeId === storeId).map(i => {
    let theoreticalQty = 0
    for (const d of days) db.sales.get(d)?.get(storeId)?.forEach((n, pid) => {
      const r = db.products.find(p => p.id === pid)?.recipe.find(x => x.ingredientId === i.id)
      if (r) theoreticalQty += n * r.quantity
    })
    const wasteQty = db.waste.filter(w => w.ingredientId === i.id && w.date >= from && w.date <= to).reduce((s, w) => s + w.quantity, 0)
    const unexplainedQty = Math.round(theoreticalQty * (0.005 + (i.id % 5) * 0.005))
    const used = theoreticalQty + wasteQty + unexplainedQty
    const purchasedQty = Math.round(used * 1.02)
    const closingQty = i.stock
    const openingQty = Math.max(0, Math.round(closingQty - purchasedQty + used))
    return { ingredientId: i.id, name: i.name, openingQty, purchasedQty, closingQty, theoreticalQty: round(theoreticalQty), wasteQty, unexplainedQty, actualCost: round(used * i.unitCost), _i: i }
  })
  const costOf = (k: 'theoreticalQty' | 'wasteQty' | 'unexplainedQty') => round(rows.reduce((s, r) => s + r[k] * r._i.unitCost, 0))
  const theoreticalCost = costOf('theoreticalQty'), wasteCost = costOf('wasteQty'), unexplainedCost = costOf('unexplainedQty')
  const actualCost = round(theoreticalCost + wasteCost + unexplainedCost)
  const t = pct(theoreticalCost, sales), a = pct(actualCost, sales)
  const variancePercent = t == null || a == null ? null : round(a - t, 1)
  const closing = db.closings.get(`${storeId}|${from}`)
  return {
    storeId, sales: round(sales), theoreticalCost, wasteCost, unexplainedCost, actualCost,
    theoreticalFoodCostPercent: t, actualFoodCostPercent: a, variancePercent,
    targetFoodCostPercent: db.settings.targetFoodCostPercent, varianceAlertPercent: db.settings.foodVarianceAlertPercent,
    varianceAlert: db.settings.foodVarianceAlertPercent > 0 && variancePercent != null && variancePercent > db.settings.foodVarianceAlertPercent,
    hasClosingFullCount: db.counts.some(x => x.storeId === storeId && x.scope === 'Full' && x.status === 'Completed' && (x.confirmedAt ?? '') >= from),
    closed: closing ? { id: 1, closedBy: closing } : null,
    rows: rows.map(({ _i, ...r }) => r),
  }
}

// ---------- 損益表（與 ProfitAndLossService 相同的層級與科目） ----------

const LABOR = ['Salaries', 'Benefits'], CONTROLLABLE = ['Utilities', 'Marketing', 'Repairs', 'Administrative', 'OtherControllable'], OCCUPANCY = ['Rent', 'PropertyTaxInsurance']
const CATEGORY_TEXT: Record<string, string> = { Salaries: '薪資', Benefits: '勞健保與福利', Utilities: '水電瓦斯', Marketing: '行銷', Repairs: '維修保養',
  Administrative: '行政與一般', OtherControllable: '其他營業費用', Rent: '租金', PropertyTaxInsurance: '房屋稅與保險', Depreciation: '折舊', Interest: '利息', HeadquartersOverhead: '總部費用' }
const group = (c: string) => LABOR.includes(c) ? '人事' : CONTROLLABLE.includes(c) ? '可控費用' : OCCUPANCY.includes(c) ? '佔用成本' : c === 'HeadquartersOverhead' ? '總部' : '非營業'
const level = () => ({ SingleStore: 'GrossProfit', MultiStore: 'OperatingProfit', Chain: 'FourWall' })[db.settings.scale]

function storePnl(storeId: number, period: ReturnType<typeof monthOf>) {
  const to = period.end > taipeiDate() ? taipeiDate() : period.end
  const food = foodVariance(storeId, period.start, to)
  const exp = db.expenses.get(`${storeId}|${period.start}`) ?? {}
  const sum = (cs: string[]) => cs.reduce((s, c) => s + (exp[c] ?? 0), 0)
  const details = (cs: string[]) => cs.map(c => ({ category: c, name: CATEGORY_TEXT[c]!, group: group(c), amount: exp[c] ?? 0 }))
  const sales = food.sales, foodCost = food.actualCost
  const labor = sum(LABOR), controllable = sum(CONTROLLABLE), occupancy = sum(OCCUPANCY)
  const gross = sales - foodCost, controllableProfit = gross - labor - controllable, operating = controllableProfit - occupancy
  const s = db.settings
  const line = (key: string, name: string, amount: number, target: number | null = null, d: ReturnType<typeof details> | null = null) => {
    const p = pct(amount, sales)
    return { key, name, amount: round(amount), percentOfSales: p, targetPercent: target, overTarget: target != null && p != null && p > target, details: d }
  }
  const lines = [line('sales', '營業額', sales), line('foodCost', '食材成本（實際）', foodCost, s.targetFoodCostPercent), line('grossProfit', '食材毛利', gross)]
  const lv = level()
  if (lv !== 'GrossProfit' || labor > 0) {
    lines.push(line('labor', '人事成本', labor, s.targetLaborCostPercent, details(LABOR)))
    lines.push(line('primeCost', '主要成本（食材＋人事）', foodCost + labor, s.targetFoodCostPercent + s.targetLaborCostPercent))
  }
  if (lv !== 'GrossProfit') {
    lines.push(line('controllable', '可控費用', controllable, null, details(CONTROLLABLE)))
    lines.push(line('controllableProfit', '可控利潤', controllableProfit))
    lines.push(line('occupancy', '佔用成本', occupancy, null, details(OCCUPANCY)))
  }
  if (lv === 'OperatingProfit') {
    const dep = exp.Depreciation ?? 0, interest = exp.Interest ?? 0
    lines.push(line('operatingProfit', '門市營業利益', operating), line('depreciation', '折舊', dep), line('interest', '利息', interest),
      line('netProfit', '門市淨利', operating - dep - interest))
  }
  if (lv === 'FourWall') lines.push(line('fourWallEbitda', '四牆利潤（不含總部費用、折舊、利息）', operating))
  return { storeId, storeName: storeName(storeId), periodName: period.name, level: lv, foodCostClosed: !!food.closed, lines }
}

function companyPnl(period: ReturnType<typeof monthOf>) {
  const stores = STORES.map(s => storePnl(s.id, period))
  const keys = stores[0]!.lines.map(l => l.key)
  const amount = (k: string) => stores.reduce((s, p) => s + (p.lines.find(l => l.key === k)?.amount ?? 0), 0)
  const sales = amount('sales')
  const totals = keys.map(k => {
    const first = stores[0]!.lines.find(l => l.key === k)!
    const a = amount(k), p = pct(a, sales)
    return { ...first, amount: round(a), percentOfSales: p, overTarget: first.targetPercent != null && p != null && p > first.targetPercent, details: null }
  })
  const hq = db.expenses.get(`hq|${period.start}`)?.HeadquartersOverhead ?? 0
  const bottom = [...totals].reverse().find(l => ['fourWallEbitda', 'netProfit', 'operatingProfit', 'primeCost', 'grossProfit'].includes(l.key))
  const storeProfit = bottom?.key === 'primeCost' ? sales - bottom.amount : bottom?.amount ?? 0
  const companyProfit = round(storeProfit - hq)
  return { periodName: period.name, level: level(), stores, totals, headquartersOverhead: hq, companyProfit, companyProfitPercent: pct(companyProfit, sales) }
}

// ---------- 叫貨單 ----------

function poDto(o: Po, c: Ctx) {
  const show = canSeeCost(c)
  const lines = o.lines.map(l => {
    const i = ingredient(l.ingredientId)
    return { ingredientId: l.ingredientId, ingredientName: i?.name ?? '', unit: i?.unit ?? '', orderedQty: l.orderedQty, receivedQty: l.receivedQty,
      unitCost: show ? l.unitCost : null, amount: show ? round(l.orderedQty * l.unitCost) : null }
  })
  return { id: o.id, storeId: o.storeId, status: o.status, note: o.note, created: o.created, approved: o.approved, approvalLevel: o.approvalLevel,
    approvalReason: show ? o.approvalReason : null, lines, totalAmount: show ? round(lines.reduce((s, l) => s + (l.amount ?? 0), 0)) : null,
    warnings: [] as string[], rowVersion: rv(o.version) }
}

/** 目前適用的核准規則：活動規則（有起訖日且今天在期間內）優先於平常規則 */
function effectivePolicy(storeId: number) {
  const today = taipeiDate()
  const live = db.policies.filter(p => !p.deleted && p.storeId === storeId)
  return live.find(p => p.startDate && p.endDate && p.startDate <= today && p.endDate >= today) ?? live.find(p => !p.startDate) ?? null
}

// ---------- 盤點 ----------

function countDetail(id: number, c: Ctx) {
  const x = db.counts.find(k => k.id === id)
  if (!x) return null
  // 系統數量只給「檢視差異」的人，而且要等盤點送出之後（盲盤）
  const review = c.perms.includes('inventoryCounts.confirm') && x.status !== 'InProgress'
  const show = canSeeCost(c)
  const lines = x.lines.map(l => {
    const i = ingredient(l.ingredientId)!
    const systemQty = review ? i.stock : null
    const varianceQty = systemQty != null && l.countedQty != null ? round(l.countedQty - systemQty) : null
    return { ingredientId: i.id, name: i.name, unit: i.unit, countedQty: l.countedQty, countedBy: l.countedBy, countedAt: l.countedAt,
      systemQty, varianceQty, varianceValue: varianceQty != null && show ? round(varianceQty * i.unitCost) : null }
  })
  const systemValue = review && show ? round(x.lines.reduce((s, l) => s + ingredient(l.ingredientId)!.stock * ingredient(l.ingredientId)!.unitCost, 0)) : null
  const varianceValue = review && show ? round(lines.reduce((s, l) => s + (l.varianceValue ?? 0), 0)) : null
  return { id: x.id, storeId: x.storeId, scope: x.scope, status: x.status, lineCount: lines.length, countedLineCount: lines.filter(l => l.countedQty != null).length,
    lines, systemValue, varianceValue, variancePercent: systemValue && varianceValue != null ? pct(varianceValue, systemValue) : null,
    requiresOwnerApproval: review ? false : null, rowVersion: rv(x.version) }
}

// ---------- 系統設定 ----------

const PRESET_COST: Record<string, [number, number]> = { QuickService: [29, 27], Beverage: [22, 27], FullService: [30, 30], Buffet: [38, 22] }
function preset(scale: DemoDb['settings']['scale'], businessType: DemoDb['settings']['businessType']) {
  const [food, labor] = PRESET_COST[businessType] ?? [30, 30]
  return { scale, businessType, ownerCanCreatePurchaseOrders: scale !== 'Chain', targetFoodCostPercent: food, targetLaborCostPercent: labor,
    requireSeparateCountConfirmer: scale === 'Chain', countVarianceApprovalPercent: scale === 'Chain' ? 2 : 0,
    foodVarianceAlertPercent: scale === 'SingleStore' ? 0 : 2, requireFullCountToClose: scale === 'Chain' }
}
function settingsDto() {
  const s = db.settings
  const p = preset(s.scale, s.businessType) as Record<string, unknown>
  const customizations = Object.keys(p).filter(k => (s as Record<string, unknown>)[k] !== p[k])
  return { ...s, reportingPeriod: 'CalendarMonth', periodAnchorDate: null, targetPrimeCostPercent: s.targetFoodCostPercent + s.targetLaborCostPercent, customizations }
}

// ---------- 路由表：[方法, 網址規則, 需要的權限（可省略）, 處理函式] ----------

type Handler = (c: Ctx, id: number) => ApiResult<any>
const routes: [string, RegExp, string | null, Handler][] = [
  ['GET', /^\/api\/auth\/me$/, null, c => ok({ id: c.user.id, username: c.user.username, role: c.user.role, storeId: c.user.storeId, permissions: c.perms })],
  ['GET', /^\/api\/settings$/, null, () => ok(settingsDto())],
  ['PUT', /^\/api\/settings$/, 'settings.manage', c => { Object.assign(db.settings, pick(c.body, Object.keys(db.settings))); return ok(settingsDto()) }],
  ['POST', /^\/api\/settings\/preset$/, 'settings.manage', c => { db.settings = preset(c.body.scale, c.body.businessType); return ok(settingsDto()) }],

  ['GET', /^\/api\/reporting-periods$/, null, c => {
    const periods: ReturnType<typeof monthOf>[] = []
    for (let d = c.query.get('from') ?? taipeiDate(); d <= (c.query.get('to') ?? taipeiDate()); ) {
      const p = monthOf(d); periods.push(p)
      const next = new Date(`${p.end}T00:00:00Z`); next.setUTCDate(next.getUTCDate() + 1); d = next.toISOString().slice(0, 10)
    }
    return ok(periods)
  }],

  // 食材
  ['GET', /^\/api\/ingredients$/, 'ingredients.view', c => ok(db.ingredients.filter(i => storeScope(c).includes(i.storeId)).map(i => ingredientDto(i, c)))],
  ['POST', /^\/api\/ingredients$/, 'ingredients.manage', c => {
    if (!String(c.body.name ?? '').trim()) return invalid('name', '請輸入食材名稱')
    const i: Ing = { id: db.nextId++, storeId: targetStore(c), key: 'custom', name: String(c.body.name).trim(), unit: c.body.unit || 'g', unitCost: 0,
      stock: Number(c.body.stock) || 0, safetyStock: Number(c.body.safetyStock) || 0, maxStockQty: 0, minOrderQty: 0, enforceMinOrderQty: false, version: 1 }
    db.ingredients.push(i)
    return ok(ingredientDto(i, c), 201)
  }],
  ['PUT', /^\/api\/ingredients\/(\d+)$/, 'ingredients.manage', (c, id) => {
    const i = ingredient(id)
    if (!i) return fail(404, '找不到這項食材')
    Object.assign(i, { name: c.body.name ?? i.name, stock: c.body.stock ?? i.stock, safetyStock: Number(c.body.safetyStock), maxStockQty: Number(c.body.maxStockQty) })
    if (c.user.role === 'Owner') Object.assign(i, { unitCost: Number(c.body.unitCost), minOrderQty: Number(c.body.minOrderQty), enforceMinOrderQty: !!c.body.enforceMinOrderQty })
    i.version++
    return ok(ingredientDto(i, c))
  }],
  ['DELETE', /^\/api\/ingredients\/(\d+)$/, 'ingredients.manage', (_c, id) => {
    const used = db.products.some(p => p.recipe.some(r => r.ingredientId === id)) || db.orders.some(o => o.lines.some(l => l.ingredientId === id))
    if (used) return fail(409, '這項食材已用於配方或叫貨單，不能刪除')
    db.ingredients = db.ingredients.filter(i => i.id !== id)
    return ok(null, 204)
  }],

  // 商品與出餐
  ['GET', /^\/api\/products$/, 'products.view', c => ok(db.products.filter(p => storeScope(c).includes(p.storeId)).map(productDto))],
  ['POST', /^\/api\/products$/, 'products.manage', c => {
    if (!String(c.body.name ?? '').trim()) return invalid('name', '請輸入商品名稱')
    const recipe = (c.body.recipe ?? []).filter((r: Body) => r.ingredientId && Number(r.quantity) > 0).map((r: Body) => ({ ingredientId: Number(r.ingredientId), quantity: Number(r.quantity) }))
    if (!recipe.length) return invalid('recipe', '配方至少要有一項食材')
    const p: Prod = { id: db.nextId++, storeId: targetStore(c), name: String(c.body.name).trim(), price: Number(c.body.price) || 0,
      source: c.user.role === 'Owner' ? 'Headquarters' : 'Store', isActive: true, recipe, perDay: 0, version: 1 }
    db.products.push(p)
    return ok(productDto(p), 201)
  }],
  ['PATCH', /^\/api\/products\/(\d+)\/store-settings$/, 'products.manage', (c, id) => {
    const p = db.products.find(x => x.id === id)
    if (!p) return fail(404, '找不到這項商品')
    p.price = Number(c.body.price); p.isActive = !!c.body.isActive; p.version++
    return ok(productDto(p))
  }],
  ['DELETE', /^\/api\/products\/(\d+)$/, 'products.manage', (c, id) => {
    const p = db.products.find(x => x.id === id)
    if (!p) return fail(404, '找不到這項商品')
    if (p.source === 'Headquarters' && c.user.role !== 'Owner') return fail(403, '總部商品只有老闆可以刪除')
    db.products = db.products.filter(x => x.id !== id)
    return ok(null, 204)
  }],
  ['POST', /^\/api\/products\/(\d+)\/serve$/, 'serve', (c, id) => {
    const p = db.products.find(x => x.id === id)
    const quantity = Number(c.body.quantity)
    if (!p) return fail(404, '找不到這項商品')
    if (!(quantity > 0)) return invalid('quantity', '份數必須大於 0')
    // 同一筆出餐扣除所有食材：任一不足就整筆不扣（與後端的交易規則相同）
    const shortages = p.recipe.map(r => ({ r, i: ingredient(r.ingredientId)! })).filter(({ r, i }) => i.stock < r.quantity * quantity)
      .map(({ r, i }) => ({ ingredientId: i.id, name: i.name, required: r.quantity * quantity, available: i.stock }))
    if (shortages.length) return { ok: false, status: 422, data: { title: '庫存不足', shortages } }
    p.recipe.forEach(r => { ingredient(r.ingredientId)!.stock -= r.quantity * quantity })
    const today = taipeiDate()
    if (!db.sales.has(today)) db.sales.set(today, new Map())
    const book = db.sales.get(today)!
    if (!book.has(p.storeId)) book.set(p.storeId, new Map())
    book.get(p.storeId)!.set(p.id, (book.get(p.storeId)!.get(p.id) ?? 0) + quantity)
    return ok({ productId: p.id, quantity })
  }],

  // 叫貨、核准、收貨
  ['GET', /^\/api\/purchase-orders$/, 'purchaseOrders.view', c => {
    const status = c.query.get('status')
    const list = db.orders.filter(o => storeScope(c).includes(o.storeId) && (!status || o.status === status)).sort((a, b) => b.id - a.id)
    return ok(list.slice(0, Number(c.query.get('take') ?? 50)).map(o => poDto(o, c)))
  }],
  ['POST', /^\/api\/purchase-orders$/, 'purchaseOrders.create', c => {
    const lines = (c.body.lines ?? []).filter((l: Body) => Number(l.quantity) > 0)
    if (!lines.length) return invalid('lines', '請至少輸入一項食材的數量')
    const storeId = targetStore(c)
    const o: Po = { id: db.nextId++, storeId, status: 'Pending', note: c.body.note ?? null, created: userStamp(c), approved: null, approvalLevel: 'Manager',
      approvalReason: null, rejectedLines: 0, receivedOn: null, version: 1,
      lines: lines.map((l: Body) => ({ ingredientId: Number(l.ingredientId), orderedQty: Number(l.quantity), receivedQty: 0, unitCost: ingredient(Number(l.ingredientId))?.unitCost ?? 0 })) }
    // 超過核准規則的單金額上限 → 要老闆核准
    const total = o.lines.reduce((s, l) => s + l.orderedQty * l.unitCost, 0)
    const policy = effectivePolicy(storeId)
    if (policy && total > policy.maxOrderAmount) {
      o.approvalLevel = 'Owner'
      o.approvalReason = `單筆金額 $${Math.round(total).toLocaleString('zh-TW')} 超過${policy.name ? `「${policy.name}」` : '平常'}規則的上限 $${policy.maxOrderAmount.toLocaleString('zh-TW')}`
    }
    db.orders.push(o)
    return ok(poDto(o, c), 201)
  }],
  ['POST', /^\/api\/purchase-orders\/(\d+)\/(approve|cancel|close)$/, null, (c, id) => {
    const o = db.orders.find(x => x.id === id)
    if (!o) return fail(404, '找不到這張叫貨單')
    const action = /\/(approve|cancel|close)$/.exec(currentPath)![1]
    if (action === 'approve') {
      if (o.status !== 'Pending') return fail(409, '這張單已經不是待核准狀態')
      if (!c.perms.includes('purchaseOrders.approve') || (o.approvalLevel === 'Owner' && !c.perms.includes('purchaseOrders.approveOwnerLevel')))
        return fail(403, '這張單超出核准規則，需要老闆核准')
      o.status = 'Approved'; o.approved = userStamp(c)
    } else if (action === 'cancel') {
      if (!c.perms.includes('purchaseOrders.cancel')) return fail(403, '沒有取消叫貨單的權限')
      if (!['Pending', 'Approved'].includes(o.status)) return fail(409, '已經到貨的單不能取消')
      o.status = 'Cancelled'
    } else {
      if (o.status !== 'PartiallyReceived') return fail(409, '只有部分到貨的單可以短收結案')
      if (!String(c.body.reason ?? '').trim()) return invalid('reason', '請填寫結案原因')
      o.status = 'Closed'
    }
    o.version++
    return ok(poDto(o, c))
  }],
  ['POST', /^\/api\/purchase-orders\/(\d+)\/receipts$/, 'receipts.create', (c, id) => {
    const o = db.orders.find(x => x.id === id)
    if (!o) return fail(404, '找不到這張叫貨單')
    if (!['Approved', 'PartiallyReceived'].includes(o.status)) return fail(409, '這張單還沒核准或已經結案')
    for (const l of c.body.lines ?? []) {
      if (Number(l.rejectedQty) > 0 && !String(l.rejectReason ?? '').trim()) return invalid('rejectReason', '拒收要寫原因')
      const line = o.lines.find(x => x.ingredientId === Number(l.ingredientId))
      if (!line) continue
      line.receivedQty += Number(l.acceptedQty) || 0
      ingredient(line.ingredientId)!.stock += Number(l.acceptedQty) || 0
      if (Number(l.rejectedQty) > 0) o.rejectedLines++
    }
    o.status = o.lines.every(l => l.receivedQty >= l.orderedQty) ? 'Received' : 'PartiallyReceived'
    o.receivedOn = taipeiDate(); o.version++
    return ok(poDto(o, c), 201)
  }],

  // 損耗
  ['GET', /^\/api\/waste$/, 'waste.log', c => {
    const from = c.query.get('from') ?? taipeiDate(), to = c.query.get('to') ?? taipeiDate()
    const items = db.waste.filter(w => storeScope(c).includes(w.storeId) && w.date >= from && w.date <= to).sort((a, b) => b.id - a.id).map(w => {
      const i = ingredient(w.ingredientId)!
      return { id: w.id, ingredientName: i.name, unit: i.unit, quantity: w.quantity, reasonText: reasonText(w.reason), note: w.note,
        cost: canSeeCost(c) ? round(w.quantity * i.unitCost) : null, createdAt: w.createdAt }
    })
    return ok({ items })
  }],
  ['POST', /^\/api\/waste$/, 'waste.log', c => {
    // 同一個請求編號只扣一次（與後端的冪等設計相同）
    if (processedRequests.has(c.body.requestId)) return ok(null, 201)
    for (const l of c.body.lines ?? []) {
      const i = ingredient(Number(l.ingredientId))
      if (!i) return invalid('ingredientId', '請選擇食材')
      if (!(Number(l.quantity) > 0)) return invalid('quantity', '數量必須大於 0')
      i.stock = round(i.stock - Number(l.quantity))
      db.waste.push({ id: db.nextId++, storeId: i.storeId, ingredientId: i.id, quantity: Number(l.quantity), reason: l.reason, note: l.note ?? null, date: taipeiDate(), createdAt: nowIso() })
    }
    processedRequests.add(c.body.requestId)
    return ok(null, 201)
  }],

  // 盤點
  ['GET', /^\/api\/inventory-counts$/, null, c => ok(db.counts.filter(x => storeScope(c).includes(x.storeId)).sort((a, b) => b.id - a.id)
    .slice(0, Number(c.query.get('take') ?? 20)).map(x => ({ id: x.id, storeId: x.storeId, scope: x.scope, status: x.status, started: x.started, confirmedAt: x.confirmedAt })))],
  ['GET', /^\/api\/inventory-counts\/(\d+)$/, null, (c, id) => { const d = countDetail(id, c); return d ? ok(d) : fail(404, '找不到這張盤點單') }],
  ['POST', /^\/api\/inventory-counts$/, 'inventoryCounts.manage', c => {
    const storeId = targetStore(c)
    if (db.counts.some(x => x.storeId === storeId && (x.status === 'InProgress' || x.status === 'Submitted'))) return fail(409, '這家門市已經有進行中的盤點')
    const ids: number[] = c.body.ingredientIds?.length ? c.body.ingredientIds : db.ingredients.filter(i => i.storeId === storeId).map(i => i.id)
    const x = { id: db.nextId++, storeId, scope: (c.body.ingredientIds?.length ? 'Partial' : 'Full') as 'Partial' | 'Full', status: 'InProgress' as const,
      started: userStamp(c), confirmedAt: null, version: 1, lines: ids.map(ingredientId => ({ ingredientId, countedQty: null, countedBy: null, countedAt: null })) }
    db.counts.push(x)
    return ok(countDetail(x.id, c), 201)
  }],
  ['PUT', /^\/api\/inventory-counts\/(\d+)\/lines$/, 'inventoryCounts.count', (c, id) => {
    const x = db.counts.find(k => k.id === id)
    if (!x || x.status !== 'InProgress') return fail(409, '這張盤點單已經送出，不能再修改')
    for (const l of c.body.lines ?? []) {
      const line = x.lines.find(k => k.ingredientId === Number(l.ingredientId))
      if (line) Object.assign(line, { countedQty: Number(l.countedQty), countedBy: c.user.username, countedAt: nowIso() })
    }
    x.version++
    return ok(countDetail(id, c))
  }],
  ['POST', /^\/api\/inventory-counts\/(\d+)\/(submit|confirm|return|cancel)$/, null, (c, id) => {
    const x = db.counts.find(k => k.id === id)
    if (!x) return fail(404, '找不到這張盤點單')
    const action = /\/(submit|confirm|return|cancel)$/.exec(currentPath)![1]
    if (action === 'submit') {
      if (x.status !== 'InProgress') return fail(409, '這張盤點單已經送出')
      const missing = x.lines.filter(l => l.countedQty == null).length
      if (missing) return fail(400, `還有 ${missing} 項沒有輸入數量`)
      x.status = 'Submitted'
    } else {
      if (!c.perms.includes('inventoryCounts.confirm')) return fail(403, '沒有確認盤點的權限')
      if (action === 'confirm') {
        if (x.status !== 'Submitted') return fail(409, '盤點送出後才能確認')
        x.lines.forEach(l => { ingredient(l.ingredientId)!.stock = l.countedQty ?? ingredient(l.ingredientId)!.stock })
        x.status = 'Completed'; x.confirmedAt = nowIso()
      } else if (action === 'return') x.status = 'InProgress'
      else x.status = 'Cancelled'
    }
    x.version++
    return ok(countDetail(id, c))
  }],

  // 報表
  ['GET', /^\/api\/reports\/daily-summary$/, 'reports.operations', c =>
    ok(dailySummary(c.query.get('from')!, c.query.get('to')!, storeScope(c, Number(c.query.get('storeId')) || null)))],
  ['GET', /^\/api\/reports\/product-sales$/, 'reports.operations', c => {
    const from = c.query.get('from')!, to = c.query.get('to')!, stores = storeScope(c)
    // 老闆看全部門市：同名商品合併成一列
    const rows = new Map<string, { productId: number; name: string; servings: number; sales: number; cost: number }>()
    for (const d of eachDay(from, to)) for (const s of stores) db.sales.get(d)?.get(s)?.forEach((n, pid) => {
      const p = db.products.find(x => x.id === pid)
      if (!p) return
      const r = rows.get(p.name) ?? { productId: p.id, name: p.name, servings: 0, sales: 0, cost: 0 }
      r.servings += n; r.sales += n * p.price; r.cost += n * recipeCost(p)
      rows.set(p.name, r)
    })
    const total = [...rows.values()].reduce((s, r) => s + r.sales, 0)
    return ok([...rows.values()].map(r => ({ productId: r.productId, name: r.name, servings: r.servings, sales: round(r.sales),
      foodCostPercent: pct(r.cost, r.sales), grossProfit: round(r.sales - r.cost), salesSharePercent: pct(r.sales, total) })))
  }],
  ['GET', /^\/api\/reports\/waste$/, 'reports.operations', c => ok(wasteReport(c.query.get('from')!, c.query.get('to')!, storeScope(c)))],
  ['GET', /^\/api\/reports\/store-comparison$/, 'reports.chain', c => {
    const from = c.query.get('from')!, to = c.query.get('to')!
    return ok(STORES.map(s => {
      const sum = dailySummary(from, to, [s.id]).total
      return { storeId: s.id, storeName: s.name, sales: sum.sales, foodCostPercent: sum.foodCostPercent, purchaseAmount: sum.purchaseAmount,
        inventoryValue: round(db.ingredients.filter(i => i.storeId === s.id).reduce((a, i) => a + i.stock * i.unitCost, 0)),
        rejectedReceiptLines: db.orders.filter(o => o.storeId === s.id && o.receivedOn && o.receivedOn >= from && o.receivedOn <= to).reduce((a, o) => a + o.rejectedLines, 0) }
    }))
  }],
  ['GET', /^\/api\/reports\/low-stock$/, 'reports.lowStock', c => ok(db.ingredients.filter(i => storeScope(c).includes(i.storeId))
    .map(i => ingredientDto(i, c)).filter(i => i.belowSafetyStock || i.stockHiddenForCount)
    .map(i => ({ ingredientId: i.id, name: i.name, unit: i.unit, stock: i.stock, safetyStock: i.stockLevel.safetyStock, stockHiddenForCount: i.stockHiddenForCount })))],
  ['GET', /^\/api\/reports\/food-variance$/, 'reports.operations', c =>
    ok(foodVariance(storeScope(c, Number(c.query.get('storeId')) || 1)[0]!, c.query.get('from')!, c.query.get('to')!))],
  ['GET', /^\/api\/reports\/profit-and-loss$/, 'reports.operations', c => {
    const period = monthOf(c.query.get('periodStart') ?? taipeiDate())
    const storeId = Number(c.query.get('storeId')) || c.user.storeId
    if (!storeId && c.user.role !== 'Owner') return fail(403, '公司合計只有老闆看得到')
    return ok(storeId ? storePnl(storeId, period) : companyPnl(period))
  }],
  ['POST', /^\/api\/period-closings$/, 'reports.operations', c => {
    const storeId = targetStore(c), start = monthOf(c.body.periodStart).start
    if (db.closings.has(`${storeId}|${start}`)) return fail(409, '這一期已經結算')
    db.closings.set(`${storeId}|${start}`, userStamp(c))
    return ok(null, 201)
  }],

  // 費用（損益表）
  ['GET', /^\/api\/expenses$/, 'costs.view', c => {
    const period = monthOf(c.query.get('periodStart') ?? taipeiDate())
    const storeId = Number(c.query.get('storeId')) || null
    const key = `${storeId ?? 'hq'}|${period.start}`
    const exp = db.expenses.get(key) ?? {}
    const cats = storeId ? Object.keys(CATEGORY_TEXT).filter(k => k !== 'HeadquartersOverhead') : ['HeadquartersOverhead']
    return ok({ storeId, periodStart: period.start, periodName: period.name, closed: db.closings.has(`${storeId ?? 1}|${period.start}`),
      items: cats.map(k => ({ category: k, name: CATEGORY_TEXT[k]!, group: group(k), amount: exp[k] ?? 0 })) })
  }],
  ['PUT', /^\/api\/expenses$/, 'costs.view', c => {
    const period = monthOf(c.body.periodStart)
    const storeId = c.body.storeId ? Number(c.body.storeId) : null
    if (db.closings.has(`${storeId ?? 1}|${period.start}`)) return fail(409, '這一期已經結算，費用不能再修改')
    const items: Record<string, number> = {}
    for (const i of c.body.items ?? []) items[i.category] = Number(i.amount) || 0
    db.expenses.set(`${storeId ?? 'hq'}|${period.start}`, items)
    return ok(null)
  }],

  // 核准規則
  ['GET', /^\/api\/approval-policies$/, 'approvalPolicies.view', c => ok(db.policies.filter(p => !p.deleted && storeScope(c).includes(p.storeId)).map(policyDto))],
  ['POST', /^\/api\/approval-policies$/, 'approvalPolicies.manage', c => {
    if (!(Number(c.body.maxOrderAmount) > 0)) return invalid('maxOrderAmount', '請輸入單筆金額上限')
    for (const storeId of c.body.storeIds ?? []) db.policies.push({ id: db.nextId++, storeId: Number(storeId), ...policyFields(c.body), deleted: false, version: 1 })
    return ok(null, 201)
  }],
  ['PUT', /^\/api\/approval-policies\/(\d+)$/, 'approvalPolicies.manage', (c, id) => {
    const p = db.policies.find(x => x.id === id)
    if (!p) return fail(404, '找不到這條規則')
    Object.assign(p, policyFields(c.body)); p.version++
    return ok(policyDto(p))
  }],
  ['DELETE', /^\/api\/approval-policies\/(\d+)$/, 'approvalPolicies.manage', (_c, id) => {
    const p = db.policies.find(x => x.id === id)
    if (p) p.deleted = true
    return ok(null, 204)
  }],

  // 庫存活動
  ['GET', /^\/api\/stock-level-campaigns$/, 'stockLevels.manage', c => ok(db.campaigns.filter(x => storeScope(c, Number(c.query.get('storeId')) || null).includes(x.storeId))
    .map(x => ({ id: x.id, storeId: x.storeId, name: x.name, startDate: x.startDate, endDate: x.endDate, rowVersion: rv(x.version),
      items: x.items.map(i => ({ ...i, ingredientName: ingredient(i.ingredientId)?.name ?? '' })) })))],
  ['POST', /^\/api\/stock-level-campaigns$/, 'stockLevels.manage', c => {
    if (!String(c.body.name ?? '').trim()) return invalid('name', '請輸入活動名稱')
    if (!c.body.endDate || c.body.endDate < c.body.startDate) return invalid('endDate', '結束日要在開始日之後')
    db.campaigns.push({ id: db.nextId++, storeId: targetStore(c), name: String(c.body.name).trim(), startDate: c.body.startDate, endDate: c.body.endDate, version: 1,
      items: (c.body.items ?? []).map((i: Body) => ({ ingredientId: Number(i.ingredientId), safetyStock: Number(i.safetyStock), maxStockQty: Number(i.maxStockQty) })) })
    return ok(null, 201)
  }],
  ['DELETE', /^\/api\/stock-level-campaigns\/(\d+)$/, 'stockLevels.manage', (_c, id) => { db.campaigns = db.campaigns.filter(x => x.id !== id); return ok(null, 204) }],
]

const processedRequests = new Set<string>()
let currentPath = ''

function pick(body: Body, keys: string[]) { return Object.fromEntries(keys.filter(k => k in body).map(k => [k, body[k]])) }
function policyFields(b: Body) {
  return { name: b.name ?? null, maxOrderAmount: Number(b.maxOrderAmount), maxWeeklyAmount: b.maxWeeklyAmount == null ? null : Number(b.maxWeeklyAmount),
    tolerance: Number(b.overReceiptTolerancePercent) || 0, startDate: b.startDate ?? null, endDate: b.endDate ?? null }
}
function policyDto(p: DemoDb['policies'][number]) {
  return { id: p.id, storeId: p.storeId, name: p.name, maxOrderAmount: p.maxOrderAmount, maxWeeklyAmount: p.maxWeeklyAmount,
    overReceiptTolerancePercent: p.tolerance, startDate: p.startDate, endDate: p.endDate, rowVersion: rv(p.version) }
}

// ---------- 入口：api/client.ts 在示範模式下呼叫 ----------

const TOKEN_PREFIX = 'demo-token:'

/** 處理一次 API 呼叫；稍微延遲，讓「載入中」的狀態看得到，和連真正的伺服器時感覺一致 */
export async function demoApi(method: string, path: string, body: unknown, headers: Record<string, string>): Promise<ApiResult<any>> {
  await new Promise(r => setTimeout(r, 120))
  const [pathname, search = ''] = path.split('?') as [string, string?]
  const b = (body ?? {}) as Body

  if (method === 'POST' && pathname === '/api/auth/login') {
    // 示範模式只接受三個示範帳號（不檢查密碼：登入頁用一鍵登入，不需要輸入密碼）
    const user = DEMO_USERS.find(u => u.username === String(b.username ?? '').trim())
    if (!user) return fail(401, '帳號或密碼錯誤')
    return ok({ accessToken: TOKEN_PREFIX + user.username, expiresAt: new Date(Date.now() + 8 * 3600_000).toISOString(),
      username: user.username, role: user.role, storeId: user.storeId, permissions: permissionsFor(user) })
  }

  const token = (headers.Authorization ?? '').replace(/^Bearer /, '')
  const user = DEMO_USERS.find(u => TOKEN_PREFIX + u.username === token)
  if (!user) return fail(401, '請先登入')
  const ctx: Ctx = { user, perms: permissionsFor(user), body: b, query: new URLSearchParams(search), headers }

  for (const [m, pattern, permission, handler] of routes) {
    const match = m === method ? pattern.exec(pathname) : null
    if (!match) continue
    if (permission && !ctx.perms.includes(permission)) return fail(403, '沒有這項操作的權限')
    currentPath = pathname
    return handler(ctx, Number(match[1] ?? 0))
  }
  return fail(404, `示範模式沒有提供這支 API：${method} ${pathname}`)
}

