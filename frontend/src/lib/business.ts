// ==========================================================================
// 依業態、規模的客製化設定檔：新增一種業態時，在 BUSINESS 加一組、在 app.css 加一個主色
// ==========================================================================
import type { BusinessType, RestaurantScale, Role } from '@/api/types'

export type ServeMode = 'tiles' | 'tray' | 'list' | 'batch'

export interface BusinessProfile {
  label: string; unit: string; serveTitle: string; serveMode: ServeMode; quick: number[]
  focus: 'speed' | 'cost' | 'waste'; hint: string; costTarget: string
}

/**
 * - 速食：大按鈕＋快捷份數（1/2/5/10），尖峰時一按就出
 * - 飲料：點杯子累加到「出杯盤」，一次送出（出杯頻率高、一單多杯）
 * - 正餐：依商品清單輸入份數，強調食材成本率與主要成本
 * - 吃到飽：以「備餐批次」為單位，首頁強調損耗（吃到飽的損耗最高）
 */
export const BUSINESS: Record<BusinessType, BusinessProfile> = {
  QuickService: { label: '速食', unit: '份', serveTitle: '快速出餐', serveMode: 'tiles', quick: [1, 2, 5, 10], focus: 'speed',
    hint: '尖峰時段：點商品下方的數字直接出餐', costTarget: '食材 29%、人事 27%｜大按鈕快速出餐' },
  Beverage: { label: '飲料', unit: '杯', serveTitle: '出杯', serveMode: 'tray', quick: [], focus: 'speed',
    hint: '點飲品累加到出杯盤，確認後一次送出', costTarget: '食材 22%、人事 27%｜出杯盤一次送出' },
  FullService: { label: '正餐', unit: '份', serveTitle: '出餐', serveMode: 'list', quick: [], focus: 'cost',
    hint: '輸入份數後出餐；每道菜依配方扣食材', costTarget: '食材 30%、人事 30%｜依份數出餐' },
  Buffet: { label: '吃到飽', unit: '批', serveTitle: '備餐補台', serveMode: 'batch', quick: [1, 2, 3], focus: 'waste',
    hint: '每次補台記一批；收台時的剩餘請登記損耗（備料過量）', costTarget: '食材 38%、人事 22%｜備餐批次、盯損耗' },
}

export const SCALE: Record<RestaurantScale, { label: string; pnlLabel: string; description: string }> = {
  SingleStore: { label: '單店', pnlLabel: '食材毛利與主要成本', description: '老闆直接叫貨；損益到主要成本；不設盤點門檻' },
  MultiStore: { label: '中型連鎖', pnlLabel: '門市營業利益', description: '數家門市；差異超過 2% 提醒；損益到門市淨利' },
  Chain: { label: '大型連鎖', pnlLabel: '四牆利潤（總部費用另計）', description: '總部只定規則與核准；盤點與確認分開、差異 2% 要老闆；四牆利潤' },
}

export const ROLE_TEXT: Record<Role, string> = { Owner: '老闆', Manager: '店長', Staff: '店員' }

export const PO_STATUS: Record<string, [string, string]> = {
  Pending: ['待核准', 'warn'], Approved: ['已核准', 'accent'], PartiallyReceived: ['部分到貨', 'accent'],
  Received: ['已到齊', 'ok'], Closed: ['短收結案', ''], Cancelled: ['已取消', ''],
}
export const COUNT_STATUS: Record<string, [string, string]> = {
  InProgress: ['盤點中', 'accent'], Submitted: ['待確認', 'warn'], Completed: ['已完成', 'ok'], Cancelled: ['已取消', ''],
}

export const WASTE_REASONS: [string, string][] = [
  ['Expired', '過期腐壞'], ['Dropped', '掉落污染'], ['PrepError', '做錯重做'], ['OverPrep', '備料過量'],
  ['StaffMeal', '員工餐'], ['Comp', '招待'], ['Donation', '捐贈'],
]
