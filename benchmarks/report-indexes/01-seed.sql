-- =====================================================================================
-- PR 2-7 報表索引的效能測試資料（灌到獨立的 InventoryDb_Bench 資料庫，不影響開發與測試資料）
--
-- 規模假設：一個中型連鎖，20 家門市、一整年（2026 年）
--   - 每家門市 100 項食材、30 項商品（每項商品的配方用 3 項食材）
--   - 每家門市每天 150 筆出餐（台灣時間 10:00～22:00 平均分布） → 出餐紀錄約 110 萬筆
--   - 每筆出餐扣 3 項食材 → 出餐的庫存異動約 330 萬筆
--   - 每家門市每天 2 次進貨、每次 5 項 → 收貨單約 1.5 萬張、收貨品項約 7.3 萬筆
-- 全部用固定的公式產生（沒有亂數），每次執行的資料都一樣，量測結果可以重現。
--
-- 前提：資料庫已用 dotnet ef database update 套用遷移（資料表是空的，只有種子資料）
-- 執行時間：在一般筆電的 Docker 上大約 1～3 分鐘
-- =====================================================================================
SET NOCOUNT ON;
SET XACT_ABORT ON;
-- 防呆：只能在效能測試資料庫執行，避免不小心灌進開發資料庫
IF DB_NAME() <> N'InventoryDb_Bench'
    THROW 50001, N'這個腳本只能在效能測試資料庫 InventoryDb_Bench 執行（請用 sqlcmd -d InventoryDb_Bench）', 1;

DECLARE @Stores int = 20, @Ingredients int = 100, @Products int = 30, @Days int = 365, @ServesPerDay int = 150;
DECLARE @Start datetime2 = '2026-01-01T00:00:00';   -- UTC（台灣 2026-01-01 08:00）

IF EXISTS (SELECT 1 FROM Stores WHERE Name LIKE N'Bench-%')
    THROW 50000, N'效能測試資料已經存在，請先重建 InventoryDb_Bench', 1;

-- 數字表：1～110 萬，用來以集合的方式一次產生大量資料（不用逐筆迴圈）
DROP TABLE IF EXISTS #n;
SELECT TOP (@Stores * @Days * @ServesPerDay) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n
INTO #n FROM sys.all_objects a CROSS JOIN sys.all_objects b;

-- ---------- 門市與店長 ----------
DROP TABLE IF EXISTS #s;
CREATE TABLE #s (k int PRIMARY KEY, StoreId int, UserId int);
INSERT INTO Stores (Name) SELECT CONCAT(N'Bench-', FORMAT(n, '000')) FROM #n WHERE n <= @Stores;
INSERT INTO #s (k, StoreId) SELECT CAST(RIGHT(Name, 3) AS int), Id FROM Stores WHERE Name LIKE N'Bench-%';
INSERT INTO Users (Username, PasswordHash, Role, StoreId) SELECT CONCAT(N'bench-mgr-', k), N'-', N'Manager', StoreId FROM #s;
UPDATE s SET UserId = u.Id FROM #s s JOIN Users u ON u.Username = CONCAT(N'bench-mgr-', s.k);

