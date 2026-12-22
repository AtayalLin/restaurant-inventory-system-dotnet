# API 一覽

> 從 README 移出的完整 API 與權限表。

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
