-- =====================================================================================
-- PR 2-7 報表查詢的效能量測（加索引前後各執行一次，用 run.py 解析結果）
--
-- 每一段 SQL 都是 EF Core「實際送出」的查詢：用 API 呼叫報表後，從 SQL Server 的查詢快取
-- （sys.dm_exec_query_stats）取出，不是手寫的近似版本。只有「Dapper」那一段是 PR 2-6 的手寫 SQL。
-- 以 sp_executesql 帶參數執行（與應用程式相同），SQL Server 會依參數值編譯執行計畫。
--
-- 量測條件：門市 Bench-005、2026 年 6 月（台灣日期）
--   期間     ＝ UTC 2026-05-31 16:00 ～ 2026-06-30 16:00
--   快報出餐 ＝ 多查前 7 天（和上週同一天比較）：UTC 2026-05-24 16:00 起
-- 每一段開頭的「### 名稱」由 run.py 用來分段統計
-- =====================================================================================
SET NOCOUNT ON;
-- 防呆：只能在效能測試資料庫執行，避免不小心灌進開發資料庫
IF DB_NAME() <> N'InventoryDb_Bench'
    THROW 50001, N'這個腳本只能在效能測試資料庫 InventoryDb_Bench 執行（請用 sqlcmd -d InventoryDb_Bench）', 1;
DECLARE @store int = (SELECT Id FROM Stores WHERE Name = N'Bench-005');
DECLARE @ingredient int = (SELECT MIN(Id) FROM Ingredients WHERE StoreId = @store);
DECLARE @serveStart datetime2 = '2026-05-24T16:00:00', @start datetime2 = '2026-05-31T16:00:00', @end datetime2 = '2026-06-30T16:00:00';

-- 先把資料頁讀進記憶體，之後量到的 CPU 時間不包含第一次從磁碟讀取的時間
-- （邏輯讀取次數與資料是否在記憶體無關，是主要的比較指標）
SELECT COUNT_BIG(*) FROM ServeRecords WITH (NOLOCK);
SELECT COUNT_BIG(*) FROM StockLogs WITH (NOLOCK);
DBCC FREEPROCCACHE WITH NO_INFOMSGS;   -- 清掉舊的執行計畫，每段查詢都重新編譯

SET STATISTICS IO ON;
SET STATISTICS TIME ON;
SET STATISTICS XML ON;

PRINT N'### Q1 每日營運快報：出餐（指定門市）';
EXEC sp_executesql N'SELECT [s0].[Key] AS [Day], COALESCE(SUM([s0].[Quantity]), 0) AS [Servings], COALESCE(SUM(CAST([s0].[Quantity] AS decimal(10,2)) * [s0].[UnitPrice]), 0.0) AS [Sales], COALESCE(SUM(CAST([s0].[Quantity] AS decimal(28,6)) * [s0].[UnitCost]), 0.0) AS [Cost]
FROM (
    SELECT [s].[Quantity], [s].[UnitCost], [s].[UnitPrice], CONVERT(date, DATEADD(hour, CAST(8.0E0 AS int), [s].[CreatedAt])) AS [Key]
    FROM [ServeRecords] AS [s]
    WHERE [s].[StoreId] = @storeId AND [s].[CreatedAt] >= @start AND [s].[CreatedAt] < @end
) AS [s0]
GROUP BY [s0].[Key]', N'@storeId int, @start datetime2, @end datetime2', @storeId = @store, @start = @serveStart, @end = @end;

PRINT N'### Q2 每日營運快報：出餐（Dapper 版本，指定門市）';
EXEC sp_executesql N'SELECT CAST(DATEADD(hour, 8, r.CreatedAt) AS date) AS Day,
       SUM(r.Quantity) AS Servings, SUM(r.Quantity * r.UnitPrice) AS Sales, SUM(r.Quantity * r.UnitCost) AS Cost
FROM ServeRecords r
WHERE r.CreatedAt >= @ServeStart AND r.CreatedAt < @End AND r.StoreId = @StoreId
GROUP BY CAST(DATEADD(hour, 8, r.CreatedAt) AS date)', N'@StoreId int, @ServeStart datetime2, @End datetime2', @StoreId = @store, @ServeStart = @serveStart, @End = @end;

