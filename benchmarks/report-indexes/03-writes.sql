-- =====================================================================================
-- PR 2-7 索引對寫入的影響：索引讓查詢變快，但每次出餐都要多維護幾個索引。
-- 在交易中寫入 5 萬筆出餐紀錄與 15 萬筆庫存異動（約全連鎖 17 天的出餐量），量完就回滾，資料不會留下。
-- 重複 3 次，印出每次的毫秒數；加索引前後各執行一次比較（同一台機器上比較才有意義）。
-- =====================================================================================
SET NOCOUNT ON;
-- 防呆：只能在效能測試資料庫執行，避免不小心灌進開發資料庫
IF DB_NAME() <> N'InventoryDb_Bench'
    THROW 50001, N'這個腳本只能在效能測試資料庫 InventoryDb_Bench 執行（請用 sqlcmd -d InventoryDb_Bench）', 1;
DECLARE @round int = 1, @t0 datetime2, @ms int;
WHILE @round <= 3
BEGIN
    CHECKPOINT;
    BEGIN TRAN;
    SET @t0 = SYSDATETIME();

    INSERT INTO ServeRecords (StoreId, ProductId, Quantity, UnitPrice, UnitCost, CreatedAt)
    SELECT TOP (50000) StoreId, ProductId, Quantity, UnitPrice, UnitCost, DATEADD(year, 1, CreatedAt)
    FROM ServeRecords ORDER BY Id;

    INSERT INTO StockLogs (IngredientId, Change, Reason, CreatedAt, Type, UnitCost)
    SELECT TOP (150000) IngredientId, Change, Reason, DATEADD(year, 1, CreatedAt), Type, UnitCost
    FROM StockLogs WHERE Type = N'Serve' ORDER BY Id;

    SET @ms = DATEDIFF(millisecond, @t0, SYSDATETIME());
    ROLLBACK;
    PRINT CONCAT(N'### 第 ', @round, N' 次：', @ms, N' ms');
    SET @round += 1;
END
