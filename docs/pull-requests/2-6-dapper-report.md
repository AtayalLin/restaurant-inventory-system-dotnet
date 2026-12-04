# PR 2-6：每日營運快報的 Dapper 版本與結果一致性測試

> **分支**：`feature/phase2-purchasing`　**設計依據**：[階段 2 設計文件](../phase2-purchasing-design.md) 第 7、9、10 節
> **測試**：261 → **263 個**（整合與單元 254 個＋Playwright E2E 9 個），全部通過（連續執行 3 次結果一致）　**Code Review**：3 輪，修正 11 個問題
> **Review 流程**：依 [核心檢查清單](../review-checklist.md) 逐項檢查，結果在下方「核心檢查」一節

---

## 摘要

- 同一支**每日營運快報**，用 **EF Core**（LINQ 轉成 SQL）與 **Dapper**（手寫 SQL）各寫一次。
- 兩個版本只負責「查出每天的加總」，組裝報表的規則（補零、上週比較、四捨五入、合計）抽成共用的 `DailySummaryBuilder`。**一致性測試比較的就是兩種查詢寫法本身**。
- 一致性測試用**固定亂數種子**產生大量資料，刻意包含台灣午夜前後的時間、小數位數很多的金額、部分拒收，比較 7 種期間與門市的組合，**每一個欄位都要相同**。
- Dapper 送出的 SQL 刻意和 EF Core 一樣（門市條件分兩份 SQL、時間參數用 `datetime2`），讓 PR 2-7 比較執行計畫時是公平的。

---

## 背景：為什麼要寫兩次

| 問題 | 說明 |
|---|---|
| 面試時常被問「ORM 和手寫 SQL 怎麼選」 | 用同一支報表實際做一次，比較寫法、可讀性與執行計畫，回答時有具體的例子 |
| 複雜報表常需要手寫 SQL 調整效能 | 手寫 SQL 最大的風險是「和原本的結果不一樣」卻沒人發現，所以一定要有一致性測試 |
| PR 2-7 要比較加索引前後的執行計畫 | 手寫的 SQL 可以直接拿到 SSMS 執行、看執行計畫 |

---

## 做了什麼

### 程式

| 檔案 | 內容 |
|---|---|
| [`Services/DailySummaryBuilder.cs`](../../src/InventoryApi/Services/DailySummaryBuilder.cs)（新增） | 從 `ReportService` 抽出：把「每天的加總」組成報表。兩個版本共用 |
| [`Services/DapperReportService.cs`](../../src/InventoryApi/Services/DapperReportService.cs)（新增） | 每日營運快報的 Dapper 版本：兩段 SQL 一次往返（`QueryMultiple`） |
| `Services/ReportService.cs` | 每日營運快報改呼叫 `DailySummaryBuilder`，行為不變（既有的報表測試全部通過） |
| `InventoryApi.csproj` | 加入 Dapper 2.1.100（漏洞掃描沒有發現問題） |

**Dapper 版本沒有開放成 API、也沒有註冊到 DI**：兩者結果相同，前端不需要選擇；它用於對照、一致性測試與 PR 2-7 的執行計畫比較。

### 兩種寫法的對照

```csharp
// EF Core：用 C# 寫，由 EF Core 轉成 SQL
db.ServeRecords
    .Where(r => r.StoreId == storeId && r.CreatedAt >= start && r.CreatedAt < end)
    .GroupBy(r => r.CreatedAt.AddHours(8).Date)
    .Select(g => new { Day = g.Key, Sales = g.Sum(r => r.Quantity * r.UnitPrice), ... })
```

```sql
-- Dapper：直接寫 SQL
SELECT CAST(DATEADD(hour, 8, r.CreatedAt) AS date) AS Day,
       SUM(r.Quantity * r.UnitPrice) AS Sales, ...
FROM ServeRecords r
WHERE r.CreatedAt >= @ServeStart AND r.CreatedAt < @End AND r.StoreId = @StoreId
GROUP BY CAST(DATEADD(hour, 8, r.CreatedAt) AS date);
```

| | EF Core | Dapper |
|---|---|---|
| 型別安全 | ✅ 欄位改名時編譯器會抓到 | ❌ 欄位名稱寫在字串裡，要靠測試抓 |
| 控制 SQL | 由 EF Core 決定 | ✅ 完全由自己決定，可以直接拿到 SSMS 執行 |
| 交易與連線 | 自動 | 要自己帶入 EF Core 的交易與逾時設定（Code Review 第 1 輪） |
| 參數型別 | 自動對應欄位型別 | 要自己指定（Dapper 預設把時間送成舊的 `datetime`） |
| 適合 | 大部分的 CRUD 與一般查詢 | 複雜的報表、需要精細調整效能的查詢 |

---

## 核心程式重點

| 核心程式 | 做什麼 | 要檢查什麼 |
|---|---|---|
| `DapperReportService.DailySummaryAsync` | 手寫 SQL 查出每天的加總 | 查詢範圍、台灣時間切日、進貨金額的規則與 EF Core 完全相同；所有值都用參數；帶入 EF Core 的交易 |
| `DapperReportService.BuildSql` | 依有沒有指定門市組出 SQL | 只由程式內固定的片段組成（沒有 SQL Injection）；不用萬用條件 |
| `DailySummaryBuilder.Build` | 組裝報表 | 抽出前後行為相同（合計用精確值、上週比較、補零） |
| `ReportEngineConsistencyTests` | 一致性測試 | 資料真的涵蓋邊界情況；比較涵蓋每一個欄位 |

---

## 核心檢查（依 [核心檢查清單](../review-checklist.md)）

