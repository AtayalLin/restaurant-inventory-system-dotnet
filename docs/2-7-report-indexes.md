# PR 2-7：報表索引與加索引前後的效能比較

> **分支**：`feature/phase2-purchasing`　**設計依據**：[階段 2 設計文件](phase2-purchasing-design.md) 第 7、10、11 節
> **測試**：263 → **264 個**（整合與單元 255 個＋Playwright E2E 9 個），全部通過　**Code Review**：3 輪
> **Review 流程**：依 [核心檢查清單](review-checklist.md) 逐項檢查，結果在下方「核心檢查」一節

---

## 摘要

- 替報表加上 **6 個索引**（4 個新增、2 個在既有索引上加 INCLUDE 欄位），讓報表從「掃描整張表」改成「依索引直接找到需要的範圍」。
- 用一個**中型連鎖一整年**的資料量量測：20 家門市、出餐紀錄 **110 萬筆**、庫存異動 **336 萬筆**。
- 店長最常看的單一門市報表，讀取的資料頁從 **9,539 頁降到 40 頁**（約 1/240），CPU 時間從 206 ms 降到 7 ms。
- 量測的 SQL 是從 SQL Server 的執行計畫快取取出的 **EF Core 實際送出的 SQL**，不是自己另外寫的。
- 代價也量了：寫入出餐紀錄慢約 75%（每筆出餐約多 0.02 ms），新索引約 310 MB（扣掉被取代的索引，淨增加約 250 MB）。原始量測結果：[加索引前](report-indexes-benchmark-before.md)、[加索引後](report-indexes-benchmark-after.md)、[寫入成本](report-indexes-benchmark-writes.md)、[索引大小](report-indexes-benchmark-index-sizes.md)。
- **有一個查詢刻意不完全涵蓋**（老闆看全部門市的食材消耗），理由與數字寫在下方。

---

## 背景：為什麼現在加索引

| 問題 | 說明 |
|---|---|
| 報表依「門市＋時間範圍」篩選，但資料表只有主鍵與外鍵索引 | 查一家店一個月的資料，SQL Server 也要讀完整張出餐紀錄表（110 萬筆） |
| 出餐紀錄與庫存異動只會一直增加 | 資料量越大，報表越慢；連鎖規模下一年就有數百萬筆 |
| 「加了索引應該會比較快」不夠 | 要有加索引前後的**邏輯讀取次數與執行計畫**，也要知道寫入與空間的代價，才能判斷值不值得 |

**規模假設**（中型連鎖，數字寫在 [`01-seed.sql`](../benchmarks/report-indexes/01-seed.sql) 開頭）：

| 項目 | 數量 |
|---|---|
| 門市 | 20 家，每家 100 項食材、30 項商品 |
| 出餐 | 每家每天 150 筆，一整年 → **1,095,000 筆**出餐紀錄 |
| 庫存異動 | 每筆出餐扣 3 項食材，加上進貨 → **3,358,000 筆** |
| 進貨 | 每家每天 2 張單、每張 5 項 → 收貨單 14,600 張、收貨品項 73,000 筆 |

---

## 做了什麼

### 索引設計

| 資料表 | 索引（鍵 → INCLUDE） | 給哪些查詢用 | 備註 |
|---|---|---|---|
| `ServeRecords` | `(StoreId, CreatedAt)` → ProductId, Quantity, UnitPrice, UnitCost | 單一門市的每日快報、商品排行 | 以 StoreId 開頭，取代原本外鍵用的 `IX_ServeRecords_StoreId` |
| `ServeRecords` | `(CreatedAt)` → StoreId, ProductId, Quantity, UnitPrice, UnitCost | 老闆看全部門市的每日快報、門市比較、商品排行 | 只依時間篩選，需要以時間開頭的索引 |
| `StockLogs` | `(IngredientId, CreatedAt)` → Change, Type, UnitCost | 食材消耗報表、刪除食材前的檢查 | 從門市的食材找到各自的異動 |
| `GoodsReceipts` | `(StoreId, ReceivedAt)` → PurchaseOrderId | 每日快報的進貨金額、收貨稽核、門市比較 | 取代原本外鍵用的 `IX_GoodsReceipts_StoreId` |
| `GoodsReceiptLines` | `(GoodsReceiptId)` → IngredientId, AcceptedQty, RejectedQty | 進貨金額、拒收統計 | 既有外鍵索引加上 INCLUDE |
| `PurchaseOrderLines` | `(PurchaseOrderId, IngredientId)` 唯一 → UnitCost | 進貨金額（要用叫貨單價） | 既有唯一索引加上 INCLUDE，約束名稱不變 |

