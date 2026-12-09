// 格式化與小工具（金額、數量、百分比、台灣日期、UUID）

const money = new Intl.NumberFormat('zh-TW', { maximumFractionDigits: 0 })
const qty = new Intl.NumberFormat('zh-TW', { maximumFractionDigits: 2 })

export const fmtMoney = (v: number | null | undefined) => v == null ? '—' : `${v < 0 ? '-' : ''}$${money.format(Math.abs(v))}`
export const fmtQty = (v: number | null | undefined) => v == null ? '—' : qty.format(v)
export const fmtPct = (v: number | null | undefined) => v == null ? '—' : `${Number(v).toFixed(1)}%`
export const fmtTime = (s: string | null | undefined) =>
  s ? new Date(s).toLocaleString('zh-TW', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }) : '—'

/** 台灣日期（YYYY-MM-DD），可以往前後推幾天 */
export function taipeiDate(offsetDays = 0): string {
  return new Date(Date.now() + 8 * 3600_000 + offsetDays * 86_400_000).toISOString().slice(0, 10)
}

/** UUID v4（損耗的請求編號）：crypto.randomUUID 只能在 HTTPS 使用，用 getRandomValues 自己組 */
export function uuid(): string {
  const b = crypto.getRandomValues(new Uint8Array(16))
  b[6] = (b[6]! & 0x0f) | 0x40
  b[8] = (b[8]! & 0x3f) | 0x80
  const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('')
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`
}
