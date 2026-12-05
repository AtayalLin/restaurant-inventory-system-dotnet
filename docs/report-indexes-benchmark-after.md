# 加索引後：報表查詢的邏輯讀取與執行計畫

> **量測日期**：2026-12-04
> **環境**：SQL Server 2022 Developer Edition（16.0.4305.5，Docker on Windows 11，20 核心、32 GB 記憶體）
> **資料**：`01-seed.sql` 產生的中型連鎖一年資料（20 家門市、出餐紀錄 1,095,000 筆、庫存異動 3,358,000 筆）
> **查詢範圍**：Bench-005 門市（或全部門市）2026 年 6 月
> **產生方式**：`python -X utf8 benchmarks/report-indexes/run.py`（執行兩次、取第二次）的原始輸出，未經修改
> **資料庫狀態**：套用到遷移 `AddReportIndexes`（PR 2-7）

| 查詢 | 邏輯讀取 | CPU (ms) | 執行計畫（存取資料表的方式） |
|---|---:|---:|---|
| Q1 每日營運快報：出餐（指定門市） | 40 | 7 | ServeRecords：Index Seek（IX_ServeRecords_StoreId_CreatedAt） |
| Q2 每日營運快報：出餐（Dapper 版本，指定門市） | 40 | 4 | ServeRecords：Index Seek（IX_ServeRecords_StoreId_CreatedAt） |
| Q3 每日營運快報：出餐（全部門市） | 724 | 56 | ServeRecords：Index Seek（IX_ServeRecords_CreatedAt） |
| Q4 每日營運快報：進貨（指定門市） | 469 | 20 | GoodsReceiptLines：Index Scan（IX_GoodsReceiptLines_GoodsReceiptId）<br>GoodsReceipts：Index Seek（IX_GoodsReceipts_StoreId_ReceivedAt）<br>PurchaseOrderLines：Index Scan（IX_PurchaseOrderLines_PurchaseOrderId_IngredientId） |
| Q5 商品銷售排行（指定門市） | 40 | 5 | Products：Clustered Index Scan（PK_Products）<br>ServeRecords：Index Seek（IX_ServeRecords_StoreId_CreatedAt） |
| Q6 食材消耗（指定門市） | 666 | 12 | Ingredients：Clustered Index Scan（PK_Ingredients）<br>StockLogs：Index Seek（IX_StockLogs_IngredientId_CreatedAt） |
| Q7 門市比較：出餐（全部門市） | 589 | 48 | ServeRecords：Index Seek（IX_ServeRecords_CreatedAt） |
| Q8 刪除食材前的檢查（有沒有出餐或進貨紀錄） | 4 | 0 | StockLogs：Index Seek（IX_StockLogs_IngredientId_CreatedAt） |
| Q9 商品銷售排行（全部門市） | 598 | 40 | Products：Clustered Index Scan（PK_Products）<br>ServeRecords：Index Seek（IX_ServeRecords_CreatedAt） |
| Q10 食材消耗（全部門市） | 12,515 | 238 | Ingredients：Clustered Index Scan（PK_Ingredients）<br>StockLogs：Index Seek（IX_StockLogs_IngredientId_CreatedAt） |