**INCLUDE（涵蓋索引）是什麼**：索引的鍵決定「怎麼找」，INCLUDE 的欄位只是「順便帶著」。報表要用的欄位都在索引裡，SQL Server 找到範圍後就不必再回到資料表逐筆讀取（Key Lookup）。沒有 INCLUDE 時，SQL Server 常會判斷「回去讀幾萬次」比「掃整張表」還貴，結果索引根本沒用上。

**為什麼索引條件用得上**：PR 2-5 起，報表的查詢條件一律是 `CreatedAt >= @start AND CreatedAt < @end`（UTC 範圍，欄位沒有包在函式裡），分組時才換成台灣日期。這次從執行計畫快取取出 EF Core 實際送出的 SQL，確認：

- 有沒有指定門市會產生**兩份不同的 SQL**，沒有 `@storeId IS NULL OR ...` 這種讓索引用不好的萬用條件
- 時間參數是 `datetime2`，與欄位型別相同，不會有隱含轉換
- `ids.Contains(...)` 會轉成**一個** JSON 參數（`OPENJSON`），食材再多也不會超過 SQL Server 2100 個參數的上限

### 檔案

| 檔案 | 內容 |
|---|---|
| `Data/AppDbContext.cs` | 6 個索引的設定，每個都寫明給哪些報表用 |
| `Migrations/20261204034000_AddReportIndexes.cs` | 遷移：移除兩個被取代的外鍵索引、重建兩個加上 INCLUDE 的索引、建立新索引 |
| [`benchmarks/report-indexes/01-seed.sql`](../benchmarks/report-indexes/01-seed.sql) | 灌入上面規模的測試資料（固定公式，沒有亂數，每次結果相同） |
| [`benchmarks/report-indexes/02-queries.sql`](../benchmarks/report-indexes/02-queries.sql) | 10 段報表查詢（EF Core 實際的 SQL＋Dapper 版本），開啟 `STATISTICS IO / TIME / XML` |
| [`benchmarks/report-indexes/03-writes.sql`](../benchmarks/report-indexes/03-writes.sql) | 寫入成本：在交易中寫入 5 萬筆出餐與 15 萬筆異動，量完回滾 |
| [`benchmarks/report-indexes/run.py`](../benchmarks/report-indexes/run.py) | 執行查詢兩次（第一次暖機），整理成下方的表格 |
| `tests/.../ReportTests.cs` | 新增「食材超過 2100 項」的測試（見 Code Review 紀錄） |

三個 SQL 腳本開頭都會檢查目前的資料庫是不是 `InventoryDb_Bench`，連錯資料庫會直接中止，不會把百萬筆資料灌進開發資料庫。

---

## 量測結果

### 查詢：邏輯讀取次數（括號內是 CPU 毫秒）

**邏輯讀取**＝SQL Server 讀了幾個 8KB 的資料頁，與機器快慢、資料是否已在記憶體無關，是比較索引效果最穩定的指標。查詢範圍是 Bench-005 門市（或全部門市）2026 年 6 月一整個月。

| # | 查詢 | 加索引前 | 加索引後 | 執行計畫的變化 |
|---|---|---:|---:|---|
| Q1 | 每日營運快報：出餐（單一門市） | 9,539（206） | **40**（7） | 掃描整張表 → Index Seek |
| Q2 | 同上，Dapper 版本 | 9,539（206） | **40**（4） | 同上（與 EF Core 的計畫相同） |
| Q3 | 每日營運快報：出餐（全部門市） | 9,539（369） | **724**（56） | 掃描整張表 → `(CreatedAt)` Index Seek |
| Q4 | 每日營運快報：進貨金額 | 1,118（56） | **469**（20） | 掃描整張表 → 窄索引的掃描＋Seek（見下方） |
| Q5 | 商品銷售排行（單一門市） | 9,545（211） | **40**（5） | 掃描整張表 → Index Seek |
| Q6 | 食材消耗（單一門市） | 41,333（621） | **666**（12） | 掃描整張表 → `(IngredientId, CreatedAt)` Seek |
| Q7 | 門市比較 | 9,539（289） | **589**（48） | 掃描整張表 → `(CreatedAt)` Index Seek |
| Q8 | 刪除食材前的檢查 | 40,645（392） | **4**（0） | 掃描整張表 → Index Seek |
| Q9 | 商品銷售排行（全部門市） | 9,659（246） | **598**（40） | 掃描整張表 → `(CreatedAt)` Index Seek |
| Q10 | 食材消耗（全部門市） | 41,333（707） | **12,515**（238） | 掃描整張表 → 逐項食材 Seek（刻意不完全涵蓋，見下方） |