PRINT N'### Q3 每日營運快報：出餐（全部門市）';
EXEC sp_executesql N'SELECT [s0].[Key] AS [Day], COALESCE(SUM([s0].[Quantity]), 0) AS [Servings], COALESCE(SUM(CAST([s0].[Quantity] AS decimal(10,2)) * [s0].[UnitPrice]), 0.0) AS [Sales], COALESCE(SUM(CAST([s0].[Quantity] AS decimal(28,6)) * [s0].[UnitCost]), 0.0) AS [Cost]
FROM (
    SELECT [s].[Quantity], [s].[UnitCost], [s].[UnitPrice], CONVERT(date, DATEADD(hour, CAST(8.0E0 AS int), [s].[CreatedAt])) AS [Key]
    FROM [ServeRecords] AS [s]
    WHERE [s].[CreatedAt] >= @start AND [s].[CreatedAt] < @end
) AS [s0]
GROUP BY [s0].[Key]', N'@start datetime2, @end datetime2', @start = @serveStart, @end = @end;

PRINT N'### Q4 每日營運快報：進貨（指定門市）';
EXEC sp_executesql N'SELECT [s].[Key] AS [Day], COALESCE(SUM([s].[AcceptedQty] * [s].[UnitCost]), 0.0) AS [Amount]
FROM (
    SELECT [g0].[AcceptedQty], [p].[UnitCost], CONVERT(date, DATEADD(hour, CAST(8.0E0 AS int), [g].[ReceivedAt])) AS [Key]
    FROM [GoodsReceipts] AS [g]
    INNER JOIN [GoodsReceiptLines] AS [g0] ON [g].[Id] = [g0].[GoodsReceiptId]
    INNER JOIN [PurchaseOrderLines] AS [p] ON [g].[PurchaseOrderId] = [p].[PurchaseOrderId] AND [g0].[IngredientId] = [p].[IngredientId]
    WHERE [g].[StoreId] = @storeId AND [g].[ReceivedAt] >= @start AND [g].[ReceivedAt] < @end
) AS [s]
GROUP BY [s].[Key]', N'@storeId int, @start datetime2, @end datetime2', @storeId = @store, @start = @start, @end = @end;

PRINT N'### Q5 商品銷售排行（指定門市）';
EXEC sp_executesql N'SELECT [s0].[ProductId], [p].[StoreId], [p].[Name], [s0].[Servings], [s0].[Sales], [s0].[Cost]
FROM (
    SELECT [s].[ProductId], COALESCE(SUM([s].[Quantity]), 0) AS [Servings], COALESCE(SUM(CAST([s].[Quantity] AS decimal(10,2)) * [s].[UnitPrice]), 0.0) AS [Sales], COALESCE(SUM(CAST([s].[Quantity] AS decimal(28,6)) * [s].[UnitCost]), 0.0) AS [Cost]
    FROM [ServeRecords] AS [s]
    WHERE [s].[StoreId] = @storeId AND [s].[CreatedAt] >= @start AND [s].[CreatedAt] < @end
    GROUP BY [s].[ProductId]
) AS [s0]
INNER JOIN [Products] AS [p] ON [s0].[ProductId] = [p].[Id]', N'@storeId int, @start datetime2, @end datetime2', @storeId = @store, @start = @start, @end = @end;

PRINT N'### Q6 食材消耗（指定門市）';
EXEC sp_executesql N'SELECT [i].[Id], [i].[StoreId], [i].[Name], [i].[Unit], -COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Serve'' THEN [s].[Change]
    ELSE 0.0
END), 0.0) AS [Usage], -COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Serve'' THEN [s].[Change] * [s].[UnitCost]
    ELSE 0.0
END), 0.0) AS [Cost], COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Receive'' THEN [s].[Change]
    ELSE 0.0
END), 0.0) AS [Received], COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Adjust'' THEN [s].[Change]
    ELSE 0.0