| # | 項目 | 結果 | 證據 |
|---|---|---|---|
| A1～A5 | 權限與資料範圍 | 不適用 | 沒有新增 API；門市條件與 EF Core 相同（突變測試：拿掉門市條件，一致性測試失敗） |
| B1～B6 | 併發 | 不適用 | 只讀；但 Dapper 指令會帶入 EF Core 目前的交易（測試「在已開啟的交易中也能執行」，讀得到同一個交易剛寫入、還沒提交的資料） |
| B7 | 寫入後的失敗 | 不適用 | — |
| C1～C2 | 輸入、小數與上限 | ✅ | 沿用 PR 2-5 的期間驗證；Dapper 以 decimal 讀取加總，精度與 EF Core 相同（一致性測試含 6 位小數的成本） |
| C3 | 精確值判斷 | ✅ | 四捨五入只在共用的 `DailySummaryBuilder` 做一次 |
| C4 | 台灣時間 | ✅ | 一致性測試的資料一半落在台灣午夜前後；突變測試：Dapper 的 +8 小時改成 0，一致性測試失敗 |
| C5～C6 | 格式、訊息 | 不適用 | — |
| C7 | 會變的值當下記錄 | ✅ | 沿用 PR 2-5 的成本快照 |
| C8 | 結果不依賴起點 | 不適用 | — |
| D1～D4 | 資料庫與遷移 | 不適用 | 沒有資料庫變更（`has-pending-model-changes` 一致） |
| D5 | 索引 | ✅ | WHERE 直接比較 UTC 欄位；門市條件分兩份 SQL；時間參數用 `datetime2`，不會有隱含轉換。索引在 PR 2-7 加入 |
| E1 | 先紅後綠、突變測試 | ✅ | 一致性測試在 Dapper 版本只會丟出「尚未實作」時紅燈；交易測試先重現 SqlClient 的錯誤；3 個突變測試（見下方） |
| E2 | 測試能失敗 | ✅ | 比對前先確認資料包含午夜邊界與部分拒收（兩邊都回 0 也會「相同」，那樣證明不了什麼） |
| E3～E5 | 併發測試、日界、系統設定 | 不適用 | 測試全部使用固定的過去日期 |
| F1～F4 | 文件 | ✅ | 三處測試數都是 263；沒有 API 行為變更 |

---

## 如何驗證

### 1. 自動測試：263 個，連續執行 3 次都通過

| 測試 | 內容 |
|---|---|
| `每日營運快報_EF_Core與Dapper的結果完全相同` | 兩家門市各用固定種子產生 150 筆出餐、20 筆收貨；比較整月、全部門市、單日、一週、只有上週有資料、完全沒有資料等 7 種組合，兩邊的 JSON 字串必須完全相同 |
| `Dapper版本在已開啟的交易中也能執行_沿用EF_Core的交易` | 在交易裡寫入一筆還沒提交的出餐紀錄，Dapper 讀得到它，而且結果與同一個交易裡的 EF Core 版本相同 |
| 既有測試 | 252 個全部通過；`ReportTests` 驗證抽出 `DailySummaryBuilder` 後行為不變 |

**突變測試**（刻意把 Dapper 的 SQL 改壞，一致性測試都要失敗）：

| 破壞的程式 | 結果 |
|---|---|
| 台灣時間的 +8 小時改成 0 | 失敗 |
| 進貨金額把拒收的數量也算進去 | 失敗 |
| 「指定門市」那份 SQL 拿掉門市條件 | 失敗 |

---

## Code Review 紀錄

做了 3 輪（前 2 輪 high，最後 1 輪 medium 確認收斂，沒有需要合併前修正的錯誤）。

| 輪次 | 發現 | 主要問題 | 處理 |
|---|---|---|---|
| 1 | 4 | **萬用條件 `@StoreId IS NULL OR ...` 讓全部門市與單一門市共用快取的執行計畫**；沒有帶入 EF Core 的交易與逾時；時間參數被送成 `datetime`；「資料涵蓋邊界」的測試沒有真的檢查 | 全部修正 |
| 2 | 3 | 「只有上週有資料」的案例其實 11/1 還有資料；涵蓋檢查與比對用不同的種子；讀取器同步關閉 | 全部修正 |
| 3 | 4 | 交易測試沒有證明「在同一個交易裡讀」；全部門市的案例無法用種子重現；沒用到的 DI 註冊；多一次字典轉換 | 全部修正（全部門市的案例寫明限制） |

**從 review 學到的事**：

- **手寫 SQL 要「和 ORM 產生的一樣」才能公平比較**：結果一致只是第一步。萬用條件、參數型別這些細節不會讓數字不同，卻會讓執行計畫不同；不先對齊，PR 2-7 的比較結論就會失真。
- **一致性測試要先證明「資料有涵蓋要測的情況」**：兩邊都回 0 也是「相同」。先斷言資料裡真的有午夜邊界與拒收，相同才有意義。
- **測試的註解也要驗證**：寫著「只有上週有資料」的案例，實際上期間內也有資料。換算時區後的邊界很容易算錯。

---

## 風險與已知限制

- **Dapper 版本沒有開放成 API**：目前只用於對照與測試
- **欄位名稱寫在 SQL 字串裡**：資料表或欄位改名時編譯器抓不到，要靠一致性測試發現（這是手寫 SQL 本來的代價）
- **「全部門市」的比較案例會讀到其他測試的資料**，失敗時無法只靠亂數種子重現

---

## 交給下一個 PR 的事項

| 事項 | 交給 | 狀態 |
|---|---|---|
| 報表索引，附加索引前後的執行計畫與邏輯讀取次數（可以直接用 Dapper 版本的 SQL 在 SSMS 執行） | PR 2-7 | 索引清單在設計文件第 10 節 |
| 階段 2 合併前，用核心檢查清單把整個專案從頭檢查一次 | 階段 2 收尾 | [核心檢查清單](../review-checklist.md) |