- 「執行計畫的變化」指兩張大表（出餐紀錄、庫存異動）與收貨資料的存取方式。商品（600 列）與食材（2,000 列）是小表，加索引前後都是掃描，只要幾頁；加索引後**沒有任何 Key Lookup**（INCLUDE 讓報表不必回到資料表逐筆讀取）。
- 數字是全部重建資料庫後的乾淨量測；重複執行時邏輯讀取約有 ±10% 的差異（統計資訊與資料頁分布）。
- **Q1 與 Q2 的執行計畫相同**：PR 2-6 刻意讓 Dapper 的 SQL 和 EF Core 一樣（門市條件分兩份、參數型別相同），這裡驗證了這個對齊是有效的。

### Q4：為什麼進貨金額沒有全部變成 Seek

加索引後，Q4 對收貨品項與叫貨品項仍是「掃描」，但掃的是只有幾個欄位的窄索引，不是整張表。用 `OPTION (LOOP JOIN)` 強制逐筆 Seek 實測：**774 頁，比 SQL Server 自己選的 469 頁還多**。一個月的收貨品項占全年約 1/12，量不算小，一次掃過窄索引比逐筆查找便宜，最佳化工具的選擇是對的。

### Q10：為什麼刻意不完全涵蓋

老闆不指定門市看食材消耗時，條件只有時間範圍。要讓它也變成 40 頁等級，需要再加一個 `StockLogs(CreatedAt)` 開頭的索引：

| | 加 `StockLogs(CreatedAt)` 索引 | 不加（目前） |
|---|---|---|
| Q10 | 可以再降 | 12,515 頁（仍比加索引前少 70%） |
| 空間 | 再多約 **180 MB**（庫存異動是最大的表） | — |
| 寫入 | 每筆出餐寫 3 筆異動，每筆都要多維護一個索引 | — |

庫存異動在**每一次出餐**都會寫入，而全部門市的食材消耗是老闆偶爾看的報表。用每次出餐都多付的成本，換一個偶爾才用的報表變快，不划算。之後真的變慢，再考慮加這個索引或做每日彙總表。

`GoodsReceipts(ReceivedAt)` 也沒有另外加：收貨單一年只有 1.5 萬張，全部門市的查詢用 `(StoreId, ReceivedAt)` 掃過一次也只要幾百頁。

### 寫入成本

在交易中寫入 5 萬筆出餐紀錄＋15 萬筆庫存異動（約全連鎖 17 天的出餐量），重複 3 次，量完回滾：

| | 第 1 次 | 第 2 次 | 第 3 次 |
|---|---:|---:|---:|
| 加索引前 | 1,017 ms | 1,215 ms | 1,447 ms |
| 加索引後 | 1,680 ms | 1,911 ms | 2,470 ms |

慢了約 **75%**，但換算到每筆出餐（1 筆出餐紀錄＋3 筆異動）約多 **0.02 ms**。門市尖峰時段一分鐘也只有幾筆出餐，使用者感覺不到；報表卻快了數十到數百倍。

### 空間與建立時間

| 資料表 | 索引 | 大小 |
|---|---|---:|
| `ServeRecords` | 主鍵（資料本身） | 80 MB |
| | `(StoreId, CreatedAt)` | 58 MB |
| | `(CreatedAt)` | 60 MB |
| `StockLogs` | 主鍵（資料本身） | 345 MB |
| | `(IngredientId, CreatedAt)` | 189 MB |

在這個資料量下建立全部索引約 **9.5 秒**。

---

## 部署注意事項

- **請在離峰時段套用這個遷移**：SQL Server 建立索引（非 ONLINE 模式）時會鎖住資料表的寫入，以上面的資料量約 10 秒，這段時間出餐會等待。
- 之所以不用 `WITH (ONLINE = ON)`：線上建立索引只有 Enterprise 與 Developer 版支援，Express、Standard 版會直接失敗。本專案要讓中小型餐廳也能用（多半是 Express 或 Standard），所以遷移維持一般模式。若部署環境是 Enterprise 或 Azure SQL，可以改成手動執行加上 `ONLINE = ON` 的 SQL。
- 遷移會先移除再重建兩個索引（包含叫貨品項的唯一索引）。EF Core 在 SQL Server 上把整個遷移放在**同一個交易**裡，中途失敗會整個回滾，不會留下「唯一約束暫時不見」的狀態。

