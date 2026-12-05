# 階段 2 設計文件：叫貨、進貨與報表

> **狀態**：設計完成，開發中（進度見[第 10 節](#10-開發計畫與進度)）
> **最後更新**：2026-12-05
> **前置**：階段 1（JWT 登入、角色權限、多門市資料隔離）

---

## 一分鐘摘要

這是一套多門市餐飲進銷存系統（ASP.NET Core 10 + EF Core + SQL Server）。階段 2 補上「**叫貨 → 核准 → 收貨入庫 → 報表**」的完整流程，重點有四個：

1. **核准權限可以設定，不寫死在程式裡**：老闆（總部）替各分店設定核准規則（金額上限，可另設活動期間規則，並能一次套用到多家門市）。店長在規則內自行核准，超出規則自動轉給老闆；庫存數量由店長自己維護。
2. **權限與流程有業界依據**：商品管理、收貨分工、核准門檻、超收容差等規則，都對照過 Toast、Square、Oracle、Restaurant365 等系統的做法和餐飲業的內部控制原則（見[第 8 節](#8-與業界做法的對照)）。
3. **併發情境下資料仍然正確**：同時收貨不會重複入庫，同時核准與取消只有一方成功，收貨和出餐同時改庫存也不會算錯。每一種情境都有整合測試驗證。
4. **同一支報表用 EF Core 和原生 SQL（Dapper）各寫一次**，並附上加索引前後的執行計畫比較。

---

## 設計原則：大型連鎖與中小型餐廳都能使用

這套系統的目標是**同一套程式，大型連鎖與中小型餐廳都能使用，並能依需求調整**。所以每個功能都依照以下原則設計：

| 原則 | 做法 |
|---|---|
| **參考業界標準** | 每條業務規則都先查連鎖餐飲系統（Restaurant365、Toast、Supy、Oracle 等）與內部控制的做法，在第 8 節與各 PR 說明附上出處。查到的若只是廠商的介紹文章，會標明是「常見模式」 |
| **流程用規則設定，不寫死角色流程** | 例如核准：大型連鎖用「規則內店長核准、超出轉總部」；單店的小餐廳不設規則，或由老闆直接處理。同一套程式，靠設定切換 |
| **給小店合理的預設值** | 沒設定的地方要有安全、能直接上手的預設值，小餐廳不必先學會整套連鎖流程才能使用 |
| **總部與門市的分工以業界為準** | 業界常見的分工：「數量」交給門市（店長最清楚要囤多少），「金額」由總部控管（花多少錢由總部決定）。見 3.2、3.6 節 |

---

## 1. 要解決的業務問題

| 現況 | 問題 |
|---|---|
| 庫存只會因「出餐」減少，沒有補貨流程 | 店長只能直接改庫存數字，沒有紀錄，也沒有人把關 |
| 所有門市用同一套核准標準 | 大型連鎖若每張單都要老闆核准，流程卡死；若都不用核准，又失去控管。分店辦活動時，叫貨量本來就會暴增 |
| 供應商常分批送貨、缺貨或多送 | 「一張單一次入庫」的模型無法反映實際情況，帳上庫存和實際不符 |
| 出餐只記錄「扣了哪些食材」 | 無法統計「每天賣了幾份什麼」 |
| 商品與配方只能透過種子資料建立 | 總部無法統一菜單；分店也無法配合在地活動調整售價或推出限定品項 |

**分工原則**：系統中的「老闆」角色代表**總部**。總部定標準（商品、標準配方、核准規則），不參與日常採購；店長在授權範圍內自主執行。

---

## 2. 角色與權限

| 操作 | 老闆 Owner | 店長 Manager | 員工 Staff |
|---|---|---|---|
| 商品與配方：查詢 | 所有門市 | 自己門市 | 自己門市 |
| 總部商品：建立、修改配方、刪除 | ✅ | ❌ | ❌ |
| 總部商品：調整門市售價、上下架 | ✅ | ✅ 自己門市 | ❌ |
| 店限定商品：新增、修改、刪除 | ✅ | ✅ 自己門市 | ❌ |
| 食材單價、最低訂購量是否強制：設定 | ✅ | ❌ 唯讀 | ❌ 看不到單價 |
| 總部管理的食材（見 3.5）：改名、改最低訂購量、刪除 | ✅ | ❌ | ❌ |
| 核准規則：設定（可一次套用多家門市） | ✅ | 唯讀（自己門市） | ❌ |
| 安全庫存、最大庫存量（可設定活動期間） | ✅ | ✅ 自己門市（留修改紀錄） | ❌ |
| 叫貨單：查看 | 所有門市 | 自己門市 | 自己門市（**看不到單價與金額**） |
| 叫貨單：建立、修改 | ✅ 系統設定開啟時（預設開啟；建立後直接核准，見 3.7） | ✅ 自己門市 | ❌ |
| 系統設定（見 3.7） | ✅ | ❌ | ❌ |
| 叫貨單：取消 | ✅ | ✅ 自己門市 | ❌ |
| 叫貨單：核准 | ✅ 所有單據 | 只限**規則內**的單據（PR 2-3；PR 2-2 只有老闆能核准） | ❌ |
| 收貨入庫 | ✅ 系統設定開啟時（預設開啟，PR 2-4） | ✅ | ✅（現場驗收） |
| 短收結案 | ✅ | ✅ | ❌ |
| 報表：出餐量、食材消耗 | 所有門市 | 自己門市 | ❌ |
| 報表：低庫存清單 | 所有門市 | 自己門市 | 自己門市 |

沿用階段 1 的原則：**門市一律從 Token 取得，不信任前端傳入的值**。存取他店資料一律回 404，不讓對方知道資料是否存在。

**權限清單（PR 2-8）**：上表的分工整理成 22 項權限（例如 `purchaseOrders.approve`、`reports.chain`），登入與 `GET /api/auth/me` 回傳給前端，前端依此決定顯示哪些區塊與按鈕；老闆的「建單、收貨」跟著系統設定。權限分到「哪一類資料」：總部的食材與商品、超出規則的叫貨單各有獨立的權限，所以清單說可以的操作，API 一定允許。真正的檢查仍在每支 API，兩者由 132 個探測測試保持一致（完整對照見 [PR 2-8 說明](pull-requests/2-8-role-based-ui.md)）。

**兩條內部控制原則**：

- **下單的人不能改核准門檻**：店長對核准規則只能唯讀，否則門檻形同虛設。核准金額以**食材單價**計算，所以單價也只能由老闆設定（PR 2-1 已實作）。
- **下單和收貨盡量由不同人負責**：員工可以收貨，但不能建單。小店人手不足時，店長可以收自己建的單，系統不阻擋，但會在收貨單上標記「下單與收貨為同一人」（下單者＝建立或最後修改叫貨單的人，PR 2-4），方便事後稽核。

---

## 3. 業務規則

### 3.1 叫貨單狀態

```mermaid
stateDiagram-v2
    state "待核准 Pending" as Pending
    state "已核准 Approved" as Approved
    state "部分到貨 PartiallyReceived" as Partial
    state "已到齊 Received" as Received
    state "短收結案 Closed" as Closed
    state "已取消 Cancelled" as Cancelled

    [*] --> Pending : 店長建立
    Pending --> Pending : 修改
    Pending --> Approved : 店長核准（規則內）／老闆核准
    Approved --> Pending : 修改（需要重新核准）
    Pending --> Cancelled : 取消
    Approved --> Cancelled : 取消（尚未收貨）
    Approved --> Partial : 收貨，但未到齊
    Approved --> Received : 收貨，全部到齊
    Partial --> Partial : 再次收貨，仍未到齊
    Partial --> Received : 再次收貨，全部到齊
    Approved --> Closed : 結案（需填原因；必須已有收貨紀錄，例如整批拒收）
    Partial --> Closed : 結案（需填原因）
```

- 不允許的轉換一律回 **409 Conflict**，並說明目前狀態，例如「已到齊的叫貨單不能取消」。
- **有貨入庫後就不能取消**，只能結案。因為庫存已經加上去，取消會造成帳實不符。
- **結案是永久的**，結案後不能再收貨；未到的數量也不再視為在途。這是參考 Oracle 餐飲後台的做法。
- **結案與取消要分得出來**（PR 2-4）：已核准、一項都還沒收過的單要用**取消**；結案代表「收過一部分（或整批拒收），剩下的不會再來」。反過來，**已有收貨紀錄的單不能修改或取消**（整批拒收時狀態仍是已核准，要另外檢查），只能結案。
- **修改**（業界主流做法：HotSchedules、Precoro、NetSuite）：待核准的單可以直接修改；已核准的單修改後**退回待核准**、清除核准紀錄，需要重新核准；開始收貨後就不能修改。品項整份取代，單價重新取當下的值。
- **核准必須帶版本號**：老闆核准的必須是他看到的內容。若期間店長改了數量，核准會得到 409，老闆要重新檢視後再核准。
- **核准時重新檢查「強制最低訂購量」**：總部可能在建單之後才改成強制，核准後就會送給供應商。違反時回 409（請求本身沒錯，是單據目前的內容不符合後來改變的規則；建單時違反則是輸入錯誤，回 400）。
- 狀態轉換規則集中寫在 `PurchaseOrder` 的方法裡，不散落在 Controller，不需要資料庫就能單元測試（`PurchaseOrderStateTests`，涵蓋每一條允許與不允許的轉換）。

### 3.2 核准規則

**分工原則（2026-12-01 定案，參考業界常見做法）**：核准只看**金額**，由老闆（總部）控管；**數量**（要囤多少）交給店長維護（見 3.6）。店長即使把最大庫存量調得很高，叫貨金額超過上限時，仍然要老闆核准。

老闆替門市設定規則（`StoreApprovalPolicy`）：

| 欄位 | 意義 | 範例 |
|---|---|---|
| `MaxOrderAmount` | 單張叫貨單的金額上限：上限以內店長自己核准，超過轉給老闆 | 5,000 元 |
| `MaxWeeklyAmount`（選填） | 每週累計上限：本週「店長可核准」的單據金額加上這張單，超過就轉給老闆（防拆單，見下方）。不設定就只看單張上限 | 20,000 元 |
| `OverReceiptTolerancePercent` | 超收容差（見 3.3） | 5% |
| `StartDate`、`EndDate` | 都是空值代表**平常規則**；有日期代表**活動規則**，到期自動不再套用 | 12/1～12/31 |

**活動規則可以一次套用到多家門市**：例如台北推出限定餐點，老闆一次選取台北的所有門市，建立「12/1～12/31 金額上限 12,000 元」的活動規則，再通知店長即可。活動結束後自動恢復平常規則，不需要排程，也不會有人忘記改回來。

**判斷流程**（`ApprovalPolicyEvaluator`，不需要資料庫的純邏輯，可以直接做單元測試）：

1. 找出**建單當天**（台灣時間）有效的規則：活動規則優先，沒有活動規則才用平常規則。
2. 檢查金額：Σ（數量 × 建單時的食材單價）是否在金額上限內。用精確值判斷，不用四捨五入後的顯示金額。
3. 有設每週累計上限時：本週（台灣時間週一到週日）**送出**、層級為「店長可核准」、未取消的其他單據金額，**包含還沒核准的單**，加上這張單，是否在上限內（PR 2-3 實作時修正，原因見下方「實作時的修正」）。老闆建立或修改的單已經經過把關，不計入。
4. 叫貨單裡有**單價為 0**（總部尚未設定單價）的食材 → 需要老闆核准。否則店長新增一個食材（單價預設 0），叫貨金額永遠是 0，可以繞過金額上限。
5. 全部符合 → 店長可以核准。任一項不符 → 需要老闆核准，並記錄原因，例如「金額 8,200 元超過上限 5,000 元」。
6. **門市沒有設定任何規則 → 一律需要老闆核准**（安全的預設值）。

**設計重點**：

- **判斷結果在送出（建立或修改）時就固定下來**，並記錄套用的是哪一條規則與理由。老闆事後改規則或刪除規則，不會讓已送出的單據結果改變，稽核時查得到依據（業界的核准系統，例如 Coupa，也是在送出時決定核准路線）。
- **單價在建單時複製一份到叫貨單上**。食材日後漲價，不會改變歷史單據的金額。
- **同一家門市的活動規則期間不可重疊**，否則系統無法判斷要套用哪一條。
- 核准規則只有老闆能設定，店長唯讀：下單的人不能改自己的核准門檻。
- **規則採軟刪除**：刪除只記錄刪除時間與操作者，資料保留。叫貨單上記錄的「套用的規則」一直查得到，刪除也不會改變任何叫貨單的版本號。
- **修改是整份取代，單張上限與超收容差修改時必填**：漏送不會被悄悄當成 0。刪除時以 HTTP 標準的 `If-Match` 標頭帶入版本號。

**實作時的修正（PR 2-3，Code Review 發現）**：

| 原本的設計 | 問題 | 修正 |
|---|---|---|
| 週累計只算「已核准」的單 | 店長先一次建好幾張小單，建立時累計都是 0，全部判定為店長可核准 | 改為**包含待核准的單**，在建單時就能判斷 |
| 週累計以「建單時間」歸週 | 週日建幾張 1 元的單、週一再改成大金額，修改時其他單都算上週 | 改用「**最後送出時間**」（`SubmittedAt`，修改等於重新送出），並建立索引 |
| 先查累計、再寫入 | 兩張單**同時送出**，都讀到相同的累計，一起繞過上限 | 以**門市鎖**（`StoreLock`，SQL Server 的 `sp_getapplock`）讓同一門市的送單依序判斷；規則的增改刪也用同一把鎖 |
| 活動期間重疊只在程式檢查 | 兩條重疊的規則同時建立，都檢查不到對方 | 同上，在門市鎖內檢查；挑選有效規則時也固定排序 |

**防拆單（2026-12-01 定案）**：只有單張金額上限的話，店長可以把一張 15,000 元的單拆成 3 張 5,000 元，全部自己核准。參考業界做法，分成事前與事後兩道：

| | 做法 | 依據 |
|---|---|---|
| **事前** | 每週累計上限（上方第 3 步）：期間內的自核金額加總後超過上限，就轉給老闆 | 各店採購預算在下單時檢查（Supy、MarketMan）；公部門把期間內的採購金額加總後再和門檻比較 |
| **事後** | PR 2-5 報表標記「同一食材 7 天內有多張店長自核的單，合計超過單張上限」，給老闆檢視，不阻擋 | Coupa：監控拆單，讓自行核准值得信任；被判定為拆單的單據審查順序往前排 |

### 3.7 系統設定：讓不同規模的餐廳客製化（2026-12-01 定案）

同一套程式要讓大型連鎖和小餐廳都能用，有些規則不能寫死，改成**系統設定**（只有老闆能修改）。第一個設定是：

| 設定 | 預設 | 開啟時 | 關閉時（大型連鎖） |
|---|---|---|---|
| `OwnerCanCreatePurchaseOrders`：老闆可以建叫貨單 | **開啟** | 老闆可以建單，**建立後直接視為已核准**（老闆本身就是核准者），等於直接向供應商下單 | 只有店長能建單，老闆負責定規則與核准 |

- **為什麼預設開啟**：單店的小餐廳通常是老闆兼店長，直接向供應商下單；業界的核准流程主要是為多店連鎖設計的（小店常用 Choco、Square Order Guide 這類工具直接向各供應商下單）。預設開啟，小店不用改任何設定就能使用。
- **大型連鎖**：關閉這個設定，總部只定規則、核准，不參與日常採購（PR 2-2 原本的行為）。
- 之後需要依規模切換的規則，都放在這裡（例如是否要求收貨單由不同人負責）。

### 3.3 收貨規則

| 情況 | 處理方式 |
|---|---|
| 部分到貨 | 叫貨單保持開啟，可以多次收貨，每次產生一張收貨單（`GoodsReceipt`）；只需列出這次到貨的品項 |
| 供應商確定缺貨 | 店長或老闆「結案」，必須填寫短收原因 |
| 超收 | 每一項累計實收 ≤ 叫貨數量 ×（1 + 容差%）。容差預設 0%（不允許超收），超過就回 **422**，並列出每一項最多可收多少 |
| 超收容差從哪裡來（PR 2-4 定案） | **送出叫貨單時**從當天有效的核准規則複製到單上，收貨時用單上的值；老闆事後改規則不影響已送出的單。業界做法：Oracle 在建立叫貨單時把容差帶到單上，單上的值優先於門市設定 |
| 品質不符（PR 2-4 定案） | 每一項分成**實收**（入庫）與**拒收**（不入庫、必須填原因）。拒收的量不算已收，叫貨單保持開啟，供應商可以補送；不補就結案。業界做法：HotSchedules 每一項都記錄收下或拒收與原因，之後向供應商要求折讓時有依據（退貨單與折讓列為後續功能） |
| 下單與收貨為同一人 | 允許，但在收貨單上標記，供事後稽核（見第 2 節） |
| 誰可以收貨（PR 2-4） | 員工、店長；老闆在系統設定「老闆可以建單」開啟時也可以（小餐廳的老闆叫貨也收貨），關閉時回 403 |
| 重複送出 | 收貨必須帶叫貨單的版本號：連按兩次或兩人同時收貨，只會入庫一次，後到的回 409 |

每次收貨都在**同一個資料庫交易**中完成：增加食材庫存、寫入庫存異動紀錄（類型＝進貨，並連到收貨單）、更新叫貨單的已收數量和狀態。

**庫存以單一 UPDATE 原子地加上去**（`Stock = Stock + 實收`），而不是「讀出 → 相加 → 寫回」：收貨的同時廚房可能正在出餐扣庫存，讀出再寫回會把對方扣掉的量蓋掉（遺失更新）。依食材 Id 由小到大更新，與出餐的加鎖順序一致，避免死結。

### 3.4 商品管理

商品分成兩種來源（`Product.Source`）：

| 來源 | 誰建立 | 店長可以做什麼 |
|---|---|---|
| **總部商品** | 老闆替指定門市建立 | 調整門市售價、上下架；**不能改配方**，確保各店份量一致，食材成本才能跨店比較 |
| **店限定商品** | 店長 | 完整管理，包含配方（例如配合在地活動推出的品項） |

- **下架的商品不能出餐**（出餐 API 回 404），但仍保留在報表裡。
- **已有出餐紀錄的商品不能刪除**（回 409），只能下架，避免報表資料斷掉。這和階段 1「配方使用中的食材不可刪除」是同一個原則。
- 配方裡的食材必須屬於同一家門市。
- **售價只在建立時設定，之後一律透過「門市設定」調整**。修改商品（PUT）只改名稱和配方，老闆調整總部商品的配方時，不會蓋掉店長設定的門市售價。
- **修改商品要帶版本號**（樂觀鎖，與食材相同）：兩人同時編輯時，後送出的人會得到 409，不會把別人的修改整份蓋掉。只改配方時也會更新商品的版本號，因為配方是商品的一部分。
- **食材的單位建立後不可修改**（老闆也一樣）：把 g 改成 kg，既有的庫存數字、配方用量、單價的意義會全部悄悄改變。要換單位就新增一個食材。

### 3.5 最低訂購量與總部管理的食材（PR 2-2）

**最低訂購量**：各供應商規定不同，所以由總部逐項設定（業界做法：Restaurant365、HotSchedules、SAP 都可以依供應商設定）。

| 設定 | 叫貨數量低於最低訂購量時 |
|---|---|
| **強制**（`EnforceMinOrderQty = true`） | 建單、修改回 400，核准回 409；錯誤訊息列出所有不足的品項 |
| **只提醒**（預設） | 照樣建立，回應的 `warnings` 列出提醒。只有還能修改的單（待核准、已核准）才提醒，已取消的舊單不顯示 |

**總部管理的食材**＝總部設定過單價或強制最低訂購量的食材。店長無法設定這兩項，所以只可能是總部設的。

| 操作 | 總部管理的食材 | 店長自己建的食材（單價 0、不強制） |
|---|---|---|
| 店長修改庫存、安全庫存 | ✅ | ✅ |
| 店長改名、改最低訂購量 | ❌ 403 | ✅ |
| 店長刪除 | ❌ 403 | ✅（沒被配方或叫貨單使用時） |

如果店長能刪除或改名，就能「把舊的刪掉或改名，再新增一個同名的」，新食材沒有總部的設定，強制規則和單價就失效了。

### 3.6 庫存標準量：由門市維護（2026-12-01 定案）

業界常見做法是由**門市**（店長、廚房經理）維護庫存標準量，並依季節、節日、促銷活動調整；每家店的標準量各自不同，生意好的店設高一點（altametrics、UpMenu、Toast 的指南）。

| 欄位 | 誰設定 | 用途 |
|---|---|---|
| **安全庫存**（已有） | 店長 | 低於這個量時提醒叫貨（低庫存清單） |
| **最大庫存量**（新增） | 店長 | 建議叫貨量＝最大庫存量 − 現有庫存 − 在途數量；叫貨後若會超過，**只提醒、不阻擋** |

- **可以設定期間**：店長為活動設定「12/1～12/31 最大庫存量 8000g」，期間內套用，到期自動回復平常值。
- **每次修改都留紀錄**：誰、什麼時候、從多少改成多少，老闆可以查看。
- **不影響核准**：核准只看金額（3.2），店長調整數量不會放寬自己的核准門檻。

**PR 2-3b 實作細節（2026-12-02 定案）**：

| 項目 | 做法 | 理由與依據 |
|---|---|---|
| 最大庫存量 | 食材加上 `MaxStockQty`，**0＝未設定**（與最低訂購量相同的慣例）；有設定時不可小於安全庫存 | 既有食材回填為 0，不會突然出現建議量或提醒 |
| 活動期間調整哪些值 | **安全庫存與最大庫存量都可以調整** | 只提高最大庫存量的話，活動期間的低庫存提醒會太晚出現，來不及補貨（Toast、Unleashed：節日與活動期間要提高備貨，同時保留安全庫存） |
| 活動的設定方式 | **一個活動包含多項食材**（`StockLevelCampaign` ＋ 品項），一個活動屬於一家門市；同一項食材的活動期間不可重疊 | 實際的活動通常同時影響好幾項食材，設定一次就好；與核准規則的活動規則相同的操作方式 |
| 未到貨數量 | **所有未結的單**（待核准、已核准、部分到貨的未到數量）都扣掉；回應中「待核准」與「已核准在途」分開顯示 | Oracle 的最大最小量規劃把請購單（相當於待核准）也算進已叫數量，避免重複叫貨；Crunchtime 只算已送出的單。分開顯示，店長看得出哪些已經送給供應商 |
| 超收 | 實收大於叫貨量的品項，未到貨數量算 0 | 不能變成負數，抵掉其他單的在途量（PR 2-4 的超收容差會遇到） |
| 叫貨時的提醒 | 預估庫存＝現有庫存＋所有未結的單還沒到的數量（已包含這張單），超過今天有效的最大庫存量就提醒，**照樣建立** | 業界的做法是超出標準量時跳警告（HotSchedules）；只在建立與修改的當下計算 |
| 修改紀錄 | 新增食材、修改平常值、活動的新增修改刪除都留紀錄；食材名稱、活動名稱與期間另外存一份 | 食材或活動刪除後紀錄仍然看得懂；新增時也留紀錄，避免「刪掉再用同名重建」後查不到是誰設定的 |
| 刪除活動 | 真的刪除（不是軟刪除），需帶 `If-Match` | 沒有其他單據指向活動，刪除前的內容已寫進修改紀錄 |

業界查證的結果（誠實說明）：「依日期區間設定標準量」與「標準量修改紀錄」都沒有找到廠商的功能文件，屬於指南中的常見建議；「建議叫貨量扣除已叫未到的量」只有 Oracle、Crunchtime 的文件明確寫出，而且都沒有逐一列出單據狀態，上表是依各家用詞對應到本系統的狀態。

### 3.8 報表規劃（2026-12-03 定案，PR 2-5、2-5b）

**業界常用的報表**（調查 Toast、Square、Restaurant365、MarketMan、iCHEF 的文件與指南；多數是廠商部落格，成本率目標值只能當參考）：

| 頻率 | 報表 | 本系統 |
|---|---|---|
| 每天 | 營運快報（Flash report）：當天營業額、成本率，和上週同一天比較 | ✅ PR 2-5 每日營運快報 |
| 每週 | 商品銷售排行（product mix），搭配每項商品的毛利 | ✅ PR 2-5 商品銷售排行 |
| 每週 | 食材成本率、理論用量 vs 實際用量 | ✅ PR 2-5 食材消耗（理論用量）；實際用量需要盤點 → 後續 |
| 每週 | 進貨報表、單價變動、損耗 | PR 2-5b 進貨與收貨稽核；單價變動需要供應商資料表、損耗需要損耗登記 → 後續 |
| 每月 | 損益表、主要成本（食材＋人事） | 需要會計與排班薪資資料 → 後續 |
| 連鎖 | 門市比較（同一套指標並排，成本率搭配營業額規模） | PR 2-5b |

**PR 2-5（小店每天用的報表）**

| 報表 | 內容 | 誰可以看 |
|---|---|---|
| 每日營運快報 `daily-summary` | 每天的出餐份數、營業額、食材成本、成本率、進貨金額，和上週同一天比較；期間內沒有營業的日子也列出 | 老闆、店長 |
| 商品銷售排行 `product-sales` | 每項商品的份數、營業額、食材成本、成本率、毛利、營業額占比，依營業額排序 | 老闆、店長 |
| 食材消耗 `consumption` | 每項食材的理論用量（出餐依配方扣的量）、進貨量、手動調整量、理論成本；**進貨 − 用量 ＋ 調整 ＝ 庫存變化** | 老闆、店長 |
| 低庫存清單 `low-stock` | 低於今天有效的安全庫存的食材，附上建議叫貨量與未到貨數量（只有數量） | 所有角色 |

**共同規則**：

- 期間以**台灣日期**計算，頭尾都包含，最多 366 天，日期介於 2000～2100 年
- **營業額與成本用「當時」的值**：出餐紀錄存下當時的售價與每份成本；庫存異動紀錄存下當時的單價（出餐是食材當時的單價，進貨是叫貨單上的單價）。之後改價或食材漲價，過去的報表不會跟著變，而且商品銷售排行的食材成本與食材消耗的理論成本**用同一個基準，兩份報表對得起來**
- **手動調整庫存也留下異動紀錄**（類型「調整」，包含建立食材時的期初庫存），食材消耗報表才對得起帳
- 金額先加總精確值，輸出時才四捨五入到小數 2 位；百分比四捨五入到小數 1 位；分母為 0 時回傳 null（不會除以 0）
- 店長、員工只看得到自己門市；老闆可以指定門市，不指定＝全部門市的合計
- **已有出餐或進貨紀錄的食材不能刪除**（與「有出餐紀錄的商品不能刪除」相同的原則）；只有期初庫存與手動調整紀錄的食材（例如建錯的）可以刪除，調整紀錄跟著一起刪除

**PR 2-5b（連鎖總部用的報表）**：都有金額，限老闆與店長（店長只看自己門市）

| 報表 | 內容 |
|---|---|
| 門市比較 `store-comparison` | 每家店一列：份數、營業額、食材成本率、進貨金額、庫存價值、未設定單價的食材數、拒收次數（營業額一起列出：成本率要搭配營業額規模看） |
| 庫存價值 `inventory-valuation` | 每項食材的庫存 × 目前單價，依價值排序，附合計與「未設定單價的品項數」（只能算現在的價值） |
| 收貨稽核 `receipt-audit` | 拒收明細（原因、拒收金額＝拒收數量 × 叫貨單價）、下單與收貨為同一人的收貨單；各最多 500 筆，超過時標記截斷 |
| 拆單標記 `split-order-flags` | 3.2 節的「事後」那一道（見下方） |

**拆單標記的規則**（PR 2-5b 定案，Code Review 修正過兩次）：

- 只看「店長層級、由店長核准」的單；**核准者的角色用核准當時記下的值**（`ApprovedByRole`），之後升降職不影響
- 上限用**送出時固定在單上的單張上限**（`ApprovalMaxOrderAmount`），規則之後被修改不影響
- **每一張單都是一個 7 天視窗的起點**：視窗內有兩張以上、這項食材的金額合計超過上限就標記；完全包含在前一個已標記視窗裡的不重複列出
- **分組結果不受查詢期間影響**：前後各多查 7 天，列出和期間有交集的視窗；跨月的拆單在兩個月的報表都看得到，而且是同一組
- 短收結案的單只算實收（與每週累計相同的口徑）
- 「整張單拆成幾張」（每張含多種食材）由事前的每週累計上限擋下；這裡專門找「同一項食材的大量叫貨被拆開」，兩者互補

---

## 4. 資料模型

```mermaid
erDiagram
    Store ||--o{ Ingredient : "擁有"
    Store ||--o{ Product : "擁有"
    Store ||--o{ StoreApprovalPolicy : "設定"
    Store ||--o{ PurchaseOrder : "叫貨"
    Product ||--o{ RecipeItem : "配方"
    Ingredient ||--o{ RecipeItem : "被使用"
    PurchaseOrder ||--|{ PurchaseOrderLine : "包含"
    Ingredient ||--o{ PurchaseOrderLine : "被叫貨"
    PurchaseOrder ||--o{ GoodsReceipt : "分次收貨"
    GoodsReceipt ||--|{ GoodsReceiptLine : "包含"
    Ingredient ||--o{ GoodsReceiptLine : "被收貨"
    GoodsReceipt ||--o{ StockLog : "進貨異動"
    Ingredient ||--o{ StockLog : "異動"
    Product ||--o{ ServeRecord : "出餐"
```

| 資料表 | 新增或變更 | 說明 |
|---|---|---|
| `Ingredient` | 加 `UnitCost`（小數 4 位）、`EnforceMinOrderQty`（PR 2-2） | 計算叫貨金額；最低訂購量是否強制；兩者都只有老闆能設定 |
| `Product` | 加 `Source`、`IsActive`、`RowVersion` | 總部商品或店限定商品；上下架；樂觀鎖 |
| `StoreApprovalPolicy` | 新增（PR 2-3） | 核准規則：金額上限、超收容差、活動期間。一次套用多家門市時，每家門市各存一筆，之後可以個別調整，見 3.2 |
| `Ingredient.MaxStockQty`、`StockLevelCampaign`、`StockLevelCampaignItem`、`StockLevelChangeLog` | 新增（PR 2-3b） | 最大庫存量（0＝未設定）；庫存活動與活動中各食材的標準量；修改紀錄（食材或活動刪除後外鍵設為 null，名稱另存一份）。見 3.6 |
| `PurchaseOrder` | 新增（PR 2-2） | 狀態、備註、建立／最後修改／核准／取消的操作者與時間、取消原因、`RowVersion`。核准層級與套用的規則在 PR 2-3 加入 |
| `PurchaseOrderLine` | 新增（PR 2-2） | 叫貨數量、累計實收數量、建單（或修改）當下的單價；同一張單同一食材只能出現一次；叫貨量必須大於 0（CHECK 約束） |
| `GoodsReceipt`、`GoodsReceiptLine` | 新增（PR 2-4） | 每次收貨的人、時間、備註；是否與下單者為同一人；每一項的實收、拒收數量與拒收原因（CHECK：不可為負、不可都是 0、有拒收就要有原因） |
| `PurchaseOrder` 的收貨欄位 | 新增（PR 2-4） | `OverReceiptTolerancePercent`（送出時固定的超收容差）；結案的操作者、時間與原因 |
| `PurchaseOrder` 的核准快照 | 新增（PR 2-5b） | `ApprovedByRole`（核准者當時的角色，CHECK：Owner／Manager／null）、`ApprovalMaxOrderAmount`（送出時套用規則的單張上限；老闆的單為 null） |
| `StockLog` | 加 `Type`、`GoodsReceiptId`（PR 2-4）；加 `UnitCost`、類型「調整」（PR 2-5） | 區分出餐、進貨、手動調整；進貨時連到收貨單；`UnitCost` 是異動當時的單價。`IngredientId` 的外鍵仍未補上（見第 11 節） |
| `ServeRecord` | 新增（PR 2-1）；加 `UnitPrice`、`UnitCost`（PR 2-5） | 每次出餐的商品、份數、門市、時間，以及當時的售價與每份成本（`decimal(28,6)`）；有紀錄的商品不能刪除 |

所有時間都存 UTC，報表以**台灣時間（UTC+8）**切日。讀取時一律標成 UTC（`UtcDateTimeConverter`，全域套用），API 輸出的時間都帶結尾的「Z」，前端才不會當成本地時間、差 8 小時。

---

## 5. API 一覽

| 方法與路徑 | 用途 |
|---|---|
| `POST /api/auth/login`、`GET /api/auth/me` | 回應加上 `permissions`：這個人能做什麼（PR 2-8）。`/me` 依**目前的**系統設定計算，老闆改設定後不用重新登入 |
| `GET`、`POST /api/products`；`GET`、`PUT`、`DELETE /api/products/{id}` | 商品與配方管理（可修改的範圍依角色和商品來源決定；PUT 需帶 `rowVersion`） |
| `PATCH /api/products/{id}/store-settings` | 調整門市售價、上下架（只改指定欄位，不需版本號） |
| `GET`、`POST /api/approval-policies`；`PUT`、`DELETE /api/approval-policies/{id}` | 核准規則（PR 2-3）：老闆設定，POST 可以一次套用多家門市（`storeIds`）；店長只能查看自己門市；PUT 需帶 `rowVersion`、DELETE 以 `If-Match` 標頭帶版本號 |
| `GET`、`PUT /api/settings` | 系統設定（PR 2-3）：所有登入者可以查看，只有老闆能修改 |
| `GET /api/ingredients`、`GET /api/ingredients/{id}` | 食材回應加上 `maxStockQty`（平常值）、`stockLevel`（今天有效的標準量與套用中的活動）、`pendingQty`、`inTransitQty`、`suggestedOrderQty`、`belowSafetyStock`（PR 2-3b） |
| `GET`、`POST /api/stock-level-campaigns`；`GET`、`PUT`、`DELETE /api/stock-level-campaigns/{id}` | 庫存活動（PR 2-3b）：老闆與店長（自己門市）管理；列表預設只列出還沒結束的活動（`includeEnded`、`storeId`、`take`）；PUT 需帶 `rowVersion`、DELETE 以 `If-Match` 帶版本號 |
| `GET /api/stock-level-history?ingredientId=&take=` | 庫存標準量的修改紀錄（PR 2-3b）：老闆看全部、店長看自己門市 |
| `POST /api/purchase-orders` | 建立叫貨單（店長；系統設定允許時老闆也可以，需指定 `storeId`，建立後直接核准）；回應包含核准層級與理由（PR 2-3） |
| `PUT /api/purchase-orders/{id}` | 修改叫貨單（需帶 `rowVersion`）；重新判斷核准層級，已核准的單退回待核准；老闆修改則直接核准 |
| `GET /api/purchase-orders?status=&take=`、`GET /api/purchase-orders/{id}` | 查詢叫貨單（新的在前，預設 50 筆、最多 200 筆；含每一項的收貨進度） |
| `POST /api/purchase-orders/{id}/approve` | 核准（需帶 `rowVersion`）；店長只能核准「規則內」的單，超出規則回 403 並附上理由 |
| `POST /api/purchase-orders/{id}/cancel` | 取消（取消原因選填，可以不帶 body） |
| `POST /api/purchase-orders/{id}/receipts` | 收貨入庫（PR 2-4，可以多次呼叫；需帶叫貨單的 `rowVersion`；回應附上叫貨單收貨後的狀態與新版本號） |
| `GET /api/purchase-orders/{id}/receipts` | 這張單的收貨紀錄（PR 2-4；不含金額，員工也看得到） |
| `POST /api/purchase-orders/{id}/close` | 短收結案（PR 2-4；必須填原因；已核准但沒有任何收貨紀錄的單請改用取消） |
| `GET /api/reports/daily-summary?from=&to=&storeId=` | 每日營運快報（PR 2-5；老闆、店長） |
| `GET /api/reports/product-sales?from=&to=&storeId=` | 商品銷售排行（PR 2-5；老闆、店長） |
| `GET /api/reports/consumption?from=&to=&storeId=` | 食材消耗：理論用量、進貨量、調整量、理論成本（PR 2-5；老闆、店長） |
| `GET /api/reports/low-stock?storeId=` | 低於安全庫存的食材與建議叫貨量（PR 2-5；所有角色） |
| `GET /api/reports/store-comparison?from=&to=&storeId=` | 門市比較（PR 2-5b；老闆、店長） |
| `GET /api/reports/inventory-valuation?storeId=` | 庫存價值（PR 2-5b；老闆、店長） |
| `GET /api/reports/receipt-audit?from=&to=&storeId=` | 收貨稽核（PR 2-5b；老闆、店長） |
| `GET /api/reports/split-order-flags?from=&to=&storeId=` | 拆單標記（PR 2-5b；老闆、店長） |

錯誤格式沿用 ProblemDetails（`application/problem+json`）：400 輸入錯誤、401 未登入、403 無權限、404 不存在或屬於他店、409 狀態衝突、422 違反業務規則、428 刪除時沒帶版本號、503 同一門市正在處理相同的操作（等太久，請稍後再試）。

---

## 6. 一致性與併發處理

| 情境 | 風險 | 防護方式 |
|---|---|---|
| 店長連按兩次「收貨」，或兩人同時收貨 | 庫存加兩次 | 收貨必須帶叫貨單的版本號，並**強制更新叫貨單這一列**：第二次部分到貨時狀態不變、只有品項的已收數量變動（品項沒有版本號），不強制更新就兩邊都會寫入成功（PR 2-4，真的同時送出、重複 5 輪；拿掉強制更新時 3 次都失敗） |
| 一人核准、另一人同時取消 | 單據同時是核准又是取消 | 叫貨單 `RowVersion`，只有一方成功（PR 2-2 已實作並測試） |
| 老闆檢視後、按下核准前，店長改了數量 | 老闆核准了沒看過的內容 | 核准必須帶檢視時的版本號，不符回 409（PR 2-2） |
| 同一時間點、只改品項的修改 | 叫貨單列沒變動，版本號不前進，舊版本號仍能核准 | 修改時強制更新叫貨單列（PR 2-2，以固定時間的 `TimeProvider` 測試重現） |
| 店長同時送出好幾張單 | 都讀到相同的本週累計，一起繞過每週上限 | 門市鎖（`StoreLock`）讓同一門市的送單依序判斷（PR 2-3，以「真的同時送出、重複 5 輪」的測試重現，拿掉鎖時穩定失敗） |
| 老闆同時建立兩條期間重疊的活動規則 | 兩條都檢查不到對方，同一天有兩條規則 | 同上，在門市鎖內檢查重疊（PR 2-3） |
| 店長送單時，老闆剛好在改或刪規則 | 判斷讀到正要被改掉的舊規則 | 送單與規則的增改刪共用同一把門市鎖（PR 2-3） |
| 同時建立兩個包含同一項食材、期間重疊的庫存活動 | 兩個都檢查不到對方，同一天有兩組標準量 | 門市鎖（另一把：`stock-level`）內檢查重疊（PR 2-3b，真的同時送出、重複 5 輪；拿掉鎖時 3 次都失敗） |
| 建立活動時食材剛好被刪除；修改活動時活動剛好被刪除 | 外鍵或唯一索引違反變成 500 | 依約束名稱轉成 400／404（PR 2-3b，以攔截器重現） |
| 建單或修改食材後，計算提醒或標準量的查詢失敗 | 資料已寫入卻回 500，前端重送造成重複 | 食材的標準量在寫入**之前**算好；叫貨單的超量提醒失敗時記錄下來、照樣回傳成功（PR 2-3b） |
| 收貨和出餐同時修改同一項食材 | 庫存算錯 | 收貨以原子的 `Stock = Stock + 實收` 更新（PR 2-4，以攔截器重現；改成讀出再寫回時測試失敗）；出餐那一方沿用階段 1 的「衝突時最多重試 3 次」 |
| 兩筆收貨同時更新多項食材 | 死結 | 依食材 Id 由小到大更新（PR 2-4） |
| 收貨後庫存超過欄位上限 | 算術溢位變成 500 | 先檢查一次回 422；上限條件也寫在 UPDATE 裡，同時入庫時影響 0 筆就整筆回滾、回 422（PR 2-4） |
| 收貨寫到一半失敗 | 庫存加了，但叫貨單沒更新 | 收貨單、叫貨單、異動紀錄與庫存的 UPDATE 都在同一個交易內，全部成功或全部回滾（PR 2-4） |

---

## 7. 設計決策與取捨

| 決策 | 不採用的方案 | 理由 |
|---|---|---|
| 核准權限由資料（規則表）決定 | 寫死「只有老闆能核准」 | 連鎖規模下老闆會變成瓶頸；規則可以依門市、依活動期間調整 |
| 超出規則就轉給老闆，而不是拒絕建單 | 超出就拒絕 | 拒絕只會讓店長拆單規避，反而失去控管 |
| 建單時固定核准判斷和單價 | 核准時再即時計算 | 結果可以預期、可以稽核，不受事後改規則或漲價影響 |
| 沒有設定規則時，一律要老闆核准 | 沒有規則就不限制 | 設定遺漏時應該更嚴格，不應該更寬鬆 |
| 核准只看金額，數量交給店長（2026-12-01 改版） | 核准同時檢查「安全庫存 × N」的數量上限 | 店長本來就需要調整安全庫存，用它當核准上限，店長就能放寬自己的門檻。業界的分工是「數量歸門市、金額歸總部」 |
| 活動規則可以一次套用到多家門市 | 逐店設定 | 大型連鎖的區域活動（例如台北限定餐點），老闆設定一次就好 |
| 防拆單：每週累計上限（事前）＋報表標記（事後） | 只有單張上限／只做事後偵測 | 事前擋住大部分拆單；剩下的由報表標記給老闆看。週上限選填，小店不設也能用 |
| 「本週累計」的一致性用資料庫的應用程式鎖（`sp_getapplock`）保證 | 可序列化交易／寫入後再驗證 | 鎖的範圍只有「同一門市＋同一種操作」，其他門市不受影響；鎖綁在交易上，提交或回滾都會自動釋放，不會忘記解鎖 |
| 核准規則採軟刪除 | 真的刪除，叫貨單上的參照設為 null | 真的刪除會改變套用過它的叫貨單（版本號跟著變，正在檢視的人按核准會得到 409），也查不到當時的規則內容 |
| 送出後才改規則，不重新判斷已送出的單 | 核准時依當下的規則重新判斷 | 結果可以預期；規則一改，正在檢視的單不會突然變成不能核准。業界核准系統也是在送出時決定核准路線 |
| 庫存活動的期間調整安全庫存與最大庫存量兩者（PR 2-3b） | 只調整最大庫存量 | 只提高最大庫存量，活動期間的低庫存提醒會太晚出現 |
| 建議叫貨量扣除所有未結的單（含待核准），分開顯示（PR 2-3b） | 只扣已核准在途 | 避免重複叫貨（Oracle 把請購單也算進已叫數量）；分開顯示讓店長看得出哪些已送出 |
| 超過最大庫存量只提醒（PR 2-3b） | 超過就拒絕或轉給老闆 | 數量歸門市、金額歸總部：金額已由核准規則把關；拒絕只會讓店長先調高最大庫存量再叫貨 |
| 老闆可以建單是「系統設定」，預設開啟 | 寫死「老闆不能建單」 | 單店小餐廳的老闆就是叫貨的人；大型連鎖可以關閉 |
| 老闆建的單直接視為已核准 | 老闆建單後再自己按核准 | 老闆本身就是核准者，多按一次沒有控管意義，只是多一個步驟 |
| 總部商品的配方只有總部能改 | 店長全權管理商品 | 各店份量一致，食材成本才能跨店比較；店長仍可用店限定商品配合在地活動 |
| 建單與收貨是同一人時，只標記不阻擋 | 一律禁止 | 小店人手不足，硬性禁止會讓流程卡住；留下紀錄就能事後稽核 |
| 食材單價只能由老闆設定 | 店長也能維護單價 | 核准金額以單價計算，店長能改單價就能繞過核准上限 |
| 食材單位建立後不可修改 | 允許修改並換算 | 換算會牽動庫存、配方、單價和歷史紀錄，出錯的代價遠大於「新增一個食材」 |
| 修改商品（PUT）不改售價 | PUT 整筆覆寫 | 總部商品的售價屬於門市，老闆改配方時不能蓋掉 |
| 門市設定（PATCH）不要求版本號 | 一律要求版本號 | 只改單一欄位，不會蓋掉別人的修改；前端不必先取得最新版本號 |
| 資料庫約束違反只依「約束名稱」轉換成 4xx | 攔截所有資料庫錯誤 | 只處理預期中的競態；死結、逾時等錯誤照常往外拋，不會被誤報成錯誤的原因 |
| 已收貨的單據只能結案，不能取消 | 允許取消並回沖庫存 | 回沖會和期間內的出餐互相影響，帳務複雜且容易出錯 |
| 超收容差在送出時固定到叫貨單上（PR 2-4） | 收貨當天才查規則 | 業界做法（Oracle）；與核准判斷相同，老闆事後改規則不會改變已送出的單 |
| 拒收數量與原因分開記錄（PR 2-4） | 只記錄實收 | 之後向供應商要求折讓時有依據（HotSchedules）；拒收不算已收，供應商可以補送 |
| 拒收數量不設上限（PR 2-4） | 限制實收＋拒收不超過可收數量 | 供應商多送時，把多的拒收是正確的處理；設上限會擋下合理的情況 |
| 結案的單在本週累計中只算實收（每項最多算到叫貨量）（PR 2-4） | 仍算叫貨金額 | 沒送來的部分不會到貨，不應佔用店長的每週額度；容差內的超收不算，結案只會讓累計變低 |
| 老闆結案不受「老闆可以建單」設定限制（PR 2-4） | 與收貨相同受限 | 結案和取消一樣是管理決策；設定只限制老闆參與日常的叫貨與收貨 |
| 報表同時提供 EF Core 和 Dapper 寫法 | 只用一種 | 展示兩者的取捨：EF Core 型別安全、好維護；原生 SQL 能完全控制查詢，適合複雜報表 |
| Dapper 版本只負責「查資料」，組裝報表共用 `DailySummaryBuilder`（PR 2-6） | 兩個版本各自完整實作 | 一致性測試比較的就是兩種查詢寫法本身；補零、上週比較、四捨五入的規則只有一份 |
| Dapper 版本不開放成 API（PR 2-6） | 加上 `?engine=dapper` 參數 | 兩者結果相同，前端不需要選擇；用於對照、一致性測試與 PR 2-7 的執行計畫比較 |
| Dapper 送出的 SQL 盡量和 EF Core 一樣（PR 2-6） | 寫成萬用條件、用預設的參數型別 | 門市條件分成兩份 SQL、時間參數用 `datetime2`：否則兩邊的執行計畫本來就不同，PR 2-7 的比較會失真 |
| 報表索引用涵蓋索引（INCLUDE 報表要用的欄位）（PR 2-7） | 只建鍵欄位的索引 | 沒有 INCLUDE 時要逐筆回到資料表讀取（Key Lookup），SQL Server 常判斷掃描整張表比較便宜，索引根本沒用上 |
| 全部門市的食材消耗不另建 `StockLogs(CreatedAt)` 索引（PR 2-7） | 每支報表都完全涵蓋 | 庫存異動是最大的表、每次出餐都寫 3 筆；再多一個索引約 180 MB 並拖慢每次出餐，只為了老闆偶爾看的報表。實測仍比加索引前少 70% 的讀取 |
| 索引遷移用一般模式，不用 `ONLINE = ON`（PR 2-7） | 線上建立索引 | 線上建立只有 Enterprise／Developer 版支援，中小型餐廳常用的 Express／Standard 版會失敗；改為在部署步驟寫明離峰套用 |
| 權限清單由後端計算、回傳給前端（PR 2-8） | 前端依角色名稱自己判斷 | 角色規則只有一份（後端），不會前後端不一致；之後新增角色或調整分工，前端不用改（OWASP：角色與權限分開） |
| 權限分到「哪一類資料」：總部的食材與商品、超出規則的叫貨單各一項（PR 2-8） | 只分到功能（例如「管理商品」） | 只分到功能時，店長有「管理商品」卻改不了總部商品，前端會顯示按了才失敗的按鈕。清單的承諾是「說可以，API 一定允許」 |
| 權限清單與 API 用探測測試保持一致（PR 2-8） | 只靠 review 對照 | 每一項權限 × 三種身分 × 設定開／關實際呼叫 API；新增權限沒加探測時測試直接失敗 |
| 畫面依權限決定能不能顯示、依角色決定版面（PR 2-8） | 完全依權限排版／完全依角色 | 權限保證不會出現不能用的功能；角色讓三種身分的首頁一眼就分得出來（老闆儀表板、店長管理、店員現場作業） |
| 最低訂購量由總部逐項設定「強制」或「只提醒」 | 一律強制／一律只提醒 | 各供應商規定不同；業界系統都可依供應商設定 |
| 已核准的叫貨單修改後退回待核准 | 核准後不能修改／修改後維持已核准 | 業界主流做法；內容變了，原本的核准就不該有效 |
| 核准必須帶版本號 | 核准不需要版本號 | 老闆核准的必須是他看到的內容，否則店長可以在老闆核准前一刻改數量 |
| 取消不需要版本號 | 取消也要版本號 | 不論內容是什麼都可以取消；讀取到寫入之間的變動，仍由讀取時的版本號擋下 |
| 「總部管理的食材」以「有沒有單價或強制」判斷 | 另外記錄「這個值是誰設的」 | 店長無法設定這兩項，所以只可能是總部設的；之後加入供應商資料表時，再改成依供應商判斷 |
| 叫貨單列表限制筆數（預設 50、最多 200） | 不限筆數／完整分頁 | 單據會不斷累積；完整分頁和前端列表畫面一起在階段 3 處理 |

---

## 8. 與業界做法的對照

設計時查閱了餐飲 POS、進銷存與 ERP 系統的文件，以及餐飲業內部控制的資料：

| 設計 | 業界做法 | 本系統的取捨 |
|---|---|---|
| 總部定商品標準，店長在授權內調整 | Toast：總部建立品項，店長可以上下架既有品項，但不能新增品項。Square：總部可以開放分店改價格、加店限定品項。MarginEdge：配方要統一，各店份量才會一致 | 採用「總部商品＋店限定商品」，兼顧一致性和在地彈性 |
| 數量歸門市、金額歸總部 | 庫存標準量由門市人員（店長、廚房經理）維護，依季節、節日、促銷調整，各店不同（altametrics、UpMenu、Toast）。採購金額由總部依各店設定預算或金額門檻，超過要核准（Supy） | 店長維護安全庫存與最大庫存量；核准只看金額，由老闆設定 |
| 建議叫貨量 | 業界用「標準存量 − 現有庫存」計算建議叫貨量，超出時跳警告（HotSchedules） | 建議叫貨量＝最大庫存量 − 現有庫存 − 在途數量；超過只提醒，不阻擋 |
| 防拆單 | Coupa：拆單是把大需求拆成低於核准門檻的小單；監控拆單，讓自行核准值得信任。規則式偵測：同供應商、時間相近的單合併計算。公部門：期間內金額加總再比較門檻 | 每週累計上限（事前）＋報表標記（事後） |
| 小餐廳直接叫貨 | 小店常用 Choco、Square Order Guide 直接向各供應商下單；核准流程主要給多店連鎖（Supy） | 系統設定「老闆可以建單」預設開啟，老闆建的單直接核准 |
| 超收容差 % | Oracle 有超收容差設定，超過時可以選擇拒絕或警告，並能分層設定（叫貨單 > 品項 > 組織） | 第一版只做門市層級、超過就拒絕；品項層級列為後續 |
| 分次收貨、結案是永久的 | Oracle：還會補貨時不要結案；結案後不能再收。Dynamics 365：結案時取消未到的在途數量 | 照做 |
| 下單與收貨分開 | 內部控制的基本原則：下單、收貨、盤點不應該由同一人包辦；小型營運可以用紀錄和事後檢查作為補償 | 員工可以收貨；同一人時標記，不阻擋 |
| 分店提出、分層核准，下單者不能改門檻 | Supy：多數連鎖採 2～3 層核准（店內、區經理、財務或老闆），門檻只在下單者無法修改時才有效 | 第一版做兩層（店長、老闆）；區經理列為後續 |
| 員工看不到完整報表 | Toast、Lightspeed、Oracle Simphony：員工只看個人或班次報表，完整銷售報表限經理以上 | 員工只能看低庫存清單（營運資訊，不是財務資訊）；食材單價也不顯示給員工 |
| 單價由總部設定 | Restaurant365：連鎖各店向相同的核可供應商、以相同的議定價格採購，才能控制成本並集中議價 | 單價只能由老闆設定，店長唯讀 |
| 最低訂購量可設定強制或只提醒 | Restaurant365：不到最低量時顯示紅色提示，送出前要調整。HotSchedules：每個供應商可勾選是否阻擋。SAP、Dynamics 365：預設警告，可改成錯誤 | 總部逐項設定；預設只提醒 |
| 核准後修改要重新核准 | Foodics：核准前可修改。HotSchedules、Precoro、NetSuite、inFlow：核准後修改會退回待核准，重跑核准流程。Precoro：只有還沒收貨的部分可以改 | 待核准可直接改；已核准修改後退回待核准；開始收貨後不能改 |
| 依身分顯示不同的畫面（PR 2-8） | Toast：權限依職務指派，POS 首頁只顯示有權限的功能。Square：查看銷售報表是一項獨立權限，只看得到被指派的門市。Oso／OWASP（轉引）：回應附上可以做的動作讓前端決定按鈕；前端檢查只改善體驗，授權在伺服器端 | 登入與 `/me` 回傳權限清單；每支 API 原本的檢查都保留 |

---

## 9. 驗證策略

**開發流程**：每條業務規則先寫成會失敗的測試，再實作讓它通過。每個 PR 合併前，全部測試都必須通過。

**測試層級**：

- **單元測試**：叫貨單的狀態轉換（`PurchaseOrderStateTests`，PR 2-2）、`ApprovalPolicyEvaluator` 的判斷邏輯（PR 2-3）、建議叫貨量的計算（`StockLevelSnapshotTests`，PR 2-3b），不需要資料庫，執行很快
- **整合測試**：連到真正的 SQL Server 測試資料庫（`InventoryDb_Test`），用真實的 HTTP 請求驗證權限、狀態碼和交易
- **端對端測試（E2E，PR 2-3 新增）**：`tests/InventoryApi.E2E` 把 API 當成真正的程式啟動（獨立程序、真實埠號、設定全部用環境變數傳入，與部署時相同），再用 **Playwright** 依實際使用情境把業務流程走完。取代每個 PR 最後用 curl 手動跑的驗證，`dotnet test` 一鍵重跑。Vue 前端完成後（階段 3）再加瀏覽器畫面測試
- **手動驗證**：`InventoryApi.http` 收錄每支 API 的呼叫範例

**主要測試情境**：

| 類別 | 測試情境 |
|---|---|
| 狀態機 | 每一條合法轉換都成功；每一條不合法轉換都回 409 |
| 商品 | 店長修改總部商品配方回 403；店長可以調整總部商品售價和上下架；店長可以新增店限定商品；下架商品無法出餐；有出餐紀錄的商品不能刪除 |
| 核准規則 | 規則內由店長核准；超出金額上限轉給老闆；**拆成多張小單、本週累計超過上限時轉給老闆**；**同時送出兩張單只有一張在上限內**；**上週建單、本週改大也計入本週**；含單價 0 的食材需要老闆；活動期間套用活動規則；活動規則一次套用多家門市；沒有規則就需要老闆；活動期間重疊時拒絕（同時建立也一樣） |
| 系統設定 | 預設老闆可以建單，建立後直接核准；關閉後老闆建單回 403；只有老闆能修改設定；設定資料遺失時採用預設值 |
| 庫存標準量 | 店長設定最大庫存量後回應附上建議叫貨量；**扣除待核准與已核准在途（分開顯示）**；超收不抵掉其他單；活動期間套用活動的安全庫存與最大庫存量、期間外回到平常值；**同一項食材的活動期間重疊時拒絕（同時建立也一樣）**；新增、修改、活動異動都有紀錄，刪除後仍看得懂；超過最大庫存量只提醒不阻擋，修改叫貨單時不重複計算自己；用於活動的食材不能刪除 |
| 收貨 | 分兩次收齊後變成「已到齊」並寫入進貨的異動紀錄；拒收不入庫也不算已收；部分到貨後結案；超出容差回 422；**容差在送出時固定**；下單與收貨為同一人時有標記；**同時送出兩次收貨（第二次部分到貨），只入庫一次**；**收貨與出餐同時改庫存，兩筆都算進去**；整批拒收後不能修改或取消；沒有收貨紀錄的單不能結案；結案的單在本週累計只算實收 |
| 權限 | 員工建單回 403；店長操作他店叫貨單回 404；店長核准超出規則的單回 403；店長修改核准規則回 403 |
| 報表 | 數字正確；**台灣時間跨日邊界**（UTC 23:30 屬於台灣的隔天）；**之後改價或漲價不影響過去的報表**；兩份報表的成本對得起來；進貨 − 用量 ＋ 調整 ＝ 庫存變化；沒有營業的日子不會除以 0；店長看不到他店資料；員工只能看低庫存清單；**拆單標記用送出時的上限與核准時的角色、跨月的拆單兩個月都看得到且分組相同** |
| EF Core 與 Dapper | 同一批資料下，兩個版本的結果完全相同（PR 2-6：固定亂數種子產生 300 筆出餐與 40 筆收貨，含台灣午夜邊界與拒收，7 種期間與門市的組合；在已開啟的交易中也能執行） |
| 效能（PR 2-7） | 用中型連鎖一整年的資料（出餐紀錄 110 萬筆、庫存異動 336 萬筆）比較加索引前後的邏輯讀取與執行計畫，查詢是從執行計畫快取取出的 EF Core 實際 SQL；也量寫入成本與索引大小（`benchmarks/report-indexes`，手動執行）。食材超過 2100 項的門市照樣能查詢（自動測試） |
| 權限清單（PR 2-8） | 三種身分的清單符合預期；關閉「老闆可以建單」後老闆的清單少了建單與收貨，重新查詢 `/me` 就更新；**每一項權限 × 三種身分 × 設定開／關，清單說可以 ⇔ API 不會回 403**（132 個探測） |

**測試數量**：階段 1 結束時 18 個；PR 2-1 完成後 53 個；PR 2-2 完成後 102 個；PR 2-3 完成後 152 個；PR 2-3b 完成後 188 個；PR 2-4 完成後 229 個；PR 2-5 完成後 248 個；PR 2-5b 完成後 261 個；PR 2-6 完成後 263 個；PR 2-7 完成後 264 個；PR 2-8 完成後 **399 個**（整合與單元測試 390 個、Playwright E2E 9 個；另有 1 個畫面示範，預設略過）。原本預估階段 2 全部完成約 90 個，實際已超過。

**「同時送出」的測試做法**（PR 2-3）：門市鎖會讓第二個請求等第一個請求的交易結束，用攔截器插隊會讓兩邊互相等待，所以改為**真的同時送出兩個請求、重複 5 輪**。這類測試有機率性，因此以「拿掉鎖時測試必定失敗」確認它真的抓得到問題（連續 3 次都失敗）。

**與時間有關的測試**：涉及「本週累計」的測試若剛好跨過台灣時間週一 00:00，前後的單會落在不同週。這些測試開始前會先檢查，離週界不到 1 分鐘就先等過週界（`WeekBoundary`）。

**需要控制時間的測試**：程式一律透過 `TimeProvider` 取得時間，測試可以換成固定時間，重現「同一時間點連續修改」這類用系統時間很難碰到的情況（`PurchaseOrderServiceTests`，PR 2-2）。

**競態測試的做法**（PR 2-1 建立，之後的 PR 沿用）：「先檢查、再寫入」之間被別人搶先的情況，靠兩個請求同時送出很難穩定重現。測試改用 EF Core 的 `SaveChangesInterceptor`，在寫入前一刻（或剛寫入後）插入「另一位使用者的操作」，讓競態每次都必定發生。

---

## 10. 開發計畫與進度

每一項都是一個獨立的 PR，可以分別審查與驗證。

- [x] **2-1** 商品與配方管理 API（總部商品、店限定商品、上下架）、食材單價、出餐紀錄 → [PR 說明](pull-requests/2-1-product-management.md)
- [x] **2-2** 叫貨單：建立、修改、查詢、核准（先由老闆）、取消、狀態機、最低訂購量 → [PR 說明](pull-requests/2-2-purchase-orders.md)
- [x] **2-3** 核准規則：金額上限、每週累計上限、平常規則與活動規則（可一次套用多家門市），店長在規則內核准，超出轉給老闆；系統設定「老闆可以建單」；Playwright E2E → [PR 說明](pull-requests/2-3-approval-policies.md)
- [x] **2-3b** 庫存標準量：店長維護最大庫存量與庫存活動（一次調整多項食材）、修改紀錄、建議叫貨量、叫貨超量提醒 → [PR 說明](pull-requests/2-3b-stock-levels.md)
- [x] **2-4** 收貨入庫：分次收貨、拒收與原因、短收結案、超收容差（送出時固定）、併發防護 → [PR 說明](pull-requests/2-4-goods-receipts.md)
- [x] **2-5** 營運報表（EF Core）：每日營運快報、商品銷售排行、食材消耗、低庫存清單；出餐與庫存異動的成本快照 → [PR 說明](pull-requests/2-5-reports.md)
- [x] **2-5b** 連鎖總部報表：門市比較、庫存價值、收貨稽核、拆單事後標記；核准者角色與單張上限的快照 → [PR 說明](pull-requests/2-5b-chain-reports.md)
- [x] **2-6** 每日營運快報的 Dapper 版本與結果一致性測試 → [PR 說明](pull-requests/2-6-dapper-report.md)
- [x] **2-7** 報表索引（6 個涵蓋索引），附加索引前後的邏輯讀取、執行計畫、寫入成本與空間的實測（單一門市的每日快報 9,539 → 40 頁）；原本列的 `StockLogs(CreatedAt)` 量過後決定不加 → [PR 說明](pull-requests/2-7-report-indexes.md)
- [x] **2-8** 權限清單（登入與 `/me` 回傳 22 項權限，與 API 用 132 個探測保持一致）；操作台依身分顯示不同畫面（老闆儀表板、店長管理、店員現場作業）；Playwright 畫面示範 → [PR 說明](pull-requests/2-8-role-based-ui.md)

---

## 11. 已知限制與後續

- **退貨單**：品質不符的品項目前記錄拒收數量與原因（PR 2-4），還沒有正式的退貨單與供應商折讓流程
- **收貨單不能修改**（PR 2-4）：收錯了要用之後的庫存調整處理，庫存調整列為後續功能
- **死結時回 500**（PR 2-4）：例如同一張單同時被修改與收貨，SQL Server 判定死結時犧牲的一方會得到 500（機率很低）。EF Core 的自動重試（`EnableRetryOnFailure`）與本專案明確開啟的交易不相容，之後與部署一起處理
- **`StockLogs.IngredientId` 沒有外鍵**：階段 1 留下的設計。既有資料庫可能已有指向已刪除食材的紀錄，補外鍵前要先決定這些紀錄怎麼處理；PR 2-5 之前刪除的食材，它的出餐紀錄不會出現在食材消耗報表
- **食材沒有「停用」功能**（PR 2-5）：已有出餐或進貨紀錄的食材不能刪除，暫時的替代做法是把安全庫存設為 0（不會出現在低庫存清單）。之後加上停用旗標，讓停用的食材不出現在選單與報表
- **既有資料的成本快照是推估值**（PR 2-5）：遷移前的出餐紀錄用「目前」的售價與配方成本回填，遷移前調過價的期間，報表數字與當時實際收的錢不同；進貨紀錄用叫貨單上的單價，是真實值
- **異動紀錄沒有操作者**（PR 2-5）：手動調整庫存的紀錄看不出是誰調的（食材的修改紀錄只記錄安全庫存與最大庫存量）
- **實際用量與差異分析**：需要盤點功能（業界的「理論 vs 實際用量」報表）
- **損耗、人事成本、損益表**：需要損耗登記、排班薪資、會計資料
- **拆單標記把候選品項讀進記憶體分組**（PR 2-5b）：只讀店長自核的品項，但老闆不指定門市、查一整年時資料量可能很大，建議依門市查詢；之後可以把「只有一張單的組合」先在資料庫篩掉
- **既有叫貨單的核准快照是推估值**（PR 2-5b）：店長層級的單用核准者目前的角色、單張上限用規則目前的值回填（老闆層級的單一定是老闆核准，回填 Owner）
- **庫存價值只有「現在」**：過去某一天的庫存價值要從異動紀錄回推，列為後續
- **收貨單價**：入庫時沿用叫貨單價，還沒有處理「發票價格和叫貨價格不同」的情況
- **供應商**：目前沒有供應商資料表，叫貨單不區分供應商，也沒有「核可供應商」清單
- **主菜單派發**：總部商品目前要逐店建立，還不能一次派發到多家門市
- **多層核准**：目前只有店長、老闆兩層，還沒有區經理
- **品項層級的超收容差**：目前只有門市層級
- **盲收**：收貨畫面隱藏叫貨數量，讓清點更確實（業界的驗收做法之一）
- **自動建議叫貨**：低於安全庫存時自動產生叫貨單草稿（PR 2-3b 已算出建議叫貨量，之後可以直接帶入草稿）
- **活動前的備貨提醒**（PR 2-3b）：建議叫貨量與超量提醒都以「今天」有效的標準量計算。活動開始前幾天先備貨時，會依平常的最大庫存量提醒「超過」（只提醒、不阻擋）。要正確判斷需要供應商的前置時間（貨什麼時候到），等加入供應商資料表後改成依到貨日判斷
- **列表與查詢不附超量提醒**（PR 2-3b）：「超過最大庫存量」要查其他未到貨的單，只在建立與修改的當下計算
- **通知**：低庫存和待核准的通知，列在階段 4（SignalR 即時推播）
- **規則收緊後，已送出的單不重新判斷**（設計如此，見第 7 節）：老闆若要阻止某張已送出的單，可以直接取消
- **查看已刪除的規則**：資料已保留，但還沒有提供查詢已刪除規則的 API（目前要直接查資料庫，並使用 `IgnoreQueryFilters()`）
- **全部門市的食材消耗**（PR 2-7）：刻意不建 `StockLogs(CreatedAt)` 索引，一個月仍讀約 1.2 萬頁。真的變慢時，改做每日彙總表或再加索引
- **索引遷移要離峰套用**（PR 2-7）：建立索引時會鎖住寫入（一年的資料量約 10 秒）。Enterprise 或 Azure SQL 要零停機時，手動改用 `ONLINE = ON`
- **沒有自動化的效能回歸測試**（PR 2-7）：量測腳本要手動執行；之後可以在 CI 檢查報表的執行計畫沒有掃描整張表
- **權限依角色計算**（PR 2-8）：還不能替個別員工加減權限（Toast 的 custom permissions），需要時改成資料表
- **系統設定的既有競態**（PR 2-8 review 發現）：設定那一筆被刪除、又同時儲存兩次時，其中一次可能回 500（機率極低）
- **篩選索引的維運注意事項**：`StoreApprovalPolicies` 有篩選索引，用 `sqlcmd` 直接寫入時要加 `-I`（開啟 `QUOTED_IDENTIFIER`），否則 INSERT 會被拒絕。API、SSMS 預設都是開啟的，不受影響
- **把叫貨單送給供應商**：目前「已核准」代表可以送出，但還沒有實際送出的功能（email、簡訊或系統串接，業界如 Choco 的做法）；需要先有供應商資料表
- **叫貨單的修改歷史**：只記錄最後一次修改的人與時間，沒有保留每一版的內容
- **重複送出**：店長連按兩次「建立」會產生兩張單（之後可用 Idempotency Key 防止）
- **叫貨單列表**：只有筆數上限，還沒有完整分頁（階段 3 的前端一起處理）
- **總部管理的食材**：目前以「有沒有單價或強制」判斷。總部只設了最低訂購量（不強制、沒有單價）的食材，店長仍能管理；這種最低量只會產生提醒，沒有實質影響。之後加入供應商資料表時改成依供應商判斷
- **階段 1 遺留的資料庫預設值**：`Ingredients`、`Products` 的 `StoreId` 欄位仍有 DEFAULT 約束（值為 1），用 SQL 直接新增時漏填門市會被歸到總店。PR 2-1 已移除自己新增欄位的預設值，這個留待之後處理

---

## 參考資料

**收貨與結案**

- [Oracle Hospitality Inventory Management：Receiving](https://docs.oracle.com/en/industries/food-beverage/back-office/invug/c_receiving.htm)：分次收貨、從叫貨單建立收貨單
- [Oracle：Close Purchase Order](https://docs.oracle.com/cd/E80526_01/doc.91/e86244/c_receiving_close_po.htm)：結案是永久的；還會補貨時不要結案
- [Restaurant365：Purchasing & Receiving Best Practices](https://restaurant365.com/resources/restaurant-purchasing-receiving-best-practices)：驗收時就檢查品質，不合格的當天退回
- [Microsoft Dynamics 365：Closing purchase order lines during receiving](https://docs.microsoft.com/dynamics365-release-plan/2020wave2/commerce/dynamics365-commerce/support-closing-lines-purchase-orders-during-receiving-pos)：結案時一併取消未到的在途數量
- [Oracle Cloud SCM：General Receiving Parameter Options](https://docs.oracle.com/en/cloud/saas/supply-chain-and-manufacturing/24c/faims/general-receiving-parameter-options.html)：超收容差 % 與超過時的處理方式
- [Oracle E-Business Suite：Purchase Order Receiving Controls](https://docs.oracle.com/cd/A60725_05/html/comnls/us/po/tporcvr.htm)：收貨控制的分層設定
- [Oracle Fusion Procurement：How Purchase Order Schedule Defaults Work](https://docs.oracle.com/en/cloud/saas/procurement/25b/oaprc/how-purchase-order-schedule-defaults-work.html)：超收容差在建立叫貨單時帶到單上（PR 2-4）
- [Oracle Cloud SCM：General Receiving Parameter Options（24B）](https://docs.oracle.com/en/cloud/saas/supply-chain-and-manufacturing/24b/faims/general-receiving-parameter-options.html)：單上的容差優先於組織層級的設定（PR 2-4）
- [HotSchedules：Updating Goods Received into the Inventory](https://help.hotschedules.com/hc/en-us/articles/360055940072)：每一項收下、拒收或改數量，並記錄原因（PR 2-4）
- [Supy：Supplier credit notes for receiving discrepancies](https://supy.io/blog/learn-supplier-credit-notes-receiving-discrepancies)：依收貨差異向供應商要求折讓（PR 2-4）

**商品與菜單管理**

- [Toast：Local Menu Edit Permissions](https://support.toasttab.com/en/article/Local-Menu-Edit-Permissions-for-Master-Menu-Management)：總部主菜單與門市的編輯權限
- [Square：Manage menus across franchises](https://squareup.com/help/us/en/article/8198-manage-menus-across-franchises-with-the-menu-settings-page)：開放分店改價格、加店限定品項
- [MarginEdge：Franchise recipe costs](https://www.marginedge.com/blog/everything-you-need-to-know-about-franchise-recipe-costs)：配方統一與跨店成本

**叫貨與核准**

- [HotSchedules：Par Level Ordering](https://help.hotschedules.com/hc/en-us/articles/360055939952-Inventory-Restaurants-Par-Level-Ordering)：依標準存量計算建議叫貨量
- [Toast：Par inventory](https://pos.toasttab.com/blog/on-the-line/par-inventory)：標準存量的計算方式
- [Supy：Multi-level purchase order approval](https://supy.io/blog/learn-multi-level-purchase-order-approval-restaurant-groups)：連鎖餐飲的分層核准
- [Supy：Spending controls for multi-site restaurants](https://supy.io/blog/learn-restaurant-spending-controls-procurement-approval-multi-site)：下單者不能修改核准門檻
- [Restaurant365：Restaurant order management guide](https://www.restaurant365.com/blog/restaurant-order-management-guide-and-best-automated-ordering-systems/)：各店向核可供應商、以議定價格採購

**總部與門市的分工、拆單防範（2026-12-01）**

- [Supy：Restaurant purchasing budget control](https://supy.io/blog/learn-restaurant-purchasing-budget-control)：依各店預估營業額設定採購預算，在下單時就檢查
- [Supy：Permissions & limits](https://www.supy.io/product-features/permissions-limits)：可依供應商、分店、品類、使用者設定金額上限
- [Supy：Policy approvals](https://help.supy.io/en/articles/11643138-policy-approvals)：依分店與金額自動送到對應的核准人
- [altametrics：How to set up par levels in a restaurant](https://altametrics.com/blog/how-to-set-up-par-levels-in-a-restaurant.html)：由店內負責人維護標準量
- [altametrics：Multi-location restaurant inventory](https://altametrics.com/inventory-management-for-restaurants/multi-location-restaurant-inventory.html)：各店有自己的最低量與最高量
- [UpMenu：Par Level](https://www.upmenu.com/blog/par-level)：依節日、促銷活動調整標準量
- [Restaurant365：Purchase orders security](https://docs.restaurant365.com/purchase-orders-overview-security)：以權限設定控制叫貨流程
- [Colorado OSC：Split purchases](https://osc.colorado.gov/split-purchases)：拆單的定義與禁止規定
- [Pima County OIG：Splitting Purchases](https://pbc.gov/oig/docs/advisories/Tips_and_Trends-2025-0002-Splitting_Purchases.pdf)：拆單的常見樣態與防範
- [Coupa：Managing purchase requisitions with Spend Guard](https://www.coupa.com/blog/technology-innovation/managing-purchase-requisitions-spend-guard)：監控拆單，讓自行核准值得信任
- [Split purchase order red flag detection](https://zs-weng.github.io/blog/posts/2023-03-29-split-purchase/index.html)：同供應商、時間相近的單合併計算後比較門檻
- [MarketMan：Restaurant purchasing software](https://marketman.com/platform/restaurant-purchasing-software-and-order-management)：採購核准與預算
- [Supy：Restaurant purchasing software guide](https://supy.io/blog/learn-restaurant-purchasing-software-guide)：核准規則可依門市或金額設定

**報表（2026-12-03，PR 2-5）**

- [Toast：Restaurant flash report](https://pos.toasttab.com/blog/on-the-line/restaurant-flash-report)：每天的營運快報
- [Toast：Restaurant POS reports](https://pos.toasttab.com/blog/on-the-line/restaurant-pos-reports)：銷售摘要、商品銷售排行要搭配毛利
- [Toast：Reporting best practices](https://support.toasttab.com/en/article/Reporting-Best-Practices-Weekly-Monthly-Quarterly-Reports?lang=en_US)：每日、每週、每月的報表節奏
- [Square：Daily sales summary](https://squareup.com/help/au/en/article/8579-review-daily-sales-for-your-restaurant)：和上週、去年同一天比較
- [Restaurant365：5 restaurant KPIs to track weekly](https://www.restaurant365.com/blog/5-restaurant-kpis-to-track-weekly/)：食材成本率、庫存週轉
- [Restaurant365：Location comparison](https://docs.restaurant365.com/docs/location-comparison)：門市比較
- [Restaurant365：Theoretical vs actual variance](https://docs.restaurant365.com/docs/theoretical-vs-actual-report)：理論用量＝賣出份數 × 配方
- [xtraCHEF（Toast）：Actual vs theoretical analysis](https://support.toasttab.com/en/article/xtraCHEF-Get-Started-With-Actual-vs-Theoretical-Analysis-Reports)：理論用量與實際用量的比較
- [MarketMan：10 restaurant metrics](https://marketman.com/blog/10-restaurant-metrics)：食材成本率的計算
- [iCHEF：Analytics management](https://www.ichefpos.com/en-sg/analytics-management)：業績儀表板、時段分析

**庫存標準量與建議叫貨量（2026-12-02，PR 2-3b）**

- [Oracle Cloud SCM：How Min-Max Planning Replenishment Quantities Are Calculated](https://docs.oracle.com/en/cloud/saas/supply-chain-and-manufacturing/25d/famml/how-min-max-planning-replenishment-quantities-are-calculated.html)：叫貨量＝最大量 −（現有庫存＋已叫未到）；已叫未到包含未結的採購單與請購單
- [Crunchtime：Recommended Order Formula](https://help.crunchtime.com/EM/en/WebHelp_EMw/Content/EM_RecommendedOrder/Recommended_Order_Formula.htm)：建議叫貨量＝需要量 − 已有量；已有量包含已送出、尚未對帳的單
- [Toast：Par level](https://pos.toasttab.com/blog/on-the-line/par-level)：季節與活動期間調整標準量，同時保留安全庫存
- [Unleashed：Setting par levels](https://www.unleashedsoftware.com/blog/setting-par-levels-help-improve-inventory-control)：節日與活動期間持有比平常標準量更多的庫存
- [MarketMan：How to calculate par level](https://marketman.com/blog/how-to-calculate-par-level-in-a-restaurant)：標準量的計算方式
- [Square：Order Guide](https://squareup.com/us/en/the-bottom-line/inside-square/restaurant-procurement-order-guide)：小店直接向供應商下單、比價
- [Choco（App Store）](https://apps.apple.com/us/app/id1385672901)：在一個 App 裡向所有供應商下單，系統轉成供應商要的格式
- [Fourth：Restaurant procurement](https://www.fourth.com/article/restaurant-procurement)：依預估需求、照議定條件向供應商訂購

**最低訂購量與叫貨單修改（PR 2-2）**

- [Restaurant365：Vendor Order Minimums](https://docs.restaurant365.com/docs/vendor-order-minimums)：依金額或數量設定最低量，未達時顯示提示
- [HotSchedules：Order Min/Max Quantity Enforcement](https://help.hotschedules.com/hc/en-us/articles/360042722851-October-26th-2016-Release-Note-Inventory-Restaurants-Order-Min-Max-Quantity-Enforcement)：可選擇強制或只提醒
- [Oracle Fusion：Purchasing Document Validation Checks](https://docs.oracle.com/en/cloud/saas/procurement/25b/oaprc/purchasing-document-validation-checks.html)：驗證規則可設為錯誤或警告
- [HotSchedules：Editing and Modifying a Purchase Order](https://help.hotschedules.com/hc/en-us/articles/360056383131-Inventory-Restaurants-Editing-and-Modifying-a-Purchase-Order)：修改後的單據失去核准狀態
- [Precoro：Edit the purchase order after it was approved](https://help.precoro.com/how-to-edit-the-purchase-order-after-it-was-approved)：只有未收貨的部分可以改，修改會重跑核准流程
- [Microsoft Dynamics 365：Purchase order approval and confirmation](https://learn.microsoft.com/en-us/dynamics365/supply-chain/procurement/purchase-order-approval-confirmation)：可設定哪些修改需要重新核准
- [NetSuite：Editing a Purchase Order](https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/section_N2404305.html)：修改前要先撤回核准

**內部控制與權限**

- [Plante Moran：Internal controls checklist for restaurants](https://plantemoran.com/explore-our-thinking/insight/2024/10/internal-controls-checklist-7-strategies-for-restaurants)：下單與收貨分開
- [Chron：Internal control in restaurants](https://smallbusiness.chron.com/internal-control-restaurants-74765.html)：叫貨、收貨、盤點不由同一人包辦
- [Toast：Access Permissions Reference](https://support.toasttab.com/en/article/Access-Permissions-Reference)：員工與經理的報表權限
- [Restaurant365：User Permissions](https://docs.restaurant365.com/docs/user-permissions-permission-reference)：後台角色權限
