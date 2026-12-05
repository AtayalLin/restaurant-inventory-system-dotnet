# 餐飲進銷存系統：ASP.NET Core 版

以 **C# / ASP.NET Core 10** 重新實作 [Spring Boot 版後端](https://github.com/AtayalLin/restaurant-inventory-system-api) 的核心庫存邏輯：出餐時依配方在交易中扣除所有食材，並以樂觀鎖處理多人同時操作；以 **JWT 角色權限**區分老闆、店長、員工，並隔離各門市的資料。

> 這是 [餐飲進銷存系統](https://github.com/AtayalLin/restaurant-inventory-system-React) 的 .NET 練習版本，目的是驗證同一套業務邏輯能從 Java 轉換到 .NET 生態系。

![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-239120?logo=csharp&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-2022-CC2927?logo=microsoftsqlserver&logoColor=white)
![xUnit](https://img.shields.io/badge/tests-399%20passed%20(xUnit%20%2B%20Playwright)-success)

> **技術說明**：每一段程式碼解決什麼問題、問題怎麼被發現與證明、憑什麼說功能完整，請見 **[docs/technical-guide.md](docs/technical-guide.md)**（技術主管、資深與初階工程師各有建議的閱讀路線）。

## 功能

| API | 說明 | 老闆 | 店長 | 員工 |
|---|---|:-:|:-:|:-:|
| `POST /api/auth/login` | 登入，取得 JWT | 公開 | 公開 | 公開 |
| `GET /api/auth/me` | 目前使用者的角色與門市 | ✅ | ✅ | ✅ |
| `GET /api/ingredients` | 列出食材（員工看不到單價）；附上**今天有效的標準量、待核准與在途數量、建議叫貨量** | 全部門市 | 自己門市 | 自己門市 |
| `GET /api/ingredients/{id}` | 查詢單一食材 | ✅ | 自己門市 | 自己門市 |
| `POST /api/ingredients` | 新增食材（欄位驗證、同門市名稱不可重複） | ✅ 需指定門市 | 自己門市，**不可設定單價與強制最低量** | ❌ 403 |
| `PUT /api/ingredients/{id}` | 修改食材（樂觀鎖，需帶 `rowVersion`；單位建立後不可修改；安全庫存與最大庫存量的變動留紀錄） | ✅ | 自己門市；**總部管理的食材**不可改名、改單價、改最低訂購量 | ❌ 403 |
| `DELETE /api/ingredients/{id}` | 刪除食材（配方、叫貨單、庫存活動使用中，或已有出餐、進貨紀錄則拒絕） | ✅ | 自己門市；總部管理的食材不可刪除 | ❌ 403 |
| `GET /api/products`、`GET /api/products/{id}` | 列出／查詢商品與配方 | 全部門市 | 自己門市 | 自己門市 |
| `POST /api/products` | 新增商品：老闆建立**總部商品**，店長建立**店限定商品** | ✅ 需指定門市 | 自己門市 | ❌ 403 |
| `PUT /api/products/{id}` | 修改名稱與整份配方（樂觀鎖，需帶 `rowVersion`） | ✅ | 只限店限定商品 | ❌ 403 |
| `PATCH /api/products/{id}/store-settings` | 調整門市售價、上下架 | ✅ | 自己門市（含總部商品） | ❌ 403 |
| `DELETE /api/products/{id}` | 刪除商品（已有出餐紀錄則拒絕，請改為下架） | ✅ | 只限店限定商品 | ❌ 403 |
| `POST /api/products/{id}/serve` | **出餐：依配方整筆扣庫存**（已下架的商品回 404） | ✅ | 自己門市 | 自己門市 |
| `GET /api/purchase-orders?status=&take=`、`GET /{id}` | 列出／查詢叫貨單（新的在前，預設 50 筆） | 全部門市 | 自己門市 | 自己門市，**看不到金額** |
| `POST /api/purchase-orders` | 建立叫貨單（強制最低訂購量的食材低於最低量回 400；**同時判斷核准層級**） | 需指定門市，**直接核准**（系統設定可關閉） | 自己門市 | ❌ 403 |
| `PUT /api/purchase-orders/{id}` | 修改叫貨單（需帶 `rowVersion`；已核准的單會退回待核准，並重新判斷核准層級） | 修改後直接核准 | 自己門市 | ❌ 403 |
| `POST /api/purchase-orders/{id}/approve` | **核准（需帶檢視時的 `rowVersion`）** | ✅ | **核准規則內的單** | ❌ 403 |
| `POST /api/purchase-orders/{id}/cancel` | 取消（原因選填；已有收貨紀錄的單不能取消） | ✅ | 自己門市 | ❌ 403 |
| `POST /api/purchase-orders/{id}/receipts` | **收貨入庫**：可分次收貨；實收入庫、拒收記錄原因；超過容差回 422；需帶 `rowVersion`（重複送出只入庫一次） | 系統設定開啟時 | 自己門市 | 自己門市 |
| `GET /api/purchase-orders/{id}/receipts` | 收貨紀錄（不含金額） | 全部門市 | 自己門市 | 自己門市 |
| `POST /api/purchase-orders/{id}/close` | 短收結案（必須填原因；未到的量不再算在途） | ✅ | 自己門市 | ❌ 403 |
| `GET /api/approval-policies` | 列出核准規則 | 全部門市 | 自己門市（只能看） | ❌ 403 |
| `POST /api/approval-policies` | 新增核准規則（**一次套用多家門市**；活動期間不可重疊） | ✅ | ❌ 403 | ❌ 403 |
| `PUT /api/approval-policies/{id}` | 修改核准規則（需帶 `rowVersion`，所有欄位必填） | ✅ | ❌ 403 | ❌ 403 |
| `DELETE /api/approval-policies/{id}` | 刪除核准規則（軟刪除；需帶 `If-Match` 標頭，沒帶回 428） | ✅ | ❌ 403 | ❌ 403 |
| `GET /api/settings`、`PUT /api/settings` | 系統設定（老闆可否建單） | 查看、修改 | 查看 | 查看 |
| `GET /api/stock-level-campaigns` | 列出庫存活動（預設只列出還沒結束的；`includeEnded`、`storeId`、`take`） | 全部門市 | 自己門市 | ❌ 403 |
| `POST`、`PUT`、`DELETE /api/stock-level-campaigns/{id}` | 庫存活動：**一次調整多項食材**的安全庫存與最大庫存量，到期自動回復（同一項食材的期間不可重疊；PUT 需 `rowVersion`、DELETE 需 `If-Match`） | ✅ 需指定門市 | 自己門市 | ❌ 403 |
| `GET /api/stock-level-history?ingredientId=&take=` | 庫存標準量的修改紀錄（誰、什麼時候、從多少改成多少） | 全部門市 | 自己門市 | ❌ 403 |
| `GET /api/reports/daily-summary?from=&to=` | **每日營運快報**：份數、營業額、食材成本率、進貨金額，和上週同一天比較 | 指定門市或全部合計 | 自己門市 | ❌ 403 |
| `GET /api/reports/product-sales?from=&to=` | 商品銷售排行：成本率、毛利、營業額占比 | 同上 | 自己門市 | ❌ 403 |
| `GET /api/reports/consumption?from=&to=` | 食材消耗：理論用量、進貨量、調整量、理論成本 | 同上 | 自己門市 | ❌ 403 |
| `GET /api/reports/low-stock` | 低庫存清單與建議叫貨量（只有數量） | 同上 | 自己門市 | 自己門市 |
| `GET /api/reports/store-comparison?from=&to=` | **門市比較**：各店的營業額、成本率、進貨、庫存價值並排 | 同上 | 自己門市 | ❌ 403 |
| `GET /api/reports/inventory-valuation` | 庫存價值（庫存 × 目前單價，附合計） | 同上 | 自己門市 | ❌ 403 |
| `GET /api/reports/receipt-audit?from=&to=` | 收貨稽核：拒收明細與金額、下單與收貨為同一人 | 同上 | 自己門市 | ❌ 403 |
| `GET /api/reports/split-order-flags?from=&to=` | **拆單標記**：同一食材 7 天內多張店長自核的單合計超過上限 | 同上 | 自己門市 | ❌ 403 |

除了登入以外，所有 API 都需要在標頭帶上 `Authorization: Bearer {token}`。

錯誤回應統一使用 RFC 9110 的 ProblemDetails 格式（`application/problem+json`）。

## 設計重點

### 1. 出餐扣庫存：全部成功，或全部不扣

出餐時先檢查配方中**所有**食材，收集全部不足項目一次回傳（`422`），而不是遇到第一個就停止。全部足夠才扣除，並在**同一個資料庫交易**中寫入庫存異動紀錄。

```json
// POST /api/products/1/serve  { "quantity": 100 }
{
  "title": "食材庫存不足",
  "status": 422,
  "shortages": [
    { "name": "高麗菜", "required": 15000.00, "available": 4400.00 },
    { "name": "豬肉片", "required": 10000.00, "available": 2800.00 }
  ]
}
```

### 2. 樂觀鎖：兩道防線

食材使用 SQL Server 的 `rowversion` 欄位，每次更新自動變更版本號。

| 防線 | 擋下的情況 |
|---|---|
| 程式比對版本 | 前端拿著過期版本送出 |
| 資料庫 `UPDATE … WHERE RowVersion = ?` | 讀取之後、寫入之前，剛好被別人修改 |

**為什麼需要第一道防線**：測試時發現，用過期版本送出「與現有資料完全相同」的內容時，EF Core 會判斷沒有欄位變更而**不送出 UPDATE**，資料庫層的版本檢查因此被跳過，請求反而回傳 200。所以在程式層加上明確的版本比對。

出餐時若發生衝突，會清除快取、重新讀取最新庫存再判斷，最多重試 3 次。

### 3. 刪除保護

EF Core 預設的外鍵是 `ON DELETE CASCADE`，誤刪一個食材時，所有用到它的配方都會被一起刪掉。因此改為 `Restrict`，並在程式中先檢查、回傳清楚的 `409` 訊息，資料庫的外鍵限制作為第二道防線。

### 4. 登入與權限：門市一律從 Token 取得

| 設計 | 原因 |
|---|---|
| 密碼以 ASP.NET Core 內建的 `PasswordHasher`（PBKDF2 + 隨機 salt）雜湊 | 框架內建、經過驗證的演算法；只用這個元件，不引入整套 Identity 資料表 |
| 全域 `FallbackPolicy`：預設所有 API 都要登入 | 之後新增的 API 若忘了加 `[Authorize]`，也不會意外公開 |
| 店長、員工的門市寫在 Token 的 `store_id`，**不接受前端傳入** | 店長即使在請求中改 `storeId`，也只能操作自己的門市 |
| 門市過濾集中在 `VisibleIngredients()` 一個方法 | 所有查詢都從這裡出發，新增查詢時不會漏掉過濾條件 |
| 跨門市存取回 **404**，角色不足回 **403** | 不讓其他門市的人探測「這筆資料是否存在」 |
| 帳號不存在與密碼錯誤回傳**相同訊息**，且帳號不存在時仍執行一次雜湊比對 | 避免攻擊者從訊息或回應時間判斷哪些帳號存在 |
| 資料庫 CHECK 條件約束：只有老闆可以沒有門市 | 即使繞過 API 直接寫資料庫，也無法建立「沒有門市的店長」 |
| JWT 金鑰長度在**啟動時**驗證（至少 32 字元） | 設定錯誤時程式直接無法啟動並說明原因，不會等到有人登入才出錯 |

**示範帳號**（種子資料，密碼皆為 `Demo@1234`）：

| 帳號 | 角色 | 門市 |
|---|---|---|
| `boss` | 老闆 | 全部 |
| `manager1` | 店長 | 高雄總店 |
| `staff1` | 員工 | 高雄總店 |
| `manager2` | 店長 | 左營店 |

> 示範帳號的密碼是公開的，部署到正式環境前必須停用或更換（排在階段 4 部署時處理）。

### 5. 機密管理

- JWT 簽章金鑰放在 User Secrets（`Jwt:Key`），部署時改用環境變數 `Jwt__Key`
- 資料庫密碼放在 `.env`（Docker 使用）與 .NET **User Secrets**（API 使用），都不進版本控制
- 以 `dotnet list package --vulnerable --include-transitive` 掃描相依套件，修正了 SQL Server 驅動間接引用的有漏洞套件

### 6. 商品管理：總部定標準，門市在授權內調整

參考 Toast、Square 等連鎖 POS 的做法：

- 老闆建立的**總部商品**，配方由總部統一，各店份量一致、食材成本才能跨店比較；店長只能調整門市售價與上下架
- 店長建立的**店限定商品**，例如配合在地活動推出的品項，店長可以完整管理
- **食材單價只能由老闆設定**：之後的叫貨金額與核准上限都以單價計算，下單的人不能自己調整門檻
- 已有出餐紀錄的商品不能刪除，只能下架，報表才不會斷掉

### 7. 「先檢查、再寫入」的第二道防線

程式先檢查（名稱是否重複、是否有出餐紀錄），再寫入資料庫；兩者之間若剛好有別人改了資料，由資料庫約束擋下。

- `DbErrors.IsViolationOf` 依**約束名稱**判斷是哪一種違反，只把預期的情況轉成 404／409，逾時、死結等其他錯誤照常往外拋並留下紀錄
- 這類競態用兩個請求同時送出很難穩定重現，測試改用 EF Core 的 `SaveChangesInterceptor`，在寫入前一刻插入「另一位使用者的操作」，讓每種競態都**必定發生**（`RaceConditionTests`，15 個）

### 8. 叫貨單：核准的必須是看到的內容

- **核准必須帶檢視時的版本號**：店長若在老闆按下核准前一刻改了數量，核准會得到 409，老闆不會核准到自己沒看過的內容
- **修改規則照業界主流**（HotSchedules、Precoro、NetSuite）：待核准可以直接改，已核准的單改了就退回待核准、重新核准
- **最低訂購量**由總部逐項設定「強制」或「只提醒」，因為各供應商規定不同；核准時會重新檢查，因為總部可能在建單後才改成強制
- 狀態轉換規則集中在 `PurchaseOrder` 類別，**18 個單元測試**涵蓋每一條允許與不允許的轉換，不需要資料庫
- 所有從資料庫讀出的時間都標成 UTC，API 輸出的時間帶「Z」，前端才不會差 8 小時

### 9. 核准規則：老闆只處理例外

參考 Restaurant365、Precoro、NetSuite 的金額門檻，以及 Coupa、SAP Ariba 的拆單偵測：

- 老闆替每家門市設定**單張金額上限**與**每週累計上限**，店長在規則內自己核准，超出的轉給老闆，並寫下看得懂的理由（例如「金額 600 元超過單張上限 500 元」）
- **防拆單**：把大單拆成幾張小單，本週累計（含待核准的單、以送出時間計算）超過上限時一樣要老闆核准
- **活動規則**一次套用多家門市，活動期間優先於平常規則；同一家門市的活動期間不能重疊
- **大型連鎖與小餐廳都能用**：系統設定「老闆可以建單」預設開啟，單店老闆自己叫貨時建立後直接核准；連鎖總部可以關閉
- **同時送出的單要排隊**：「本週累計」沒有資料庫約束能表達，所以用 SQL Server 的應用程式鎖（`sp_getapplock`）讓同一家門市的判斷依序執行，不同門市互不影響；等超過 10 秒回 503 並說明原因
- 規則採**軟刪除**，叫貨單仍指向當時套用的規則，稽核時查得到

### 10. 庫存標準量：該叫多少，系統算給你

「數量歸門市、金額歸總部」：標準量由店長維護，核准仍只看金額（店長調高最大庫存量，不會放寬自己的核准門檻）。

- **建議叫貨量**＝最大庫存量 − 現有庫存 − 未到貨數量。未到貨數量包含**待核准**與**已核准在途**的單（避免重複叫貨，參考 Oracle 的最大最小量規劃），兩者分開顯示
- **庫存活動**：尾牙、年節期間一次調整多項食材的安全庫存與最大庫存量，到期自動回到平常值；同一項食材的期間不可重疊，在門市鎖內檢查
- 叫貨後會超過最大庫存量：**只提醒、不阻擋**
- **修改紀錄**：新增食材、修改標準量、活動的新增修改刪除都留紀錄；食材或活動刪除後紀錄仍保留（外鍵設為 NULL，名稱另存一份）
- **資料寫入後的查詢失敗不能回 500**：食材的標準量在寫入前算好；叫貨單的提醒失敗時照樣回傳成功，前端才不會重送出重複的單

### 11. 收貨入庫：分批到貨、拒收、同時收貨都不會算錯

- **分次收貨**：每次到貨產生一張收貨單；收齊變成「已到齊」，收一部分變成「部分到貨」；供應商不補時**短收結案**
- **實收與拒收分開記錄**：拒收的量不入庫也不算已收，必須填原因（之後向供應商要求折讓時有依據，參考 HotSchedules）
- **超收容差在送出叫貨單時固定**（參考 Oracle），超過回 422 並告訴現場最多可收多少
- **連按兩次或兩人同時收貨只入庫一次**：收貨必須帶版本號，並強制更新叫貨單這一列。第一版的測試沒抓到「第二次部分到貨、狀態不變」的情況，是突變測試發現的
- **收貨與出餐同時改庫存**：以 `Stock = Stock + 實收` 原子更新，不會蓋掉對方扣掉的量；依食材 Id 排序更新，避免死結
- 下單者自己收貨時標記起來供稽核；小餐廳的老闆在系統設定開啟時也可以收貨

### 12. 營運報表：數字不會因為之後改價而改變

報表規劃先調查 Toast、Square、Restaurant365、MarketMan、iCHEF 的做法（每天看快報、每週看商品排行與食材成本率、連鎖看門市比較），再對照系統現有的資料，分成兩個 PR。

- **四支報表**：每日營運快報（和上週同一天比較）、商品銷售排行（成本率、毛利）、食材消耗（理論用量）、低庫存清單（員工也看得到，只有數量）
- **存下「當時」的值**：出餐存下當時的售價與每份成本，庫存異動存下當時的單價。之後改價或漲價，過去的報表不變；兩份報表的成本合計對得起來（有測試驗證）
- **帳要對得起來**：手動調整庫存（例如盤點短少）與期初庫存也留下紀錄，「進貨 − 用量 ＋ 調整 ＝ 庫存變化」
- **台灣時間切日在資料庫完成**：查詢條件用 UTC 範圍（讓索引用得到），分組時才換成台灣日期，只傳回每天一列
- **連鎖總部報表**（PR 2-5b）：門市比較、庫存價值、收貨稽核、拆單標記。拆單標記用**送出時記下的單張上限**與**核准時記下的核准者角色**判斷，老闆之後調整規則、店長之後升職，過去的拆單照樣標記得出來；分組不受查詢期間影響，跨月的拆單在兩個月看到的是同一組

### 13. 同一支報表，EF Core 與 Dapper 各寫一次

每日營運快報另外用 Dapper（手寫 SQL）實作，與 EF Core 版本對照：

| | EF Core | Dapper |
|---|---|---|
| 寫法 | C# 的 LINQ，由 EF Core 轉成 SQL | 直接寫 SQL |
| 優點 | 型別檢查，欄位改名時編譯器會抓到；和其他功能共用同一套模型 | SQL 完全由自己控制，可以直接拿到 SSMS 執行、看執行計畫 |
| 適合 | 大部分的 CRUD 與一般查詢 | 複雜的報表、需要精細調整效能的查詢 |

- 兩個版本只負責「查出每天的加總」，組裝報表的規則（補零、上週比較、四捨五入）共用同一份程式，**一致性測試比較的就是兩種查詢寫法本身**
- Dapper 送出的 SQL 刻意和 EF Core 一樣：門市條件分成兩份 SQL（不寫成 `@StoreId IS NULL OR ...` 的萬用條件，避免共用不適合的快取執行計畫）、時間參數用 `datetime2`（與欄位型別相同），PR 2-7 比較執行計畫時才公平

### 14. 報表索引：用一年的資料量實測

替報表加上 6 個涵蓋索引，用中型連鎖一整年的資料（20 家門市、出餐紀錄 110 萬筆、庫存異動 336 萬筆）比較加索引前後（[PR 說明](docs/pull-requests/2-7-report-indexes.md)）：

| 查詢 | 讀取的資料頁（加索引前 → 後） |
|---|---|
| 每日營運快報（單一門市） | 9,539 → **40** |
| 食材消耗（單一門市） | 41,333 → **666** |
| 刪除食材前的檢查 | 40,645 → **4** |
| 門市比較（全部門市） | 9,539 → **589** |

- 量測的是從 SQL Server 執行計畫快取取出的 **EF Core 實際 SQL**；Dapper 版本的執行計畫與 EF Core 相同
- 代價也量了：寫入出餐慢約 75%（每筆約多 0.02 ms）、新索引約 310 MB（扣掉被取代的索引，淨增加約 250 MB）；老闆偶爾才看的「全部門市食材消耗」因此**刻意不完全涵蓋**
- 量測腳本在 [`benchmarks/report-indexes`](benchmarks/report-indexes)，可以重跑

### 15. 權限清單：三種身分的畫面一眼就分得出來

登入與 `GET /api/auth/me` 回傳**權限清單**（老闆 22 項、店長 17 項、員工 6 項），前端依此決定顯示哪些區塊與按鈕（[PR 說明](docs/pull-requests/2-8-role-based-ui.md)）：

| | 老闆 | 店長 | 店員 |
|---|---|---|---|
| 畫面 | 深藍色**總部儀表板**：重點數字、各門市營業額長條圖、近 7 天趨勢線、待核准提示 | 綠色**門市管理**：庫存與建議叫貨量、叫貨、核准、收貨、快報 | 橘色**現場作業**：大大的出餐按鈕、收貨、該補貨的食材，沒有任何金額 |

- **清單與 API 一定一致**：每一項權限 × 三種身分 × 系統設定開／關，132 個探測實際呼叫 API 比對；權限分到「哪一類資料」（例如總部商品），清單說可以的操作 API 一定允許
- **前端只看權限、不看角色**（業界做法：Toast 依職務決定 POS 首頁的功能；OWASP 建議角色與權限分開）；隱藏按鈕只是讓畫面好用，真正的檢查仍在每支 API
- Playwright 畫面示範可以看到三種身分輪流登入、滑鼠游標一步步操作（[執行方式](docs/local-testing.md#5-畫面示範用-playwright-看完整業務流程)）

### 16. Code Review 核心檢查清單

把 PR 2-1～2-4 的 review 一再發現的問題（例如「只改明細時版本號沒更新」發生了三次），整理成 [核心檢查清單](docs/review-checklist.md)：每一項都有「為什麼重要」的實際例子與「怎麼確認」，附名詞解釋，技術主管與初階工程師都看得懂。每個 PR 依清單逐項檢查並附上證據。

## 開發中：階段 2 叫貨、進貨與報表

補上「叫貨 → 核准 → 收貨入庫 → 報表」的完整流程：老闆（總部）替各分店設定核准規則，店長在規則內自行核准；支援分次到貨、短收結案、超收容差；權限與流程都對照過 Toast、Oracle、Restaurant365 等系統的做法。

| PR | 內容 | 狀態 |
|---|---|---|
| 2-1 | 商品與配方管理、食材單價、出餐紀錄（[PR 說明](docs/pull-requests/2-1-product-management.md)） | ✅ 完成 |
| 2-2 | 叫貨單：建立、修改、核准、取消、狀態機、最低訂購量（[PR 說明](docs/pull-requests/2-2-purchase-orders.md)） | ✅ 完成 |
| 2-3 | 核准規則：金額上限、防拆單、活動規則一次套用多家門市；店長在規則內自行核准，超出轉給老闆；Playwright E2E（[PR 說明](docs/pull-requests/2-3-approval-policies.md)） | ✅ 完成 |
| 2-3b | 庫存標準量：最大庫存量、庫存活動（一次調整多項食材）、建議叫貨量、修改紀錄（[PR 說明](docs/pull-requests/2-3b-stock-levels.md)） | ✅ 完成 |
| 2-4 | 收貨入庫：分次收貨、拒收與原因、短收結案、超收容差（[PR 說明](docs/pull-requests/2-4-goods-receipts.md)） | ✅ 完成 |
| 2-5 | 營運報表：每日快報、商品排行、食材消耗、低庫存；成本快照（[PR 說明](docs/pull-requests/2-5-reports.md)） | ✅ 完成 |
| 2-5b | 連鎖總部報表：門市比較、庫存價值、收貨稽核、拆單標記（[PR 說明](docs/pull-requests/2-5b-chain-reports.md)） | ✅ 完成 |
| 2-6 | 每日營運快報的 Dapper 版本與結果一致性測試（[PR 說明](docs/pull-requests/2-6-dapper-report.md)） | ✅ 完成 |
| 2-7 | 報表索引：加索引前後的讀取次數、執行計畫、寫入成本與空間實測（[PR 說明](docs/pull-requests/2-7-report-indexes.md)） | ✅ 完成 |
| 2-8 | 權限清單與依身分不同的畫面（老闆儀表板、店長管理、店員現場作業）（[PR 說明](docs/pull-requests/2-8-role-based-ui.md)） | ✅ 完成 |

**設計原則**：同一套系統要讓大型連鎖與中小型餐廳都能使用、可依需求調整，每條業務規則都先參考業界做法（見設計文件「設計原則」一節）。

完整的業務規則、狀態圖、資料模型、併發處理與開發進度，請見 **[階段 2 設計文件](docs/phase2-purchasing-design.md)**。

## 與 Spring Boot 版的對照

| 概念 | Spring Boot 版 | ASP.NET Core 版 |
|---|---|---|
| Web API | `@RestController` | `[ApiController]` + `ControllerBase` |
| 依賴注入 | 建構子注入 | Primary constructor 注入 |
| ORM | Spring Data JPA | Entity Framework Core 10 |
| 交易 | `@Transactional` | 單次 `SaveChanges()` 的隱含交易 |
| 樂觀鎖 | `UPDATE … WHERE version = ?` | `[Timestamp]` rowversion |
| 錯誤格式 | `ProblemDetail` | `ProblemDetails` |
| 資料庫遷移 | `ddl-auto` | EF Core Migrations |
| 測試 | JUnit + H2 | xUnit + SQL Server 測試資料庫 |
| 手寫 SQL 的報表 | JdbcTemplate | Dapper（與 EF Core 版本對照，結果一致性測試） |
| JWT 驗證 | OAuth2 Resource Server | `AddJwtBearer()` |
| 角色權限 | `@PreAuthorize("hasRole(...)")` | `[Authorize(Roles = ...)]` |

## 測試

399 個測試（另有 1 個畫面示範，預設略過）：

- **390 個 xUnit 測試**：整合測試連線到真正的 SQL Server（獨立的 `InventoryDb_Test` 資料庫，執行前重建、結束後刪除）；狀態轉換、核准判斷、建議叫貨量、台灣時間換算的 67 個單元測試不需要資料庫
- **9 個 Playwright 端對端測試**：把 API 當成獨立程式啟動（真實埠號、獨立的 `InventoryDb_E2E` 資料庫、設定用環境變數傳入），依實際使用情境走完業務流程

**出餐扣庫存**（5 個，直接呼叫 Service）：

| 測試 | 驗證 |
|---|---|
| 庫存足夠 | 三種食材正確扣除，寫入 3 筆異動紀錄與 1 筆出餐紀錄 |
| 兩種食材不足 | 列出所有不足項目，**庫存完全沒扣** |
| 商品不存在 | 回傳 ProductNotFound |
| 兩個請求同時出餐，庫存足夠 | 兩筆都成功，**沒有少扣** |
| 兩個請求同時出餐，只夠一份 | 剛好一筆成功，**庫存不會變負數** |

**登入與權限**（13 個，以 `WebApplicationFactory` 送出真實 HTTP 請求，驗證中介軟體與 `[Authorize]` 的設定）：

| 類別 | 驗證 |
|---|---|
| 登入 | 正確帳密取得 Token；密碼錯誤與帳號不存在回傳**相同**的 401 訊息 |
| Token（401） | 未帶 Token、用其他金鑰偽造、已過期，皆回 401 |
| 角色（403） | 員工新增食材回 403；員工可以查詢與出餐 |
| 門市隔離 | 店長只看到自己門市；讀取、修改、刪除、出餐他店資料皆回 404 且資料未被改動；偽造 `storeId` 仍寫入自己門市 |
| 老闆 | 看得到所有門市；新增食材必須指定門市 |

**商品與配方管理**（24 個，HTTP 整合測試）：

| 類別 | 驗證 |
|---|---|
| 權限邊界 | 老闆建立總部商品、店長建立店限定商品；店長修改或刪除總部商品回 403，但可以調整售價與上下架；員工 403 |
| 業務規則 | 下架商品不能出餐；有出餐紀錄的商品不能刪除；老闆改配方不會蓋掉門市售價 |
| 配方驗證 | 空配方、含 null 項目、重複食材、他店食材回 400；同店商品名稱重複回 409 |
| 樂觀鎖 | 用舊版本號修改商品回 409，第一個人的修改不會被蓋掉；沒帶版本號回 400 |
| 食材單價 | 只有老闆能設定；員工看不到；修改時沒帶單價會保留原值，不會被歸零 |
| 資料正確性 | 小數位數超過資料庫欄位時回 400，不會被悄悄四捨五入；食材單位建立後不可修改 |

**叫貨單**（26 個 HTTP 整合測試、18 個狀態轉換單元測試、1 個固定時間的 Service 測試）：

| 類別 | 驗證 |
|---|---|
| 權限 | 店長建單與修改；老闆、員工建單回 403；只有老闆能核准；員工能看單但看不到金額；店長看不到他店的單（404） |
| 狀態轉換 | 每一條允許與不允許的轉換（單元測試）；已取消的單不能再核准、修改、取消（409）；修改已核准的單會退回待核准 |
| 版本號 | 老闆用修改前的版本核准回 409；**同一時間點連續修改，版本號每次都會前進**（固定時間的 `TimeProvider` 重現） |
| 最低訂購量 | 只提醒的食材照樣建立並附上提醒；強制的食材回 400；總部建單後才改成強制，舊單不能核准 |
| 總部管理的食材 | 店長不能改名、改最低訂購量、刪除；店長自己建的食材可以完整管理；沒帶最低訂購量時保留原值 |
| 其他 | 回應的時間帶 UTC 標記；取消可以不帶 body；列表有筆數上限 |

**核准規則**（20 個判斷規則的單元測試、21 個 HTTP 整合測試、3 個門市鎖測試）：

| 類別 | 驗證 |
|---|---|
| 判斷規則 | 活動規則優先於平常規則；單張與每週上限（含剛好等於上限）；單價 0 與沒有規則時需要老闆；理由文字的金額與日期格式固定，不受伺服器文化設定影響 |
| 規則管理 | 一次套用多家門市（全部成功或全部失敗）；活動期間重疊、平常規則重複回 409；店長與員工不能修改；刪除沒帶 `If-Match` 回 428、帶舊版本回 409 |
| 防拆單 | 拆成多張小單超過每週上限時轉給老闆；**上週建立、本週改大的單算進本週**（固定時間的 `TimeProvider`） |
| 同時送出 | **兩張單同時送出，只有一張在上限內**；同時建立重疊的活動規則只有一條成功（真的同時送出、重複 5 輪） |
| 系統設定 | 預設老闆可以建單並直接核准；關閉後回 403；只有老闆能修改 |

**庫存標準量**（7 個計算的單元測試、24 個 HTTP 整合測試）：

| 類別 | 驗證 |
|---|---|
| 建議叫貨量 | 扣除待核准與已核准在途（分開顯示）；部分到貨只算未到的量，超收算 0；不會是負數；沒有設定最大庫存量時沒有建議量 |
| 庫存活動 | 一個活動包含多項食材；期間內套用活動的值、期間外回到平常值；同一項食材的期間重疊回 409（**同時建立也只有一個成功**）；只能用自己門市的食材；版本號與 `If-Match` |
| 修改紀錄 | 新增食材、修改標準量、活動異動都有紀錄，只改庫存不留紀錄；移除的食材記錄移除前的期間；員工看不到 |
| 叫貨提醒 | 超過最大庫存量只提醒、照樣建立；修改叫貨單時不重複計算自己 |

**收貨入庫**（18 個狀態規則的單元測試、21 個 HTTP 整合測試）：

| 類別 | 驗證 |
|---|---|
| 收貨 | 分次收齊並寫入進貨紀錄；拒收不入庫也不算已收、要填原因；超過容差回 422；**容差在送出時固定**；數量超過欄位上限回 422 |
| 併發 | **同時送出兩次收貨（第二次部分到貨）只入庫一次**；用舊版本號再送一次回 409；收貨與出餐同時改庫存，兩筆都算進去 |
| 狀態 | 待核准、已結案的單不能收貨；整批拒收後不能修改或取消；沒有收貨紀錄的已核准單不能結案（要取消） |
| 權限與稽核 | 員工可以收貨；下單者（建立或修改者）自己收貨時標記；老闆依系統設定；不能收他店的單 |
| 連動 | 收貨後未到貨數量與建議叫貨量更新；結案後未到的量不算在途；結案的單在本週累計只算實收 |

**營運報表**（15 個 HTTP 整合測試、4 個台灣時間換算的單元測試）：

| 類別 | 驗證 |
|---|---|
| 正確性 | 營業額、成本率、毛利、占比、與上週同一天比較；**台灣時間切日**（UTC 23:30 屬於台灣的隔天）；沒營業的日子不會除以 0 |
| 快照 | **之後改價或漲價不影響過去的報表**；商品排行與食材消耗的成本合計一致；昂貴食材的成本不會溢位 |
| 帳 | 期初庫存與手動調整都有紀錄，進貨 − 用量 ＋ 調整 ＝ 庫存變化；有出餐或進貨紀錄的食材不能刪除 |
| 權限 | 員工只能看低庫存清單；店長只看自己門市；老闆可指定門市或看全部 |
| 規模 | 一家門市有 2200 項食材時，低庫存清單與食材列表都回傳全部（不會超過 SQL Server 2100 個參數的上限） |

**連鎖總部報表**（12 個 HTTP 整合測試）：門市比較、庫存價值（含未設定單價的提示）、收貨稽核；拆單標記驗證 5 種「不該標記」的情況、**送出時的上限**、**核准時的角色**、**跨月**與**分組不受查詢期間影響**、短收結案的口徑。三個突變測試（拿掉角色條件、改 7 天邊界、拿掉前後多查）都會讓測試失敗。

**EF Core 與 Dapper 的一致性**（2 個）：同一支每日營運快報用 EF Core 與 Dapper（手寫 SQL）各做一次，用固定亂數種子產生的資料（含台灣午夜前後的時間、小數位數很多的金額、部分拒收）比較 7 種期間與門市的組合，**每一個欄位都要相同**；也驗證 Dapper 在已開啟的交易中讀得到同一個交易剛寫入的資料。三個突變測試（時區、拒收、門市條件）都會讓測試失敗。

**權限清單**（135 個）：三種身分的清單各不相同、跟著系統設定更新；**每一項權限 × 三種身分 × 設定開／關（132 個探測），清單說可以 ⇔ API 不會回 403**。六個突變測試（多給、少給、設定檢查被拿掉）都會讓測試失敗。

**端對端測試**（9 個，Playwright）：**老闆比較各門市與查看庫存價值、店長只看到自己門市**；**店長出餐後看商品銷售排行與成本率、員工只看得到低庫存清單**；單店小餐廳老闆直接叫貨；連鎖門市店長在規則內自行核准、超過上限轉給老闆；**店長設定尾牙備貨、看建議叫貨量、叫太多只提醒、老闆查得到紀錄**；**員工分批收貨並拒收爛掉的部分、店長結案**；商品出餐與下架；員工看不到金額；未登入回 401。

**畫面示範**（1 個，預設略過）：開啟看得見的瀏覽器，老闆、店長、店員輪流登入（畫面配色、區塊、權限都不同），滑鼠游標一步步走完出餐、叫貨、核准、收貨、結案、報表；每一步都有斷言。設定 `E2E_DEMO=1` 才執行，平常的 `dotnet test` 不會跳出瀏覽器（[執行方式](docs/local-testing.md#5-畫面示範用-playwright-看完整業務流程)）。

**競態條件**（20 個，以 `SaveChangesInterceptor` 讓競態必定發生）：出餐時商品被刪除、同時建立同名商品、刪除時剛好有人出餐、核准時叫貨單剛好被取消、修改叫貨單時剛好被核准等，皆回傳正確的 404／409／400，**不會出現 500**。

為了確認測試真的擋得住錯誤，曾刻意移除門市過濾、角色限制、商品樂觀鎖的強制更新、叫貨單的例外攔截、門市鎖、收貨的原子更新與強制更新叫貨單等程式碼，對應的測試皆會失敗。

```bash
docker compose up -d   # 整合測試與 E2E 都需要 SQL Server
dotnet test            # 一次執行全部 399 個測試
```

## 本機執行

需求：.NET 10 SDK、Docker Desktop

> **完整的本地測試流程**（含密碼產生教學、每一步怎麼確認成功、更換密碼、Playwright 畫面示範、常見問題）見 **[docs/local-testing.md](docs/local-testing.md)**。下面是精簡版。

```bash
# 1. 設定資料庫密碼（至少 8 碼，含大小寫、數字、符號）
cp .env.example .env        # 再編輯 .env 填入密碼

# 2. 啟動 SQL Server
docker compose up -d

# 3. 設定 API 的連線字串（密碼與 .env 相同）
dotnet user-secrets set "ConnectionStrings:Default" \
  "Server=localhost,1433;Database=InventoryDb;User Id=sa;Password=你的密碼;TrustServerCertificate=True" \
  --project src/InventoryApi

# 4. 設定 JWT 簽章金鑰（至少 32 個字元，可用 openssl rand -base64 48 產生）
dotnet user-secrets set "Jwt:Key" "請換成你自己的隨機字串" --project src/InventoryApi

# 5. 建立資料表與種子資料
dotnet tool install --global dotnet-ef
dotnet ef database update --project src/InventoryApi

# 6. 啟動 API（http://localhost:5245）
dotnet run --project src/InventoryApi
```

`src/InventoryApi/InventoryApi.http` 收錄了所有 API 的測試請求，搭配 VS Code 的 REST Client 擴充即可直接送出：先執行「登入」請求，Token 會自動帶入後面的請求。

## 專案結構

```
src/InventoryApi/
├─ Auth/          JWT 設定、Token 簽發、角色常數、權限清單（Permissions）、從 Token 取得門市範圍
├─ Controllers/   AuthController（登入）、IngredientsController、ProductsController、PurchaseOrdersController、
│                 ApprovalPoliciesController（核准規則）、SettingsController（系統設定）、
│                 StockLevelCampaignsController（庫存活動）、StockLevelHistoryController（標準量修改紀錄）、
│                 ReportsController（營運報表）、ServeController（出餐）、ApiControllerBase（共用：把 Service 結果轉成 HTTP 回應）
├─ Services/      InventoryService（出餐扣庫存）、ProductService（商品與配方）、PurchaseOrderService（叫貨單）、
│                 ApprovalPolicyService（核准規則管理）、ApprovalPolicyEvaluator（核准層級判斷，純邏輯）、
│                 StockLevelService（庫存標準量、活動、修改紀錄）、StockLevelSnapshot（建議叫貨量的計算，純邏輯）、
│                 GoodsReceiptService（收貨入庫）、ReportService（營運報表）、DapperReportService（每日營運快報的 Dapper 版本）、
│                 DailySummaryBuilder（快報的組裝，兩個版本共用）、
│                 TaipeiCalendar（台灣時間的週界）、ServiceResult（共用的業務結果型別）
├─ Models/        Store、AppUser、Ingredient、Product、RecipeItem、StockLog、ServeRecord、
│                 PurchaseOrder（含狀態轉換規則）、PurchaseOrderLine、StoreApprovalPolicy、SystemSetting、
│                 StockLevelCampaign（含品項）、StockLevelChangeLog、GoodsReceipt（收貨單，含實收與拒收）
├─ Dtos/          請求與回應 DTO、欄位驗證（含小數位數驗證 DecimalPlacesAttribute）
├─ Data/          AppDbContext（關聯、約束名稱、種子資料）、DbErrors（辨識約束違反）、
│                 UtcDateTimeConverter（讀出的時間一律標成 UTC）、StoreLock（門市層級的應用程式鎖）
└─ Migrations/    EF Core 資料庫遷移
tests/InventoryApi.Tests/
├─ DatabaseFixture.cs          測試資料庫的建立與清除（所有測試共用、依序執行）
├─ ApiFactory.cs               在記憶體中啟動整個 API，並提供以示範帳號登入的 HttpClient
├─ InventoryServiceTests.cs    出餐扣庫存的整合測試
├─ AuthorizationTests.cs       登入、Token、角色與門市隔離的整合測試
├─ ProductManagementTests.cs   商品、配方、食材單價的整合測試
├─ PurchaseOrderTests.cs       叫貨單的整合測試
├─ PurchaseOrderStateTests.cs  叫貨單狀態轉換的單元測試（不需要資料庫）
├─ PurchaseOrderServiceTests.cs 需要控制時間的叫貨單測試（固定時間的 TimeProvider）
├─ RaceConditionTests.cs       「先檢查、再寫入」之間被搶先的競態測試
├─ ApprovalPolicyEvaluatorTests.cs 核准層級判斷的單元測試（不需要資料庫）
├─ ApprovalPolicyTests.cs      核准規則、防拆單、系統設定的整合測試（含同時送出的併發測試）
├─ StoreLockTests.cs           門市鎖的逾時、隔離與釋放
├─ StockLevelTests.cs          庫存標準量、庫存活動、修改紀錄、叫貨提醒的整合測試
├─ StockLevelSnapshotTests.cs  建議叫貨量計算的單元測試（不需要資料庫）
├─ GoodsReceiptTests.cs        收貨入庫、拒收、短收結案的整合測試（含同時收貨的併發測試）
├─ ReportTests.cs              營運報表的整合測試（切日、快照、帳對得起來、權限）
├─ ChainReportTests.cs         連鎖總部報表的整合測試（門市比較、庫存價值、收貨稽核、拆單標記）
├─ ReportEngineConsistencyTests.cs EF Core 與 Dapper 版本的結果一致性測試
├─ PermissionTests.cs          權限清單與 API 實際權限的一致性測試
├─ TaipeiCalendarTests.cs      台灣時間換算的單元測試
└─ TestStores.cs、WeekBoundary.cs 建立獨立測試門市；避開週界的輔助工具
tests/InventoryApi.E2E/
├─ ApiServerFixture.cs         把 API 當成獨立程式啟動（真實埠號、InventoryDb_E2E 資料庫）
├─ BusinessFlowTests.cs        Playwright 端對端測試：9 個業務情境
├─ DemoWalkthroughTests.cs     畫面示範：看得見的瀏覽器、滑鼠游標一步步操作（設定 E2E_DEMO=1 才執行）
└─ Demo/console.html           畫面示範用的操作台頁面（只呼叫 API）
benchmarks/report-indexes/      報表索引的效能量測（灌入一年的資料、量測查詢與寫入，手動執行；results/ 是原始量測結果）
docs/
├─ local-testing.md           本地測試流程：密碼產生、設定、測試、畫面示範、常見問題
├─ technical-guide.md         技術說明：程式碼的作用、驗證方法、功能完整的證據（給技術主管與各階段工程師）
├─ phase2-purchasing-design.md 階段 2 設計文件
├─ review-checklist.md         Code Review 核心檢查清單（附名詞解釋）
└─ pull-requests/              各 PR 的說明（背景、設計決策、驗證方式、Code Review 紀錄）
```

## 相關專案

- [前端：React 19 + TypeScript](https://github.com/AtayalLin/restaurant-inventory-system-React)（[線上 Demo](https://atayallin.github.io/restaurant-inventory-system-React/)）
- [後端：Spring Boot 3.5 + MySQL](https://github.com/AtayalLin/restaurant-inventory-system-api)