---

## 核心程式重點

| 核心程式 | 做什麼 | 要檢查什麼 |
|---|---|---|
| `AppDbContext` 的 6 個索引 | 讓報表查詢 Index Seek | 每個索引都有對應的查詢；鍵的順序（等值條件在前、範圍條件在後）；INCLUDE 涵蓋報表用到的欄位 |
| `AddReportIndexes` 遷移 | 建立與替換索引 | 被取代的外鍵索引確實可以移除（新索引以同一欄位開頭）；唯一索引的名稱不變（程式依約束名稱辨識錯誤）；`Down` 能還原 |
| `02-queries.sql` | 量測用的查詢 | 是 EF Core 實際的 SQL（從執行計畫快取取出），參數型別與實際相同 |
| `run.py` | 整理量測結果 | 只計算執行的 CPU 時間（不含編譯）；第二次執行才計入；Key Lookup 要另外辨識；密碼不放在命令列 |

---

## 核心檢查（依 [核心檢查清單](review-checklist.md)）

| # | 項目 | 結果 | 證據 |
|---|---|---|---|
| A1～A5 | 權限與資料範圍 | 不適用 | 沒有新增或修改 API |
| B1～B7 | 併發、寫入後的失敗 | 不適用 | 只有索引；遷移在同一個交易內執行 |
| C1～C8 | 輸入與資料正確性 | 不適用 | 查詢結果不變：既有的報表測試、EF Core 與 Dapper 的一致性測試全部通過 |
| D1 | 新欄位的回填 | 不適用 | 沒有新欄位 |
| D2 | 在開發資料庫實際套用 | ✅ | 套用 → 回滾 → 重新套用都成功；`has-pending-model-changes` 一致；效能資料庫也從空資料庫套用全部遷移 |
| D3、D4 | 回填規則、刪除行為 | 不適用 | — |
| D5 | 查詢用得到索引 | ✅ | 10 段查詢對大表的存取都從「掃描整張表」變成 Seek、沒有 Key Lookup（Q4 的掃描是最佳化工具依實測選擇的窄索引；商品與食材是小表，見上方） |
| D6 | 手寫 SQL | ✅ | Dapper 版本（Q2）與 EF Core（Q1）的執行計畫、讀取次數相同 |
| E1 | 先紅後綠、突變測試 | ✅（說明） | 這個 PR 的「紅燈」是加索引前的量測（全部掃描整張表）；把索引移除（回滾遷移）就回到掃描。2100 項食材的測試是確認 review 的疑慮不成立，一開始就通過；另外刻意把 EF Core 改成「每個 Id 一個參數」的模式，測試仍通過，確認不是靠預設設定才通過 |
| E2 | 測試能失敗 | ✅ | 2100 項食材的測試斷言低庫存清單與食材列表都回傳 2200 項（不是查詢成功但被截斷）；測試結束時刪除這些食材，不影響其他測試 |
| E3～E5 | 併發測試、日界、系統設定 | 不適用 | — |
| F1 | 三處文件一致 | ✅ | 測試數三處都是 264 |
| F2 | 業界依據 | 不適用 | 這次是效能量測，依據是實測數字 |
| F3 | `.gitignore` | ✅ | `git check-ignore benchmarks/report-indexes/*` 沒有被擋 |
| F4 | API 行為變更 | 不適用 | 沒有 API 行為變更 |

---

## 如何驗證

### 1. 自動測試：264 個全部通過

| 測試 | 內容 |
|---|---|
| `食材超過2100項的門市_低庫存清單與食材列表都能查詢`（新增） | 一家門市 2200 項食材，低庫存清單與食材列表（都會把所有食材 Id 傳進查詢）都回傳全部 2200 項 |
| 既有測試 | 254 個全部通過，加索引沒有改變任何查詢結果 |

### 2. 重跑效能量測

需要 Docker 的 SQL Server 容器 `inventory-mssql` 已啟動、`.env` 有 `DB_PASSWORD`。

