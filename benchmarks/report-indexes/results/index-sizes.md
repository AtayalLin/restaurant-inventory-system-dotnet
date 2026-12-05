# 索引大小：加索引前後

> **量測日期**：2026-12-04
> **環境**：SQL Server 2022 Developer Edition（16.0.4305.5，Docker on Windows 11，20 核心、32 GB 記憶體）
> **資料**：`01-seed.sql` 產生的中型連鎖一年資料（20 家門市、出餐紀錄 1,095,000 筆、庫存異動 3,358,000 筆）
> **查詢範圍**：Bench-005 門市（或全部門市）2026 年 6 月
> **產生方式**：`python -X utf8 benchmarks/report-indexes/run.py`（執行兩次、取第二次）的原始輸出，未經修改

各索引占用的空間（MB）。

| 資料表 | 索引 | 加索引前 | 加索引後 |
|---|---|---:|---:|
| GoodsReceiptLines | IX_GoodsReceiptLines_GoodsReceiptId | 1 | 2 |
| GoodsReceiptLines | IX_GoodsReceiptLines_IngredientId | 1 | 1 |
| GoodsReceiptLines | PK_GoodsReceiptLines | 3 | 3 |
| GoodsReceipts | IX_GoodsReceipts_PurchaseOrderId_ReceivedAt | 0 | 0 |
| GoodsReceipts | IX_GoodsReceipts_ReceivedByUserId | 0 | 0 |
| GoodsReceipts | IX_GoodsReceipts_StoreId | 0 | — |
| GoodsReceipts | IX_GoodsReceipts_StoreId_ReceivedAt | — | 0 |
| GoodsReceipts | PK_GoodsReceipts | 1 | 1 |
| PurchaseOrderLines | IX_PurchaseOrderLines_IngredientId | 1 | 1 |
| PurchaseOrderLines | IX_PurchaseOrderLines_PurchaseOrderId_IngredientId | 2 | 2 |
| PurchaseOrderLines | PK_PurchaseOrderLines | 4 | 4 |
| ServeRecords | IX_ServeRecords_CreatedAt | — | 60 |
| ServeRecords | IX_ServeRecords_ProductId | 34 | 32 |
| ServeRecords | IX_ServeRecords_StoreId | 33 | — |
| ServeRecords | IX_ServeRecords_StoreId_CreatedAt | — | 58 |
| ServeRecords | PK_ServeRecords | 83 | 80 |
| StockLogs | IX_StockLogs_GoodsReceiptId | 103 | 99 |
| StockLogs | IX_StockLogs_IngredientId_CreatedAt | — | 189 |
| StockLogs | PK_StockLogs | 360 | 345 |
| **合計** | | **626** | **877** |
