# 本地測試流程

> **這份文件帶你做完**：建立自己的資料庫密碼 → 啟動資料庫與 API → 跑全部自動測試 → 手動操作 API → 看 Playwright 畫面示範。
> **適合誰**：第一次 clone 這個專案的人、要在本機驗證功能的技術主管或工程師。每一步都附「怎麼確認成功」。
> **環境**：Windows 10/11（指令以 PowerShell 為主；macOS／Linux 把 PowerShell 指令換成對應的 shell 寫法即可）

---

## 目錄

1. [需要的工具](#1-需要的工具)
2. [建立資料庫密碼（教學）](#2-建立資料庫密碼教學)
3. [第一次設定](#3-第一次設定)
4. [執行自動測試](#4-執行自動測試)
5. [畫面示範：用 Playwright 看完整業務流程](#5-畫面示範用-playwright-看完整業務流程)
6. [手動操作 API](#6-手動操作-api)
7. [更換資料庫密碼](#7-更換資料庫密碼)
8. [常見問題](#8-常見問題)
9. [安全注意事項](#9-安全注意事項)

---

## 1. 需要的工具

| 工具 | 版本 | 用途 | 確認方式 |
|---|---|---|---|
| Docker Desktop | 最新版 | 執行 SQL Server 2022 | `docker --version` |
| .NET SDK | 10.0 | 建置與執行 API、測試 | `dotnet --version`（10.x） |
| EF Core 工具 | 10.x | 建立資料表（套用遷移） | `dotnet ef --version`；沒有的話 `dotnet tool install --global dotnet-ef` |
| VS Code + REST Client 擴充套件 | 選用 | 用 `InventoryApi.http` 手動呼叫 API | — |

---

## 2. 建立資料庫密碼（教學）

### 2.1 密碼放在哪裡

同一個密碼要放在**兩個地方**，兩者都**不會**進版本控制：

| 位置 | 給誰用 | 說明 |
|---|---|---|
| 專案根目錄的 `.env` | Docker（建立 SQL Server 時設定 `sa` 的密碼） | `.gitignore` 已排除 |
| .NET User Secrets | API、整合測試、E2E 測試（連線字串） | 存在使用者資料夾（`%APPDATA%\Microsoft\UserSecrets\`），不在專案裡 |

`.env.example` 只是範本，裡面是「請改成你自己的密碼」這幾個字，**不要把真的密碼寫進範本**。

### 2.2 密碼規則

SQL Server 要求：**至少 8 個字元**，並包含大寫、小寫、數字、符號中的**至少三種**。不符合時 SQL Server 容器會啟動失敗。

另外建議**避開這些符號**，因為它們在連線字串、`.env` 或 shell 裡有特殊意義，容易出錯：

| 避開的字元 | 原因 |
|---|---|
| `;` `=` | 連線字串用來分隔設定（`Server=...;Password=...;`） |
| `'` `"` | 字串的引號 |
| `$` `` ` `` `\` | PowerShell、bash 會當成變數或跳脫字元 |
| `#` 空白 | `.env` 的註解與分隔 |

建議只用英文字母、數字和 `- _ . @ +`。

### 2.3 產生一個隨機密碼

**不要自己想密碼**（例如 `Aa123456!`），用密碼學安全的亂數產生。在專案根目錄開啟 PowerShell：

```powershell
# 產生 24 個字元的隨機密碼（確保含大寫、小寫、數字、符號），存在 $pw 變數裡、不顯示在畫面上
$chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789-_.@+'
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
do {
  $bytes = New-Object byte[] 24
  $rng.GetBytes($bytes)
  $pw = -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
} until ($pw -cmatch '[A-Z]' -and $pw -cmatch '[a-z]' -and $pw -match '[0-9]' -and $pw -match '[-_.@+]')

"密碼長度：$($pw.Length)"   # 應顯示 24
```

> 字元表刻意去掉容易看錯的 `I`、`O`、`l`、`0`、`1`，需要手動輸入時不會打錯。

**接下來的步驟都在同一個 PowerShell 視窗執行**，`$pw` 變數會一直存在。關掉視窗後變數就消失了，但密碼已經存進 `.env`，之後要用時可以從 `.env` 讀回來（見 [2.5](#25-之後要找回密碼)）。

### 2.4 寫進 `.env`

```powershell
# 用不含 BOM 的 UTF-8 寫入（Windows PowerShell 5.1 的 Set-Content -Encoding utf8 會加 BOM，Docker 會讀錯第一行）
[IO.File]::WriteAllText("$PWD\.env", "DB_PASSWORD=$pw`n")
Get-Content .env | ForEach-Object { $_ -replace '=.*', '=（已設定）' }   # 確認：應顯示 DB_PASSWORD=（已設定）
```

### 2.5 之後要找回密碼

```powershell
$pw = (Get-Content .env | Where-Object { $_ -like 'DB_PASSWORD=*' }) -replace '^DB_PASSWORD=', ''
```

---

## 3. 第一次設定

以下全部在**專案根目錄**、**同一個 PowerShell 視窗**執行（`$pw` 是上一節產生的密碼）。

### 3.1 啟動 SQL Server

```powershell
docker compose up -d
```

**確認成功**：等 10～20 秒後執行下面的指令，看到 `ok` 代表資料庫已經可以登入。

```powershell
docker exec -e SQLCMDPASSWORD=$pw inventory-mssql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -h -1 -Q "SELECT 'ok'"
```

> 密碼用 `-e SQLCMDPASSWORD` 傳入，而不是 `-P 密碼`：命令列參數會出現在程序清單裡，環境變數不會。

### 3.2 設定 API 的連線字串與 JWT 金鑰（User Secrets）

```powershell
# 連線字串：資料庫名稱必須是 InventoryDb（測試會把它換成 InventoryDb_Test、InventoryDb_E2E）
dotnet user-secrets set "ConnectionStrings:Default" "Server=localhost,1433;Database=InventoryDb;User Id=sa;Password=$pw;TrustServerCertificate=True" --project src/InventoryApi

# JWT 簽章金鑰：至少 32 個字元，同樣用亂數產生
$key = New-Object byte[] 48; $rng.GetBytes($key)
dotnet user-secrets set "Jwt:Key" ([Convert]::ToBase64String($key)) --project src/InventoryApi
```

**確認成功**：

```powershell
dotnet user-secrets list --project src/InventoryApi | ForEach-Object { $_ -replace 'Password=[^;]*', 'Password=***' -replace '(Jwt:Key = ).*', '$1***' }
# 應看到 ConnectionStrings:Default = Server=localhost,1433;...;Password=***;... 與 Jwt:Key = ***
```

> PowerShell 的命令歷史記錄的是 `$pw` 這幾個字，不是密碼本身。

### 3.3 建立資料表與示範資料

```powershell
dotnet ef database update --project src/InventoryApi
```

**確認成功**：最後一行顯示 `Done.`。資料庫裡會有示範資料：

| 帳號（密碼都是 `Demo@1234`） | 角色 | 門市 |
|---|---|---|
| `boss` | 老闆 | 全部 |
| `manager1` | 店長 | 高雄總店 |
| `staff1` | 員工 | 高雄總店 |
| `manager2` | 店長 | 左營店 |

### 3.4 啟動 API

```powershell
dotnet run --project src/InventoryApi
```

**確認成功**：看到 `Now listening on: http://localhost:5245`。另開一個 PowerShell 視窗測試登入：

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5245/api/auth/login -ContentType 'application/json' `
  -Body '{"username":"manager1","password":"Demo@1234"}' | Select-Object username, role, storeId
# 應顯示 manager1  Manager  1
```

在 API 視窗按 `Ctrl+C` 停止。

---

## 4. 執行自動測試

測試**不會**動到開發資料庫 `InventoryDb`：整合測試用 `InventoryDb_Test`、E2E 用 `InventoryDb_E2E`，執行前自動建立、結束後自動刪除。只要 SQL Server 在執行、User Secrets 設定好就能跑。

| 要做什麼 | 指令 | 時間 | 預期結果 |
|---|---|---|---|
| 全部測試 | `dotnet test` | 約 1.5 分鐘 | 整合與單元 390 個通過、E2E 9 個通過、1 個略過（畫面示範，見第 5 節） |
| 只跑某個類別 | `dotnet test --filter "FullyQualifiedName~GoodsReceiptTests"` | 數秒 | 該類別全部通過 |
| 只跑某一個測試 | `dotnet test --filter "DisplayName~同時送出兩次收貨"` | 數秒 | 1 個通過 |
| 只跑 E2E | `dotnet test tests/InventoryApi.E2E` | 約 10 秒 | 9 個通過、1 個略過 |
| 確認模型與遷移一致 | `dotnet ef migrations has-pending-model-changes --project src/InventoryApi` | 數秒 | `No changes have been made to the model since the last migration.` |

各測試檔證明什麼，見 [技術說明 7.2](technical-guide.md#72-每個測試檔證明什麼)。

---

## 5. 畫面示範：用 Playwright 看完整業務流程

自動測試在幾秒內就跑完，看不到過程。畫面示範會開啟**看得見的瀏覽器**，讓老闆、店長、店員輪流登入一個簡單的操作台頁面，用滑鼠游標一步步走完下面 12 個步驟。三種身分的畫面不同（配色、區塊、按鈕、資料都依登入時後端回傳的權限清單決定），每一步之後都有斷言，結果不對測試就會失敗。

| 步驟 | 操作 | 你會看到 |
|---|---|---|
| 1 | 店員登入 | 橘色的「現場作業」畫面：大大的出餐按鈕、收貨、該補貨的食材；權限 6 項，看不到任何金額 |
| 2 | 店員出餐 2 份 | 高麗菜 5000 → 4700 |
| 3 | 出餐 100 份 | 422「庫存不足」，列出不足的食材，**庫存完全沒扣** |
| 4 | 店長登入 | 綠色的「門市管理」畫面：單價、建議叫貨量、叫貨、收貨、快報；權限 17 項 |
| 5 | 店長叫貨 3000g | 「待核准」「需要老闆核准」，店長的核准按鈕是停用的 |
| 6 | 老闆登入 | 深藍色的「總部視角」儀表板：重點數字從 0 跑到實際值、各門市營業額長條圖、近 7 天趨勢線、待核准張數用黃色標示；權限 22 項。滑鼠移到長條或折線的點上會顯示數字 |
| 7 | 老闆在待核准清單核准 | 「已核准」，黃色標示消失 |
| 8 | 店員選擇這張單收貨：實收 1800、拒收 200 | 「部分到貨」，高麗菜 4700 → 6500 |
| 9 | 用剛才的版本號再送一次（模擬連按兩次） | 409，庫存仍是 6500 |
| 10 | 店長短收結案 | 「短收結案」 |
| 11 | 店長看今天的快報 | 營業額 240、進貨金額 90（拒收的不算） |
| 12 | 店員的畫面沒有報表；直接呼叫報表 API | 403：隱藏按鈕只是讓畫面好用，真正的檢查在後端 |

### 5.1 第一次執行前：安裝 Playwright 的瀏覽器（只要一次）

```powershell
dotnet build tests/InventoryApi.E2E
powershell -ExecutionPolicy Bypass -File tests/InventoryApi.E2E/bin/Debug/net10.0/playwright.ps1 install chromium
```

### 5.2 執行

```powershell
$env:E2E_DEMO = "1"
dotnet test tests/InventoryApi.E2E --filter "FullyQualifiedName~DemoWalkthroughTests" --logger "console;verbosity=detailed"
Remove-Item Env:E2E_DEMO   # 結束後移除，之後的 dotnet test 就不會再跳出瀏覽器
```

- 全程約 3.5 分鐘。頁面頂端寫著目前的步驟，下方列出每一次 API 呼叫與狀態碼
- **調整速度**：`$env:E2E_DEMO_SPEED = "2"`（兩倍慢，適合邊講解邊看）或 `"0.5"`（兩倍快）
- **錄影**：每次執行都會錄成 `.webm`，路徑印在測試輸出的「錄影檔：」那一行（預設在 `%TEMP%\inventory-demo-video\`；可用 `$env:E2E_DEMO_VIDEO_DIR` 指定）
- **為什麼要設定 `E2E_DEMO=1`**：沒設定時這個測試會被略過，平常跑 `dotnet test` 或 CI 不會跳出瀏覽器

### 5.3 它是怎麼做的

| 檔案 | 作用 |
|---|---|
| [tests/InventoryApi.E2E/Demo/console.html](../tests/InventoryApi.E2E/Demo/console.html) | 操作台頁面：只呼叫 API、顯示結果，沒有任何業務規則。能不能顯示看權限清單，首頁的排列與配色看角色 |
| [tests/InventoryApi.E2E/DemoWalkthroughTests.cs](../tests/InventoryApi.E2E/DemoWalkthroughTests.cs) | Playwright 腳本：游標一小步一小步移到按鈕上再點擊、一個字一個字輸入；每一步之後斷言畫面上的結果 |

- API 由 E2E 環境啟動（獨立的程序、`InventoryDb_E2E` 資料庫），示範**不會**改到開發資料庫
- 頁面從 `http://demo.local/` 載入，頁面送出的 `/api/*` 由 Playwright 轉送到真正的 API；對瀏覽器來說是同一個網域，所以 API 不需要為了示範開啟 CORS
- Playwright 移動的是虛擬滑鼠，瀏覽器不會畫出游標，所以頁面上放了一個跟著滑鼠移動的箭頭，點擊時出現紅色圓圈

---

## 6. 手動操作 API

1. 啟動 API：`dotnet run --project src/InventoryApi`
2. 在 VS Code 開啟 [src/InventoryApi/InventoryApi.http](../src/InventoryApi/InventoryApi.http)，點每個請求上方的 **Send Request**
3. 依編號順序執行，每個請求的註解寫著預期的結果（例如「應回 409」）

手動操作會改到開發資料庫。想回到只有示範資料的乾淨狀態：

```powershell
dotnet ef database drop -f --project src/InventoryApi
dotnet ef database update --project src/InventoryApi
```

---

## 7. 更換資料庫密碼

密碼外洩，或想定期更換時使用。**重點**：`.env` 的密碼只在**第一次建立**資料庫容器的資料（Docker volume）時使用；之後改 `.env` 不會改變資料庫裡的密碼，必須用 SQL 指令更換，再同步更新 `.env` 與 User Secrets。

```powershell
# 1. 讀出目前的密碼，並用第 2.3 節的指令產生新密碼（存在 $pw）
$old = (Get-Content .env | Where-Object { $_ -like 'DB_PASSWORD=*' }) -replace '^DB_PASSWORD=', ''
#    （在這裡執行第 2.3 節的指令產生 $pw）

# 2. 在資料庫更換密碼
#    密碼放在環境變數，docker exec -e 只寫名稱（值從目前的環境帶入容器），不會出現在命令列參數；
#    sqlcmd 會把環境變數當成腳本變數，$(NEW_SA_PASSWORD) 會被換成它的值（外層用單引號，PowerShell 才不會先展開）
$env:SQLCMDPASSWORD = $old; $env:OLD_SA_PASSWORD = $old; $env:NEW_SA_PASSWORD = $pw
docker exec -e SQLCMDPASSWORD -e OLD_SA_PASSWORD -e NEW_SA_PASSWORD inventory-mssql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b `
  -Q 'ALTER LOGIN sa WITH PASSWORD = N''$(NEW_SA_PASSWORD)'' OLD_PASSWORD = N''$(OLD_SA_PASSWORD)'''
Remove-Item Env:SQLCMDPASSWORD, Env:OLD_SA_PASSWORD, Env:NEW_SA_PASSWORD
#    沒有錯誤訊息就是成功；新密碼和舊密碼相同時會出現 Msg 15115（不能沿用舊密碼）

# 3. 更新 .env 與 User Secrets
[IO.File]::WriteAllText("$PWD\.env", "DB_PASSWORD=$pw`n")
dotnet user-secrets set "ConnectionStrings:Default" "Server=localhost,1433;Database=InventoryDb;User Id=sa;Password=$pw;TrustServerCertificate=True" --project src/InventoryApi
```

**確認成功**：

```powershell
docker exec -e SQLCMDPASSWORD=$pw  inventory-mssql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -h -1 -Q "SELECT 'new ok'"   # 新密碼：new ok
docker exec -e SQLCMDPASSWORD=$old inventory-mssql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -h -1 -Q "SELECT 1"        # 舊密碼：Login failed
dotnet test   # 全部通過，代表 User Secrets 也更新好了
```

> **舊密碼曾經被提交到 Git 時**：更換密碼後，Git 歷史裡的舊密碼就失效了。改寫 Git 歷史（例如 `git filter-repo`）需要強制推送、會影響所有 clone 過的人，只有在密碼無法更換時才需要。

---

## 8. 常見問題

| 狀況 | 原因 | 解決 |
|---|---|---|
| 測試全部失敗、訊息是連線逾時 | 電腦重開後 Docker Desktop 沒有自動啟動 | 啟動 Docker Desktop，再 `docker compose up -d` |
| `Login failed for user 'sa'` | User Secrets 的密碼和資料庫裡的不同；或 Docker volume 是用舊的 `.env` 密碼建立的 | 依[第 7 節](#7-更換資料庫密碼)同步密碼；全新環境也可以 `docker compose down -v` 刪掉 volume 重建（**資料會全部刪除**） |
| SQL Server 容器一啟動就停止 | 密碼不符合複雜度規則 | `docker logs inventory-mssql` 看原因；依[第 2.2 節](#22-密碼規則)重新產生 |
| `找不到 ConnectionStrings:Default` | User Secrets 還沒設定 | 依[第 3.2 節](#32-設定-api-的連線字串與-jwt-金鑰user-secrets)設定 |
| API 啟動時顯示 `Jwt:Key 至少需要 32 個字元` | JWT 金鑰沒設定或太短 | 依第 3.2 節設定（API 刻意在啟動時檢查，不會等到有人登入才出錯） |
| 1433 埠被占用 | 本機另外裝了 SQL Server | 停止本機的 SQL Server 服務，或把 `docker-compose.yml` 與連線字串改成其他埠（例如 `1434:1433`、`localhost,1434`） |
| 畫面示範顯示 `Executable doesn't exist ... chrome.exe` | 還沒安裝 Playwright 的瀏覽器 | 執行[第 5.1 節](#51-第一次執行前安裝-playwright-的瀏覽器只要一次)的指令 |
| 用 `sqlcmd` 新增核准規則被拒絕（`QUOTED_IDENTIFIER`） | 該資料表有篩選索引 | `sqlcmd` 加上 `-I` 參數（API、SSMS 預設都已開啟） |
| 用管線把 SQL 送進 `docker exec -i ... sqlcmd` 時出現 `Incorrect syntax near '﻿'` | Windows PowerShell 5.1 透過管線傳給外部程式時，會在開頭加上 BOM | 改用 `-Q` 搭配環境變數（第 7 節的寫法），不要用管線 |
| Git Bash 執行 `docker exec ... /opt/...` 找不到路徑 | Git Bash 會把 `/opt/...` 轉成 Windows 路徑 | 指令前加上 `MSYS_NO_PATHCONV=1`，或改用 PowerShell |

---

## 9. 安全注意事項

- **`.env` 與 User Secrets 都不進版本控制**；`.env.example` 只放佔位文字。提交前可以用 `git grep -i password` 檢查
- **示範帳號的密碼是公開的**（`Demo@1234`），只能用在本機，部署到正式環境前必須停用或更換
- **SQL Server 的連接埠**：`docker-compose.yml` 目前是 `1433:1433`，同一個網路（例如咖啡廳、公司 Wi-Fi）的其他電腦也連得到這台電腦的 1433 埠，所以密碼一定要是隨機產生的強密碼。想只讓本機連線，可以改成 `127.0.0.1:1433:1433`，同時把連線字串的 `localhost` 改成 `127.0.0.1`（`localhost` 會先嘗試 IPv6 的 `::1`，而 Docker Desktop 在 Windows 上不轉發只綁 IPv4 的埠，會連線逾時）