```bash
# 1. 建立獨立的效能資料庫，套用到「加索引之前」的遷移
dotnet ef database update AddApprovalSnapshots --project src/InventoryApi \
  --connection "Server=localhost,1433;Database=InventoryDb_Bench;User Id=sa;Password=<密碼>;TrustServerCertificate=True"

# 2. 灌入測試資料（約 1 分鐘；腳本會檢查目前資料庫是 InventoryDb_Bench）
docker cp benchmarks/report-indexes/01-seed.sql inventory-mssql:/tmp/
docker exec -e SQLCMDPASSWORD=<密碼> inventory-mssql /opt/mssql-tools18/bin/sqlcmd \
  -S localhost -U sa -C -I -d InventoryDb_Bench -i /tmp/01-seed.sql

# 3. 量測加索引前
python -X utf8 benchmarks/report-indexes/run.py > before.md

# 4. 套用索引的遷移（同上一行的連線字串，最後一個遷移），再量一次
dotnet ef database update --project src/InventoryApi --connection "..."
python -X utf8 benchmarks/report-indexes/run.py > after.md
```

（Git Bash 執行 `docker exec` 時要先設定 `MSYS_NO_PATHCONV=1`，避免容器內的路徑被轉成 Windows 路徑。）

---

## Code Review 紀錄

做了 3 輪（前 2 輪 high，最後 1 輪 medium 確認收斂，沒有需要合併前修正的錯誤）。

| 輪次 | 發現 | 主要問題 | 處理 |
|---|---|---|---|
| 1 | 3 | 擔心低庫存清單把所有食材 Id 傳進查詢，超過 2100 個參數的上限；全部門市的商品排行沒有被涵蓋（INCLUDE 少了 ProductId）；註解引用的文件還沒寫 | 2100 參數：實測 EF Core 10 用一個 JSON 參數，**不成立**，補上 2200 項食材的回歸測試；補上 ProductId；文件就是這份 |
| 2 | 4（都是小問題） | 建立索引時會鎖住寫入；註解引用的文件不存在；灌資料腳本沒有檢查連到哪個資料庫；密碼用 `-P` 放在命令列 | 寫下部署注意事項；三個腳本都加上資料庫檢查（實測連到開發資料庫會被擋下）；改用 `SQLCMDPASSWORD` 環境變數 |
| 3 | 4（都是小問題） | 量測表看不出 Key Lookup（它在計畫裡的名稱是 Clustered Index Seek）；2200 項食材留在共用的測試資料庫；食材列表只檢查 200、沒確認筆數；`.env` 的密碼加引號時讀錯 | 全部修正：解析 `Lookup="1"` 並用一個刻意回表的查詢確認標得出來；測試結束時刪除；斷言兩支 API 都回傳 2200 項；去掉引號 |

**從 review 學到的事**：

- **效能的疑慮要用實測回答**：「超過 2100 個參數」聽起來很合理，但 EF Core 10 的實際行為不同。先查執行計畫快取裡真正的 SQL，再刻意改成另一種模式驗證，才下結論。
- **索引不是越多越好**：每個索引都要回答「給哪個查詢用、寫入多付多少、空間多少」。Q10 刻意不涵蓋，是量過之後的取捨。
- **會灌資料的腳本要防呆**：檢查目前的資料庫名稱，不要只靠「執行的人記得加 `-d`」。
- **量測工具本身也要驗證**：Key Lookup 在執行計畫裡叫 Clustered Index Seek，只看名稱會把「回表讀取」誤認成另一個 Seek。用一個刻意回表的查詢確認工具標得出來，才相信「加索引後沒有 Key Lookup」。

---

## 風險與已知限制

- **量測資料是公式產生的**：分布很平均（每天、每家店的筆數相同），真實資料會有尖峰與冷門商品，讀取次數會有差異，但「掃描整張表 vs Seek」的結論不變
- **全部門市的食材消耗仍讀 1.2 萬頁**：刻意的取捨（見 Q10），之後可以做每日彙總表
- **線上建立索引**：遷移用一般模式，以支援 Express／Standard 版；Enterprise 環境要零停機時需手動處理
- **沒有自動化的效能回歸測試**：量測腳本要手動執行；之後可以在 CI 檢查「執行計畫沒有掃描整張表」

---

## 交給下一個步驟的事項

| 事項 | 交給 | 狀態 |
|---|---|---|
| 階段 2 合併前，用核心檢查清單把整個專案從頭檢查一次 | 階段 2 收尾 | [核心檢查清單](review-checklist.md) |
| 全部門市食材消耗的每日彙總表 | 後續（真的變慢時） | 設計文件第 11 節 |
