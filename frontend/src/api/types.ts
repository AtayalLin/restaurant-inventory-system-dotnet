// ==========================================================================
// API 回應的型別（對應後端的 DTO，欄位名稱是 camelCase）
// 只列出前端用到的欄位；後端多回的欄位不影響
// ==========================================================================

export type Role = 'Owner' | 'Manager' | 'Staff'
export type BusinessType = 'QuickService' | 'Beverage' | 'FullService' | 'Buffet'
export type RestaurantScale = 'SingleStore' | 'MultiStore' | 'Chain'

export interface UserStamp { userId: number; username: string; at: string }

export interface LoginResponse { accessToken: string; expiresAt: string; username: string; role: Role; storeId: number | null; permissions: string[] }
export interface CurrentUser { id: number; username: string; role: Role; storeId: number | null; permissions: string[] }

export interface Settings {
  scale: RestaurantScale; businessType: BusinessType; ownerCanCreatePurchaseOrders: boolean
  reportingPeriod: string; periodAnchorDate: string | null
  targetFoodCostPercent: number; targetLaborCostPercent: number; targetPrimeCostPercent: number
  requireSeparateCountConfirmer: boolean; countVarianceApprovalPercent: number
  foodVarianceAlertPercent: number; requireFullCountToClose: boolean
  customizations: string[]
}

export interface ReportingPeriod { name: string; start: string; end: string }

export interface Ingredient {
  id: number; storeId: number; name: string; unit: string
  stock: number | null; safetyStock: number; maxStockQty: number; minOrderQty: number; enforceMinOrderQty: boolean
  unitCost: number | null
  stockLevel: { safetyStock: number; maxStockQty: number; campaignId: number | null; campaignName: string | null }
  pendingQty: number; inTransitQty: number; suggestedOrderQty: number | null
  belowSafetyStock: boolean; stockHiddenForCount: boolean; rowVersion: string
}

export interface RecipeItem { ingredientId: number; ingredientName: string; unit: string; quantity: number }
export interface Product { id: number; storeId: number; name: string; price: number; source: string; isActive: boolean; recipe: RecipeItem[]; rowVersion: string }

export interface PurchaseOrderLine { ingredientId: number; ingredientName: string; unit: string; orderedQty: number; receivedQty: number; unitCost: number | null; amount: number | null }
export interface PurchaseOrder {
  id: number; storeId: number; status: string; note: string | null
  created: UserStamp; approved: UserStamp | null
  approvalLevel: 'Manager' | 'Owner'; approvalReason: string | null
  lines: PurchaseOrderLine[]; totalAmount: number | null; warnings: string[]; rowVersion: string
}

export interface DailySummaryDay { date: string; servings: number; sales: number; foodCost: number; foodCostPercent: number | null; purchaseAmount: number; salesChangePercent: number | null }
export interface DailySummary { days: DailySummaryDay[]; total: { servings: number; sales: number; foodCost: number; foodCostPercent: number | null; purchaseAmount: number } }
export interface ProductSalesRow { productId: number; name: string; servings: number; sales: number; foodCostPercent: number | null; grossProfit: number; salesSharePercent: number | null }
export interface StoreComparisonRow { storeId: number; storeName: string; sales: number; foodCostPercent: number | null; purchaseAmount: number; inventoryValue: number; rejectedReceiptLines: number }
export interface LowStockRow { ingredientId: number; name: string; unit: string; stock: number | null; safetyStock: number; stockHiddenForCount: boolean }

export interface WasteEntry { id: number; ingredientName: string; unit: string; quantity: number; reasonText: string; note: string | null; cost: number | null; createdAt: string }
export interface WasteReport {
  totalCost: number; sales: number; wastePercentOfSales: number | null
  byReason: { reason: string; reasonText: string; cost: number }[]
  byIngredient: { ingredientId: number; name: string; unit: string; quantity: number; cost: number }[]
}

export interface CountLine { ingredientId: number; name: string; unit: string; countedQty: number | null; countedBy: string | null; countedAt: string | null; systemQty: number | null; varianceQty: number | null; varianceValue: number | null }
export interface InventoryCount {
  id: number; storeId: number; scope: 'Full' | 'Partial'; status: 'InProgress' | 'Submitted' | 'Completed' | 'Cancelled'
  lineCount: number; countedLineCount: number; lines: CountLine[]
  systemValue: number | null; varianceValue: number | null; variancePercent: number | null; requiresOwnerApproval: boolean | null
  rowVersion: string
}
export interface InventoryCountSummary { id: number; storeId: number; scope: string; status: InventoryCount['status']; started: UserStamp; confirmedAt: string | null }

export interface FoodVarianceRow { ingredientId: number; name: string; openingQty: number; purchasedQty: number; closingQty: number; theoreticalQty: number; wasteQty: number; unexplainedQty: number; actualCost: number }
export interface FoodVariance {
  storeId: number; sales: number; theoreticalCost: number; wasteCost: number; unexplainedCost: number; actualCost: number
  theoreticalFoodCostPercent: number | null; actualFoodCostPercent: number | null; variancePercent: number | null
  targetFoodCostPercent: number; varianceAlertPercent: number; varianceAlert: boolean; hasClosingFullCount: boolean
  closed: { id: number; closedBy: UserStamp } | null
  rows: FoodVarianceRow[]
}

export interface ExpenseItem { category: string; name: string; group: string; amount: number }
export interface Expenses { storeId: number | null; periodStart: string; periodName: string; closed: boolean; items: ExpenseItem[] }
export interface PnlLine { key: string; name: string; amount: number; percentOfSales: number | null; targetPercent: number | null; overTarget: boolean; details: ExpenseItem[] | null }
export interface StorePnl { storeId: number; storeName: string; periodName: string; level: string; foodCostClosed: boolean; lines: PnlLine[] }
export interface CompanyPnl { periodName: string; level: string; stores: StorePnl[]; totals: PnlLine[]; headquartersOverhead: number; companyProfit: number; companyProfitPercent: number | null }

export interface ApprovalPolicy { id: number; storeId: number; name: string | null; maxOrderAmount: number; maxWeeklyAmount: number | null; overReceiptTolerancePercent: number; startDate: string | null; endDate: string | null; rowVersion: string }
export interface Campaign { id: number; storeId: number; name: string; startDate: string; endDate: string; items: { ingredientId: number; ingredientName: string; safetyStock: number; maxStockQty: number }[]; rowVersion: string }

export interface Shortage { ingredientId: number; name: string; required: number; available: number | null }
