// 數據呈現的小工具：重點數字卡片的狀態徽章、損益表轉成組成長條
import type { CompanyPnl } from '@/api/types'

export type Badge = { text: string; tone: 'up' | 'down' | 'flat' | 'alert' | 'good' } | null

/** 和前一天比的變化：例如「▲ 12% 比昨天」；前一天是 0 或沒有資料時不顯示 */
export function changeBadge(current: number | null | undefined, previous: number | null | undefined, unit = '比昨天'): Badge {
  if (current == null || previous == null || previous === 0) return null
  const d = (current - previous) / Math.abs(previous) * 100
  if (Math.abs(d) < 0.5) return { text: `持平 ${unit}`, tone: 'flat' }
  return { text: `${Math.abs(d).toFixed(0)}% ${unit}`, tone: d > 0 ? 'up' : 'down' }
}

/** 「越低越好」的百分比和目標比：超標顯示「超標 +6.9pt」、達標顯示「達標」 */
export function targetBadge(value: number | null | undefined, target: number): Badge {
  if (value == null) return null
  const d = value - target
  return d > 0 ? { text: `超標 +${d.toFixed(1)}pt`, tone: 'alert' } : { text: '達標', tone: 'good' }
}

/**
 * 損益表 → 「每 100 元營業額的去向」：食材、人事、其他費用（含總部費用）、公司利潤
 * 各段加起來＝營業額；公司利潤是負數時組成長條沒有意義，回傳 null
 */
export function salesBreakdown(pnl: CompanyPnl) {
  const get = (k: string) => pnl.totals.find(l => l.key === k)?.amount ?? 0
  const sales = get('sales')
  if (sales <= 0 || pnl.companyProfit < 0) return null
  const food = get('foodCost')
  const labor = get('labor')
  const other = Math.max(sales - food - labor - pnl.companyProfit, 0)
  return [
    { label: '食材成本', value: food, color: 'var(--viz-2)' },
    { label: '人事成本', value: labor, color: 'var(--viz-1)' },
    { label: pnl.headquartersOverhead ? '其他費用（含總部）' : '其他費用', value: other, color: 'var(--viz-4)' },
    { label: '公司利潤', value: pnl.companyProfit, color: 'var(--viz-3)' },
  ]
}