-- ---------- 食材：每家門市 100 項，單價 0.01～0.50 元／g ----------
INSERT INTO Ingredients (StoreId, Name, Unit, Stock, SafetyStock, MinOrderQty, EnforceMinOrderQty, UnitCost, MaxStockQty)
SELECT s.StoreId, CONCAT(N'食材-', FORMAT(i.n, '000')), N'g', 100000, 1000, 0, 0, (i.n % 50 + 1) * 0.01, 0
FROM #s s CROSS JOIN #n i WHERE i.n <= @Ingredients;
DROP TABLE IF EXISTS #i;
SELECT StoreId, CAST(RIGHT(Name, 3) AS int) AS k, Id AS IngredientId, UnitCost INTO #i
FROM Ingredients WHERE StoreId IN (SELECT StoreId FROM #s);
CREATE UNIQUE CLUSTERED INDEX cx ON #i (StoreId, k);

-- ---------- 商品：每家門市 30 項，配方 3 項食材（100g、50g、20g） ----------
INSERT INTO Products (StoreId, Name, Price, IsActive, Source)
SELECT s.StoreId, CONCAT(N'商品-', FORMAT(p.n, '00')), 80 + p.n * 5, 1, N'StoreExclusive'
FROM #s s CROSS JOIN #n p WHERE p.n <= @Products;
DROP TABLE IF EXISTS #p;
SELECT StoreId, CAST(RIGHT(Name, 2) AS int) AS k, Id AS ProductId, Price INTO #p
FROM Products WHERE StoreId IN (SELECT StoreId FROM #s);
CREATE UNIQUE CLUSTERED INDEX cx ON #p (StoreId, k);

INSERT INTO RecipeItems (ProductId, IngredientId, Quantity)
SELECT p.ProductId, i.IngredientId, v.qty
FROM #p p
CROSS APPLY (VALUES (0, 100), (1, 50), (2, 20)) v(j, qty)
JOIN #i i ON i.StoreId = p.StoreId AND i.k = ((p.k - 1) * 3 + v.j) % @Ingredients + 1;

-- 每項商品的每份成本（出餐時存下的快照）
DROP TABLE IF EXISTS #pc;
SELECT ri.ProductId, SUM(ri.Quantity * i.UnitCost) AS UnitCost INTO #pc
FROM RecipeItems ri JOIN #i i ON i.IngredientId = ri.IngredientId GROUP BY ri.ProductId;

-- ---------- 出餐紀錄：約 110 萬筆 ----------
-- n → 門市 (n-1)%20、日期 ((n-1)/20)%365、當天第幾筆 (n-1)/(20×365)；
-- 每天 150 筆從 UTC 02:00（台灣 10:00）開始，每 288 秒一筆，到台灣 22:00
INSERT INTO ServeRecords (StoreId, ProductId, Quantity, UnitPrice, UnitCost, CreatedAt)
SELECT s.StoreId, p.ProductId, x.n % 3 + 1, p.Price, pc.UnitCost,
       DATEADD(second, 7200 + ((x.n - 1) / (@Stores * @Days)) * 288, DATEADD(day, ((x.n - 1) / @Stores) % @Days, @Start))
FROM #n x
JOIN #s s ON s.k = (x.n - 1) % @Stores + 1
JOIN #p p ON p.StoreId = s.StoreId AND p.k = x.n % @Products + 1
JOIN #pc pc ON pc.ProductId = p.ProductId;

-- ---------- 出餐的庫存異動：每筆出餐 3 筆，約 330 萬筆 ----------
INSERT INTO StockLogs (IngredientId, Change, Reason, CreatedAt, Type, UnitCost)
SELECT ri.IngredientId, -ri.Quantity * r.Quantity, N'出餐（效能測試資料）', r.CreatedAt, N'Serve', i.UnitCost
FROM ServeRecords r
JOIN RecipeItems ri ON ri.ProductId = r.ProductId
JOIN #i i ON i.IngredientId = ri.IngredientId
WHERE r.StoreId IN (SELECT StoreId FROM #s);

-- ---------- 進貨：每家門市每天 2 張已到齊的叫貨單，每張 5 項 ----------
DROP TABLE IF EXISTS #o;
SELECT x.n AS m, s.StoreId, s.UserId,
       DATEADD(hour, 3 + (x.n - 1) / (@Stores * @Days) * 4, DATEADD(day, ((x.n - 1) / @Stores) % @Days, @Start)) AS At
INTO #o FROM #n x JOIN #s s ON s.k = (x.n - 1) % @Stores + 1
WHERE x.n <= @Stores * @Days * 2;

INSERT INTO PurchaseOrders (StoreId, Status, Note, CreatedByUserId, CreatedAt, SubmittedAt, ApprovalLevel, ApprovalReason,
                            ApprovedByUserId, ApprovedAt, ApprovedByRole, OverReceiptTolerancePercent)
SELECT StoreId, N'Received', CONCAT(N'bench-', m), UserId, At, At, N'Owner', N'效能測試資料', 1, At, N'Owner', 0 FROM #o;

DROP TABLE IF EXISTS #oid;
SELECT o.m, po.Id AS OrderId INTO #oid FROM #o o JOIN PurchaseOrders po ON po.Note = CONCAT(N'bench-', o.m);

INSERT INTO PurchaseOrderLines (PurchaseOrderId, IngredientId, OrderedQty, ReceivedQty, UnitCost)
SELECT oid.OrderId, i.IngredientId, 1000, 1000, i.UnitCost
FROM #o o JOIN #oid oid ON oid.m = o.m
CROSS APPLY (VALUES (0), (1), (2), (3), (4)) v(j)
JOIN #i i ON i.StoreId = o.StoreId AND i.k = (o.m * 5 + v.j) % @Ingredients + 1;

INSERT INTO GoodsReceipts (PurchaseOrderId, StoreId, ReceivedByUserId, ReceivedAt, ReceivedByOrderer, Note)
SELECT oid.OrderId, o.StoreId, o.UserId, DATEADD(hour, 1, o.At), 1, CONCAT(N'bench-', o.m)
FROM #o o JOIN #oid oid ON oid.m = o.m;

INSERT INTO GoodsReceiptLines (GoodsReceiptId, IngredientId, AcceptedQty, RejectedQty)
SELECT g.Id, ol.IngredientId, 1000, 0
FROM GoodsReceipts g JOIN PurchaseOrderLines ol ON ol.PurchaseOrderId = g.PurchaseOrderId
WHERE g.Note LIKE N'bench-%';

INSERT INTO StockLogs (IngredientId, Change, Reason, CreatedAt, Type, UnitCost, GoodsReceiptId)
SELECT gl.IngredientId, gl.AcceptedQty, N'進貨（效能測試資料）', g.ReceivedAt, N'Receive', ol.UnitCost, g.Id
FROM GoodsReceipts g
JOIN GoodsReceiptLines gl ON gl.GoodsReceiptId = g.Id
JOIN PurchaseOrderLines ol ON ol.PurchaseOrderId = g.PurchaseOrderId AND ol.IngredientId = gl.IngredientId
WHERE g.Note LIKE N'bench-%';

-- 更新統計資訊：讓 SQL Server 依真實的資料分布選擇執行計畫
UPDATE STATISTICS ServeRecords WITH FULLSCAN;
UPDATE STATISTICS StockLogs WITH FULLSCAN;
UPDATE STATISTICS GoodsReceipts WITH FULLSCAN;
UPDATE STATISTICS GoodsReceiptLines WITH FULLSCAN;
UPDATE STATISTICS PurchaseOrderLines WITH FULLSCAN;

SELECT N'ServeRecords' AS 資料表, COUNT(*) AS 筆數 FROM ServeRecords
UNION ALL SELECT N'StockLogs', COUNT(*) FROM StockLogs
UNION ALL SELECT N'GoodsReceipts', COUNT(*) FROM GoodsReceipts
UNION ALL SELECT N'GoodsReceiptLines', COUNT(*) FROM GoodsReceiptLines;
