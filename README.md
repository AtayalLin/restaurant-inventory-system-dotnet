# 餐飲進銷存系統：ASP.NET Core 版

連鎖餐飲從叫貨、收貨、出餐扣庫存到損益表的完整流程，以 **C# / ASP.NET Core 10 + EF Core + SQL Server** 實作後端、**Vue 3 + TypeScript** 實作前端，老闆、店長、員工三種身分看到不同的畫面與資料。

![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-2022-CC2927?logo=microsoftsqlserver&logoColor=white)
![Vue](https://img.shields.io/badge/Vue-3-4FC08D?logo=vuedotjs&logoColor=white)
![TypeScript](https://img.shields.io/badge/TypeScript-strict-3178C6?logo=typescript&logoColor=white)
![CI](https://github.com/AtayalLin/restaurant-inventory-system-dotnet/actions/workflows/ci.yml/badge.svg)
![Tests](https://img.shields.io/badge/tests-543%20passed%20(xUnit%20%2B%20Playwright)-success)

## 截圖

| 老闆：總部儀表板 | 店長：首頁待辦 | 店員：現場作業（手機） |
|---|---|---|
| ![老闆](docs/images/01-老闆-總部儀表板.png) | ![店長](docs/images/04-店長-首頁待辦.png) | ![店員](docs/images/12-手機-店員首頁.png) |

| 深色模式：總部儀表板 | 店長：營運報表 |
|---|---|
| ![深色模式](docs/images/15-老闆-總部儀表板-深色.png) | ![營運報表](docs/images/16-店長-營運報表.png) |

**數據呈現**：成本率附目標量尺（超出的部分紅色斜紋）、狀態徽章用圖示加文字（色弱也分得出來）、營業額附 14 天迷你趨勢；趨勢圖有刻度與平均線，滑鼠或方向鍵可看每天金額；損益表的占比欄附長條與目標刻度。介面不使用 emoji，圖示統一為線條 SVG；支援深色模式（跟隨系統，也可手動切換）。

老闆切換**業態**（速食、飲料、正餐、吃到飽）後，主色與出餐方式立刻改變；**規模**（單店、中型、大型連鎖）決定儀表板與損益表的深度。更多畫面見 [畫面與試用](docs/畫面與試用.md)、[前端介面說明](docs/前端介面說明.md)。

## 試用方式

**[線上 Demo：打開就能操作](https://atayallin.github.io/restaurant-inventory-system-dotnet/)**｜選老闆、店長或店員直接進入，不需要帳號密碼。

[![Open in GitHub Codespaces](https://github.com/codespaces/badge.svg)](https://codespaces.new/AtayalLin/restaurant-inventory-system-dotnet?quickstart=1)

- **線上 Demo（最快）**：前端搭配瀏覽器內的假 API，資料都是標明的**示範用假資料**，不連後端與資料庫；重新整理就還原。交易、樂觀鎖與權限的真正檢查在後端，由下方的測試驗證。
- **完整系統（Codespaces）**：點上面的按鈕，GitHub 會在雲端建好 .NET 10、Node 24 與 SQL Server，自動建立資料表並打開瀏覽器（使用試用者自己的 GitHub 免費額度，第一次約需數分鐘）。
- **Docker 一鍵啟動**：`Copy-Item .env.example .env`，填入密碼與金鑰後執行 `docker compose --profile app up -d --build`，打開 http://localhost:8088/ 。
- **示範帳號**：`boss`、`manager1`、`staff1`，密碼見 [本地測試流程](docs/本地測試流程.md)。

## 設計重點

### 1. 出餐扣庫存：全部成功，或全部不扣

出餐時先檢查配方中**所有**食材，一次回傳全部不足項目（`422`）；全部足夠才扣除，並在**同一個資料庫交易**中寫入庫存異動紀錄。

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

| 防線 | 擋下的情況 |
|---|---|
| 程式比對 `rowversion` | 前端拿著過期版本送出 |
| 資料庫 `UPDATE … WHERE RowVersion = ?` | 讀取之後、寫入之前，剛好被別人修改 |

測試時發現，用過期版本送出「與現有資料完全相同」的內容時，EF Core 不會送出 UPDATE，資料庫的版本檢查因此被跳過，所以在程式層加上明確比對。出餐遇到衝突會重新讀取最新庫存，最多重試 3 次。

### 3. 報表索引：用一年的資料量實測

替報表加上 6 個涵蓋索引，以中型連鎖一整年的資料（20 家門市、出餐紀錄 110 萬筆、庫存異動 336 萬筆）比較：

| 查詢 | 讀取的資料頁（加索引前 → 後） |
|---|---|
| 每日營運快報（單一門市） | 9,539 → **40** |
| 食材消耗（單一門市） | 41,333 → **666** |
| 門市比較（全部門市） | 9,539 → **589** |

代價也一併量測：寫入出餐每筆約多 0.02 ms，新索引淨增加約 250 MB。量測腳本在 [`benchmarks/report-indexes`](benchmarks/report-indexes)。

其餘 19 項設計（JWT 角色權限與門市隔離、叫貨核准規則、收貨入庫、盲盤、損益表等）見 [設計重點](docs/設計重點.md)。

## 測試結果

543 個測試，每次推送由 GitHub Actions 自動執行：

| 類型 | 數量 | 內容 |
|---|---|---|
| xUnit | 528 | 整合測試連線真正的 SQL Server（獨立測試資料庫）；含 81 個不需資料庫的單元測試 |
| Playwright | 15 | 把 API 當成獨立程式啟動，依實際情境走完業務流程，其中 6 個操作前端畫面 |

出餐扣庫存的關鍵情境：兩個請求同時出餐、庫存只夠一份時，**剛好一筆成功，庫存不會變負數**。完整清單見 [測試](docs/測試.md)。

```bash
docker compose up -d   # 整合測試與 E2E 都需要 SQL Server
dotnet test            # 一次執行全部 543 個測試
```

## 啟動方式

需求：.NET 10 SDK、Node.js 24、Docker Desktop。

```bash
cp .env.example .env                                   # 1. 填入資料庫密碼
docker compose up -d                                   # 2. 啟動 SQL Server
dotnet user-secrets set "ConnectionStrings:Default" "<連線字串>" --project src/InventoryApi
dotnet user-secrets set "Jwt:Key" "<32 字元以上的隨機字串>" --project src/InventoryApi
dotnet ef database update --project src/InventoryApi   # 3. 建立資料表與種子資料
dotnet run --project src/InventoryApi                  # 4. 打開 http://localhost:5245/
```

逐步說明（連線字串格式、怎麼確認每一步成功、常見問題）見 [本機執行](docs/本機執行.md) 與 [本地測試流程](docs/本地測試流程.md)。

## 文件

| 文件 | 內容 |
|---|---|
| [API 一覽](docs/API一覽.md) | 所有 API 與三種身分的權限 |
| [設計重點](docs/設計重點.md) | 22 項設計決策與背後的原因 |
| [技術說明](docs/技術說明.md) | 每段程式解決什麼問題、如何證明，附建議閱讀路線 |
| [測試](docs/測試.md) | 各類測試與驗證項目 |
| [開發歷程與專案結構](docs/開發歷程與專案結構.md) | 階段 2 功能、與 Spring Boot 版的對照、目錄結構、可擴展建議 |
| [前端介面說明](docs/前端介面說明.md) | 設計語言、數據呈現元件、依身分與業態調整的畫面 |
| [部署與持續整合](docs/部署與持續整合.md) | Docker、GitHub Actions |

## 相關專案

- [前端：React 19 + TypeScript](https://github.com/AtayalLin/restaurant-inventory-system-React)（[線上 Demo](https://atayallin.github.io/restaurant-inventory-system-React/)）