END), 0.0) AS [Adjusted]
FROM [StockLogs] AS [s]
INNER JOIN [Ingredients] AS [i] ON [s].[IngredientId] = [i].[Id]
WHERE [s].[CreatedAt] >= @start AND [s].[CreatedAt] < @end AND [i].[StoreId] = @storeId
GROUP BY [i].[Id], [i].[StoreId], [i].[Name], [i].[Unit]', N'@storeId int, @start datetime2, @end datetime2', @storeId = @store, @start = @start, @end = @end;

PRINT N'### Q7 門市比較：出餐（全部門市）';
EXEC sp_executesql N'SELECT [s].[StoreId], COALESCE(SUM([s].[Quantity]), 0) AS [Servings], COALESCE(SUM(CAST([s].[Quantity] AS decimal(10,2)) * [s].[UnitPrice]), 0.0) AS [Sales], COALESCE(SUM(CAST([s].[Quantity] AS decimal(28,6)) * [s].[UnitCost]), 0.0) AS [Cost]
FROM [ServeRecords] AS [s]
WHERE [s].[CreatedAt] >= @start AND [s].[CreatedAt] < @end
GROUP BY [s].[StoreId]', N'@start datetime2, @end datetime2', @start = @start, @end = @end;

PRINT N'### Q8 刪除食材前的檢查（有沒有出餐或進貨紀錄）';
EXEC sp_executesql N'SELECT CASE
    WHEN EXISTS (
        SELECT 1
        FROM [StockLogs] AS [s]
        WHERE [s].[IngredientId] = @id AND [s].[Type] <> N''Adjust'') THEN CAST(1 AS bit)
    ELSE CAST(0 AS bit)
END', N'@id int', @id = @ingredient;

PRINT N'### Q9 商品銷售排行（全部門市）';
EXEC sp_executesql N'SELECT [s0].[ProductId], [p].[StoreId], [p].[Name], [s0].[Servings], [s0].[Sales], [s0].[Cost]
FROM (
    SELECT [s].[ProductId], COALESCE(SUM([s].[Quantity]), 0) AS [Servings], COALESCE(SUM(CAST([s].[Quantity] AS decimal(10,2)) * [s].[UnitPrice]), 0.0) AS [Sales], COALESCE(SUM(CAST([s].[Quantity] AS decimal(28,6)) * [s].[UnitCost]), 0.0) AS [Cost]
    FROM [ServeRecords] AS [s]
    WHERE [s].[CreatedAt] >= @start AND [s].[CreatedAt] < @end
    GROUP BY [s].[ProductId]
) AS [s0]
INNER JOIN [Products] AS [p] ON [s0].[ProductId] = [p].[Id]', N'@start datetime2, @end datetime2', @start = @start, @end = @end;

PRINT N'### Q10 食材消耗（全部門市）';
EXEC sp_executesql N'SELECT [i].[Id], [i].[StoreId], [i].[Name], [i].[Unit], -COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Serve'' THEN [s].[Change]
    ELSE 0.0
END), 0.0) AS [Usage], -COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Serve'' THEN [s].[Change] * [s].[UnitCost]
    ELSE 0.0
END), 0.0) AS [Cost], COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Receive'' THEN [s].[Change]
    ELSE 0.0
END), 0.0) AS [Received], COALESCE(SUM(CASE
    WHEN [s].[Type] = N''Adjust'' THEN [s].[Change]
    ELSE 0.0
END), 0.0) AS [Adjusted]
FROM [StockLogs] AS [s]
INNER JOIN [Ingredients] AS [i] ON [s].[IngredientId] = [i].[Id]
WHERE [s].[CreatedAt] >= @start AND [s].[CreatedAt] < @end
GROUP BY [i].[Id], [i].[StoreId], [i].[Name], [i].[Unit]', N'@start datetime2, @end datetime2', @start = @start, @end = @end;

SET STATISTICS XML OFF;
SET STATISTICS TIME OFF;
SET STATISTICS IO OFF;
PRINT N'### END';
