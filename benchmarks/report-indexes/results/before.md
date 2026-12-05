# 加索引前：報表查詢的邏輯讀取與執行計畫

> **量測日期**：2026-12-04
> **環境**：SQL Server 2022 Developer Edition（16.0.4305.5，Docker on Windows 11，20 核心、32 GB 記憶體）
> **資料**：`01-seed.sql` 產生的中型連鎖一年資料（20 家門市、出餐紀錄 1,095,000 筆、庫存異動 3,358,000 筆）
> **查詢範圍**：Bench-005 門市（或全部門市）2026 年 6 月
> **產生方式**：`python -X utf8 benchmarks/report-indexes/run.py`（執行兩次、取第二次）的原始輸出，未經修改
> **資料庫狀態**：套用到遷移 `AddApprovalSnapshots`（PR 2-7 的索引之前）

| 查詢 | 邏輯讀取 | CPU (ms) | 執行計畫（存取資料表的方式） |
|---|---:|---:|---|
| Q1 每日營運快報：出餐（指定門市） | 9,539 | 206 | ServeRecords：Clustered Index Scan（PK_ServeRecords） |
| Q2 每日營運快報：出餐（Dapper 版本，指定門市） | 9,539 | 206 | ServeRecords：Clustered Index Scan（PK_ServeRecords） |
| Q3 每日營運快報：出餐（全部門市） | 9,539 | 369 | ServeRecords：Clustered Index Scan（PK_ServeRecords） |
| Q4 每日營運快報：進貨（指定門市） | 1,118 | 56 | GoodsReceiptLines：Clustered Index Scan（PK_GoodsReceiptLines）<br>GoodsReceipts：Index Scan（IX_GoodsReceipts_PurchaseOrderId_ReceivedAt）<br>GoodsReceipts：Index Seek（IX_GoodsReceipts_StoreId）<br>PurchaseOrderLines：Clustered Index Scan（PK_PurchaseOrderLines） |
| Q5 商品銷售排行（指定門市） | 9,545 | 211 | Products：Clustered Index Seek（PK_Products）<br>ServeRecords：Clustered Index Scan（PK_ServeRecords） |
| Q6 食材消耗（指定門市） | 41,333 | 621 | Ingredients：Clustered Index Scan（PK_Ingredients）<br>StockLogs：Clustered Index Scan（PK_StockLogs） |
| Q7 門市比較：出餐（全部門市） | 9,539 | 289 | ServeRecords：Clustered Index Scan（PK_ServeRecords） |
| Q8 刪除食材前的檢查（有沒有出餐或進貨紀錄） | 40,645 | 392 | StockLogs：Clustered Index Scan（PK_StockLogs） |
| Q9 商品銷售排行（全部門市） | 9,659 | 246 | Products：Clustered Index Seek（PK_Products）<br>ServeRecords：Clustered Index Scan（PK_ServeRecords） |
| Q10 食材消耗（全部門市） | 41,333 | 707 | Ingredients：Clustered Index Scan（PK_Ingredients）<br>Ingredients：Clustered Index Seek（PK_Ingredients）<br>StockLogs：Clustered Index Scan（PK_StockLogs） |
