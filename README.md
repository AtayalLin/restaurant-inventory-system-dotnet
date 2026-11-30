# 餐飲進銷存系統：ASP.NET Core 版

以 **C# / ASP.NET Core 10** 重新實作 [Spring Boot 版後端](https://github.com/AtayalLin/restaurant-inventory-system-api) 的核心庫存邏輯：出餐時依配方在交易中扣除所有食材，並以樂觀鎖處理多人同時操作；以 **JWT 角色權限**區分老闆、店長、員工，並隔離各門市的資料。

> 這是 [餐飲進銷存系統](https://github.com/AtayalLin/restaurant-inventory-system-React) 的 .NET 練習版本，目的是驗證同一套業務邏輯能從 Java 轉換到 .NET 生態系。

![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-239120?logo=csharp&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-2022-CC2927?logo=microsoftsqlserver&logoColor=white)
![xUnit](https://img.shields.io/badge/tests-xUnit%2018%20passed-success)

## 功能

| API | 說明 | 老闆 | 店長 | 員工 |
|---|---|:-:|:-:|:-:|
| `POST /api/auth/login` | 登入，取得 JWT | 公開 | 公開 | 公開 |
| `GET /api/auth/me` | 目前使用者的角色與門市 | ✅ | ✅ | ✅ |
| `GET /api/ingredients` | 列出食材 | 全部門市 | 自己門市 | 自己門市 |
| `GET /api/ingredients/{id}` | 查詢單一食材 | ✅ | 自己門市 | 自己門市 |
| `POST /api/ingredients` | 新增食材（欄位驗證、同門市名稱不可重複） | ✅ 需指定門市 | 自己門市 | ❌ 403 |
| `PUT /api/ingredients/{id}` | 修改食材（樂觀鎖，需帶 `rowVersion`） | ✅ | 自己門市 | ❌ 403 |
| `DELETE /api/ingredients/{id}` | 刪除食材（配方使用中則拒絕） | ✅ | 自己門市 | ❌ 403 |
| `POST /api/products/{id}/serve` | **出餐：依配方整筆扣庫存** | ✅ | 自己門市 | 自己門市 |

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

## 開發中：階段 2 叫貨、進貨與報表

補上「叫貨 → 核准 → 收貨入庫 → 報表」的完整流程：老闆（總部）替各分店設定核准規則，店長在規則內自行核准；支援分次到貨、短收結案、超收容差；權限與流程都對照過 Toast、Oracle、Restaurant365 等系統的做法。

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
| JWT 驗證 | OAuth2 Resource Server | `AddJwtBearer()` |
| 角色權限 | `@PreAuthorize("hasRole(...)")` | `[Authorize(Roles = ...)]` |

## 測試

18 個 xUnit 整合測試，連線到真正的 SQL Server（獨立的 `InventoryDb_Test` 資料庫，執行前重建、結束後刪除）。

**出餐扣庫存**（5 個，直接呼叫 Service）：

| 測試 | 驗證 |
|---|---|
| 庫存足夠 | 三種食材正確扣除，寫入 3 筆異動紀錄 |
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

為了確認測試真的擋得住錯誤，曾刻意移除門市過濾、角色限制等程式碼，對應的測試皆會失敗。

```bash
dotnet test
```

## 本機執行

需求：.NET 10 SDK、Docker Desktop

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
├─ Auth/          JWT 設定、Token 簽發、角色常數、從 Token 取得門市範圍
├─ Controllers/   AuthController（登入）、IngredientsController（CRUD）、ServeController（出餐）
├─ Services/      InventoryService：出餐扣庫存的業務邏輯
├─ Models/        Store、AppUser、Ingredient、Product、RecipeItem、StockLog
├─ Dtos/          請求 DTO 與欄位驗證
├─ Data/          AppDbContext、關聯設定、種子資料
└─ Migrations/    EF Core 資料庫遷移
tests/InventoryApi.Tests/
├─ DatabaseFixture.cs        測試資料庫的建立與清除（所有測試共用、依序執行）
├─ ApiFactory.cs             在記憶體中啟動整個 API，並提供以示範帳號登入的 HttpClient
├─ InventoryServiceTests.cs  出餐扣庫存的整合測試
└─ AuthorizationTests.cs     登入、Token、角色與門市隔離的整合測試
```

## 相關專案

- [前端：React 19 + TypeScript](https://github.com/AtayalLin/restaurant-inventory-system-React)（[線上 Demo](https://atayallin.github.io/restaurant-inventory-system-React/)）
- [後端：Spring Boot 3.5 + MySQL](https://github.com/AtayalLin/restaurant-inventory-system-api)