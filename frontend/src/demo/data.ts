// ==========================================================================
// 線上示範（GitHub Pages）用的假資料：只在 `npm run build:pages` 的版本載入，本機開發與 Docker 不會用到
// 門市、食材、商品、銷售、費用全部是程式產生的「示範用假資料」，不是任何真實餐廳的營運數據。
// 用固定亂數種子產生：每次打開看到的數字都一樣，重新整理頁面就回到初始狀態
// ==========================================================================
import { taipeiDate } from '@/lib/format'

/** 固定種子的亂數（mulberry32）：同一個種子每次產生的序列相同，示範數字才不會每次打開都不一樣 */
export function seeded(seed: number) {
  let a = seed >>> 0
  return () => {
    a = (a + 0x6d2b79f5) >>> 0
    let t = a
    t = Math.imul(t ^ (t >>> 15), t | 1)
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

// ---------- 帳號與門市 ----------

export interface DemoUser { id: number; username: string; role: 'Owner' | 'Manager' | 'Staff'; storeId: number | null; label: string }

/** 一鍵登入的示範身分：與後端種子資料的帳號名稱相同（boss、manager1、staff1） */
export const DEMO_USERS: DemoUser[] = [
  { id: 1, username: 'boss', role: 'Owner', storeId: null, label: '老闆' },
  { id: 2, username: 'manager1', role: 'Manager', storeId: 1, label: '店長' },
  { id: 3, username: 'staff1', role: 'Staff', storeId: 1, label: '店員' },
]

/** 示範門市：名稱標註（示範），截圖時也看得出不是真實門市；factor 是來客量比例 */
export const STORES = [
  { id: 1, name: '高雄總店（示範）', factor: 1 },
  { id: 2, name: '左營店（示範）', factor: 0.78 },
  { id: 3, name: '鳳山店（示範）', factor: 0.62 },
]

// ---------- 食材與配方（每家門市各一份，id = 門市 × 100 + 序號，和後端「門市各自管理庫存」的設計一致） ----------

interface IngredientSeed { key: string; name: string; unit: string; unitCost: number; stock: number; safety: number; max: number; minOrder: number }

// 單價是台灣小吃店常見的批發價量級（每公克／每顆），只為了讓成本率落在合理範圍
const INGREDIENT_SEEDS: IngredientSeed[] = [
  { key: 'cabbage', name: '高麗菜', unit: 'g', unitCost: 0.05, stock: 5200, safety: 1500, max: 9000, minOrder: 3000 },
  { key: 'pork', name: '豬肉片', unit: 'g', unitCost: 0.28, stock: 2600, safety: 1500, max: 6000, minOrder: 2000 },
  { key: 'rice', name: '白飯', unit: 'g', unitCost: 0.035, stock: 14000, safety: 4000, max: 25000, minOrder: 5000 },
  { key: 'egg', name: '雞蛋', unit: '顆', unitCost: 6, stock: 90, safety: 60, max: 240, minOrder: 60 },
  { key: 'leg', name: '雞腿', unit: '隻', unitCost: 38, stock: 18, safety: 20, max: 60, minOrder: 20 },
  { key: 'greens', name: '青江菜', unit: 'g', unitCost: 0.08, stock: 900, safety: 1200, max: 5000, minOrder: 2000 },
  { key: 'onion', name: '洋蔥', unit: 'g', unitCost: 0.04, stock: 3000, safety: 1000, max: 6000, minOrder: 2000 },
  { key: 'soy', name: '醬油', unit: 'ml', unitCost: 0.06, stock: 4000, safety: 1000, max: 6000, minOrder: 2000 },
]

interface ProductSeed { name: string; price: number; perDay: number; recipe: [string, number][]; storeOnly?: number }

// perDay：總店每天大約賣幾份（其他門市乘上 factor）
const PRODUCT_SEEDS: ProductSeed[] = [
  { name: '高麗菜炒肉飯', price: 120, perDay: 38, recipe: [['cabbage', 150], ['pork', 80], ['rice', 250]] },
  { name: '滷雞腿飯', price: 140, perDay: 32, recipe: [['leg', 1], ['rice', 250], ['soy', 20]] },
  { name: '蛋炒飯', price: 85, perDay: 24, recipe: [['egg', 2], ['rice', 300], ['onion', 40]] },
  { name: '燙青菜', price: 45, perDay: 30, recipe: [['greens', 150], ['soy', 10]] },
  { name: '荷包蛋', price: 20, perDay: 26, recipe: [['egg', 1]] },
  // 店限定商品：只有總店有，示範「店長自己管理的商品」
  { name: '洋蔥豬肉丼', price: 130, perDay: 14, recipe: [['pork', 100], ['onion', 80], ['rice', 250]], storeOnly: 1 },
]

export interface Ing {
  id: number; storeId: number; key: string; name: string; unit: string; unitCost: number
  stock: number; safetyStock: number; maxStockQty: number; minOrderQty: number; enforceMinOrderQty: boolean; version: number
}
export interface Prod {
  id: number; storeId: number; name: string; price: number; source: 'Headquarters' | 'Store'; isActive: boolean
  recipe: { ingredientId: number; quantity: number }[]; perDay: number; version: number
}
/** 每天每家門市每項商品賣了幾份（日期 → 門市 → 商品 id → 份數） */
export type SalesBook = Map<string, Map<number, Map<number, number>>>

export interface Stamp { userId: number; username: string; at: string }
export interface PoLine { ingredientId: number; orderedQty: number; receivedQty: number; unitCost: number }
export interface Po {
  id: number; storeId: number; status: string; note: string | null; created: Stamp; approved: Stamp | null
  approvalLevel: 'Manager' | 'Owner'; approvalReason: string | null; lines: PoLine[]; rejectedLines: number; receivedOn: string | null; version: number
}
export interface Waste { id: number; storeId: number; ingredientId: number; quantity: number; reason: string; note: string | null; date: string; createdAt: string }
export interface CountLineState { ingredientId: number; countedQty: number | null; countedBy: string | null; countedAt: string | null }
export interface Count {
  id: number; storeId: number; scope: 'Full' | 'Partial'; status: 'InProgress' | 'Submitted' | 'Completed' | 'Cancelled'
  started: Stamp; confirmedAt: string | null; lines: CountLineState[]; version: number
}
export interface Policy { id: number; storeId: number; name: string | null; maxOrderAmount: number; maxWeeklyAmount: number | null; tolerance: number; startDate: string | null; endDate: string | null; deleted: boolean; version: number }
export interface CampaignState { id: number; storeId: number; name: string; startDate: string; endDate: string; items: { ingredientId: number; safetyStock: number; maxStockQty: number }[]; version: number }

export interface DemoDb {
  settings: {
    scale: 'SingleStore' | 'MultiStore' | 'Chain'; businessType: 'QuickService' | 'Beverage' | 'FullService' | 'Buffet'
    ownerCanCreatePurchaseOrders: boolean; targetFoodCostPercent: number; targetLaborCostPercent: number
    requireSeparateCountConfirmer: boolean; countVarianceApprovalPercent: number; foodVarianceAlertPercent: number; requireFullCountToClose: boolean
  }
  ingredients: Ing[]; products: Prod[]; sales: SalesBook; orders: Po[]; waste: Waste[]; counts: Count[]
  policies: Policy[]; campaigns: CampaignState[]
  /** 費用：`門市 id 或 hq|期間起日` → 科目 → 金額 */
  expenses: Map<string, Record<string, number>>
  /** 已結算的期間：`門市 id|期間起日` */
  closings: Map<string, Stamp>
  nextId: number
}

const iso = (date: string, hour = 10, minute = 0) => `${date}T${String(hour - 8).padStart(2, '0')}:${String(minute).padStart(2, '0')}:00Z`
export const stamp = (username: string, date: string, hour = 10): Stamp =>
  ({ userId: DEMO_USERS.find(u => u.username === username)?.id ?? 2, username, at: iso(date, hour) })

/** 每月費用（總店），其他門市乘上 factor；當月依已過天數比例計，像是月中已輸入的部分費用 */
const MONTHLY_EXPENSES: Record<string, number> = {
  Salaries: 120000, Benefits: 18000, Utilities: 16000, Marketing: 5000, Repairs: 3000, Administrative: 4000,
  OtherControllable: 2000, Rent: 60000, PropertyTaxInsurance: 3000, Depreciation: 8000, Interest: 2000,
}

/** 建立一份全新的示範資料（登入或重新整理時呼叫） */
export function createDemoDb(): DemoDb {
  const rand = seeded(20261222)
  const today = taipeiDate()

  const ingredients: Ing[] = []
  const products: Prod[] = []
  for (const store of STORES) {
    INGREDIENT_SEEDS.forEach((s, i) => {
      // 分店的庫存隨來客量縮小，並加一點差異，三家門市的低庫存項目不會完全一樣
      const jitter = store.id === 1 ? 1 : 0.7 + rand() * 0.8
      ingredients.push({
        id: store.id * 100 + i + 1, storeId: store.id, key: s.key, name: s.name, unit: s.unit, unitCost: s.unitCost,
        stock: Math.round(s.stock * store.factor * jitter), safetyStock: Math.round(s.safety * store.factor), maxStockQty: Math.round(s.max * store.factor),
        minOrderQty: s.minOrder, enforceMinOrderQty: false, version: 1,
      })
    })
    PRODUCT_SEEDS.forEach((p, i) => {
      if (p.storeOnly && p.storeOnly !== store.id) return
      products.push({
        id: store.id * 100 + i + 1, storeId: store.id, name: p.name, price: p.price, source: p.storeOnly ? 'Store' : 'Headquarters', isActive: true,
        recipe: p.recipe.map(([key, quantity]) => ({ ingredientId: ingredients.find(x => x.storeId === store.id && x.key === key)!.id, quantity })),
        perDay: p.perDay * store.factor, version: 1,
      })
    })
  }

  // 近 7 個月的每日銷售：週五六多 25%、週一少 10%，加上 ±20% 的隨機波動；今天只算到目前為止（約 6 成）
  const sales: SalesBook = new Map()
  for (let offset = -200; offset <= 0; offset++) {
    const date = taipeiDate(offset)
    const weekday = new Date(`${date}T00:00:00Z`).getUTCDay()
    const dayFactor = (weekday === 5 || weekday === 6 ? 1.25 : weekday === 1 ? 0.9 : 1) * (offset === 0 ? 0.6 : 1)
    const byStore = new Map<number, Map<number, number>>()
    for (const store of STORES) {
      const byProduct = new Map<number, number>()
      for (const p of products.filter(x => x.storeId === store.id))
        byProduct.set(p.id, Math.max(0, Math.round(p.perDay * dayFactor * (0.8 + rand() * 0.4))))
      byStore.set(store.id, byProduct)
    }
    sales.set(date, byStore)
  }

  const ing = (storeId: number, key: string) => ingredients.find(i => i.storeId === storeId && i.key === key)!
  const line = (storeId: number, key: string, ordered: number, received = 0): PoLine =>
    ({ ingredientId: ing(storeId, key).id, orderedQty: ordered, receivedQty: received, unitCost: ing(storeId, key).unitCost })

  // 叫貨單：涵蓋待核准（店長層級、老闆層級）、已核准待收貨、部分到貨、已到齊各種狀態
  const orders: Po[] = [
    { id: 1013, storeId: 1, status: 'Pending', note: '尾牙包場備料', created: stamp('manager1', today, 9), approved: null, approvalLevel: 'Owner',
      approvalReason: '單筆金額 $9,280 超過「尾牙旺季」規則的上限 $8,000', lines: [line(1, 'pork', 25000), line(1, 'leg', 60)], rejectedLines: 0, receivedOn: null, version: 1 },
    { id: 1012, storeId: 1, status: 'Pending', note: null, created: stamp('manager1', today, 8), approved: null, approvalLevel: 'Manager',
      approvalReason: null, lines: [line(1, 'cabbage', 6000), line(1, 'greens', 3000)], rejectedLines: 0, receivedOn: null, version: 1 },
    { id: 1011, storeId: 1, status: 'Approved', note: null, created: stamp('manager1', taipeiDate(-1), 15), approved: stamp('manager1', taipeiDate(-1), 16),
      approvalLevel: 'Manager', approvalReason: null, lines: [line(1, 'leg', 40), line(1, 'egg', 120)], rejectedLines: 0, receivedOn: null, version: 2 },
    { id: 1010, storeId: 1, status: 'PartiallyReceived', note: '白飯分兩次送', created: stamp('manager1', taipeiDate(-3), 14), approved: stamp('manager1', taipeiDate(-3), 15),
      approvalLevel: 'Manager', approvalReason: null, lines: [line(1, 'rice', 10000, 5000), line(1, 'soy', 2000, 2000)], rejectedLines: 0, receivedOn: taipeiDate(-2), version: 3 },
    { id: 1009, storeId: 1, status: 'Received', note: null, created: stamp('manager1', taipeiDate(-6), 14), approved: stamp('manager1', taipeiDate(-6), 15),
      approvalLevel: 'Manager', approvalReason: null, lines: [line(1, 'cabbage', 6000, 6000), line(1, 'onion', 3000, 3000)], rejectedLines: 1, receivedOn: taipeiDate(-5), version: 3 },
    { id: 1008, storeId: 2, status: 'Pending', note: null, created: stamp('boss', today, 9), approved: null, approvalLevel: 'Manager',
      approvalReason: null, lines: [line(2, 'egg', 120), line(2, 'greens', 2000)], rejectedLines: 0, receivedOn: null, version: 1 },
    { id: 1007, storeId: 2, status: 'Received', note: null, created: stamp('boss', taipeiDate(-4), 11), approved: stamp('boss', taipeiDate(-4), 11),
      approvalLevel: 'Manager', approvalReason: null, lines: [line(2, 'pork', 4000, 4000), line(2, 'rice', 10000, 10000)], rejectedLines: 0, receivedOn: taipeiDate(-3), version: 3 },
    { id: 1006, storeId: 3, status: 'Received', note: null, created: stamp('boss', taipeiDate(-5), 11), approved: stamp('boss', taipeiDate(-5), 11),
      approvalLevel: 'Manager', approvalReason: null, lines: [line(3, 'leg', 30, 30), line(3, 'cabbage', 4000, 4000)], rejectedLines: 2, receivedOn: taipeiDate(-4), version: 3 },
  ]
  // 損耗：每家門市約一半的日子有一筆，原因以過期、備料過量為主
  const waste: Waste[] = []
  const reasons = ['Expired', 'OverPrep', 'Expired', 'Dropped', 'PrepError', 'StaffMeal', 'OverPrep']
  let wasteId = 1
  for (let offset = -200; offset <= 0; offset++) {
    for (const store of STORES) {
      if (rand() > 0.5) continue
      const mine = ingredients.filter(i => i.storeId === store.id)
      const item = mine[Math.floor(rand() * mine.length)]!
      // 每筆損耗的成本大約 100～400 元
      const quantity = Math.max(1, Math.round((100 + rand() * 300) / item.unitCost / (item.unit === 'g' || item.unit === 'ml' ? 10 : 1)) * (item.unit === 'g' || item.unit === 'ml' ? 10 : 1))
      const date = taipeiDate(offset)
      waste.push({ id: wasteId++, storeId: store.id, ingredientId: item.id, quantity, reason: reasons[Math.floor(rand() * reasons.length)]!,
        note: null, date, createdAt: iso(date, 14 + Math.floor(rand() * 6), Math.floor(rand() * 60)) })
    }
  }

  // 盤點：總店有一張進行中的部分盤點（店員可以輸入、店長可以確認），以及上個月底完成的全盤
  const monthStart = `${today.slice(0, 8)}01`
  const lastMonthEnd = new Date(`${monthStart}T00:00:00Z`)
  lastMonthEnd.setUTCDate(0)
  const lastEnd = lastMonthEnd.toISOString().slice(0, 10)
  const counts: Count[] = [
    { id: 32, storeId: 1, scope: 'Partial', status: 'InProgress', started: stamp('manager1', today, 9), confirmedAt: null, version: 1,
      lines: ['cabbage', 'pork', 'egg'].map(k => ({ ingredientId: ing(1, k).id, countedQty: null, countedBy: null, countedAt: null })) },
    { id: 31, storeId: 1, scope: 'Full', status: 'Completed', started: stamp('manager1', lastEnd, 21), confirmedAt: iso(lastEnd, 22), version: 3,
      lines: ingredients.filter(i => i.storeId === 1).map(i => ({ ingredientId: i.id, countedQty: i.stock, countedBy: 'staff1', countedAt: iso(lastEnd, 21, 30) })) },
    { id: 30, storeId: 2, scope: 'Full', status: 'Completed', started: stamp('boss', lastEnd, 21), confirmedAt: iso(lastEnd, 22), version: 3,
      lines: ingredients.filter(i => i.storeId === 2).map(i => ({ ingredientId: i.id, countedQty: i.stock, countedBy: 'boss', countedAt: iso(lastEnd, 21, 30) })) },
  ]

  // 核准規則：各店平常規則 + 總店的活動規則（活動期間優先）
  const policies: Policy[] = [
    ...STORES.map((s, i) => ({ id: i + 1, storeId: s.id, name: null, maxOrderAmount: 5000, maxWeeklyAmount: 20000, tolerance: 5, startDate: null, endDate: null, deleted: false, version: 1 })),
    { id: 4, storeId: 1, name: '尾牙旺季', maxOrderAmount: 8000, maxWeeklyAmount: 30000, tolerance: 5, startDate: taipeiDate(-7), endDate: taipeiDate(40), deleted: false, version: 1 },
  ]
  const campaigns: CampaignState[] = [
    { id: 1, storeId: 1, name: '尾牙旺季備料', startDate: taipeiDate(-7), endDate: taipeiDate(14), version: 1,
      items: [{ ingredientId: ing(1, 'pork').id, safetyStock: 2500, maxStockQty: 9000 }, { ingredientId: ing(1, 'rice').id, safetyStock: 6000, maxStockQty: 30000 }] },
  ]

  // 費用：過去 6 個月整月、當月依已過天數比例
  const expenses = new Map<string, Record<string, number>>()
  for (let m = 0; m <= 6; m++) {
    const d = new Date(`${monthStart}T00:00:00Z`)
    d.setUTCMonth(d.getUTCMonth() - m)
    const start = d.toISOString().slice(0, 10)
    const end = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + 1, 0)).getUTCDate()
    const ratio = m === 0 ? Number(today.slice(8, 10)) / end : 1
    for (const store of STORES) {
      const items: Record<string, number> = {}
      for (const [k, v] of Object.entries(MONTHLY_EXPENSES)) items[k] = Math.round(v * store.factor * ratio / 100) * 100
      expenses.set(`${store.id}|${start}`, items)
    }
    expenses.set(`hq|${start}`, { HeadquartersOverhead: Math.round(30000 * ratio / 100) * 100 })
  }

  // 上個月以前的期間都已結算（當月還沒）
  const closings = new Map<string, Stamp>()
  for (let m = 1; m <= 6; m++) {
    const d = new Date(`${monthStart}T00:00:00Z`)
    d.setUTCMonth(d.getUTCMonth() - m)
    for (const store of STORES) closings.set(`${store.id}|${d.toISOString().slice(0, 10)}`, stamp('boss', lastEnd, 23))
  }

  return {
    settings: { scale: 'MultiStore', businessType: 'FullService', ownerCanCreatePurchaseOrders: true, targetFoodCostPercent: 30, targetLaborCostPercent: 30,
      requireSeparateCountConfirmer: false, countVarianceApprovalPercent: 0, foodVarianceAlertPercent: 2, requireFullCountToClose: false },
    ingredients, products, sales, orders, waste, counts, policies, campaigns, expenses, closings, nextId: 2000,
  }
}
