using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace InventoryApi.Data;

/// <summary>
/// 讓所有 DateTime 欄位在讀寫資料庫時都視為 UTC（在 AppDbContext.ConfigureConventions 全域套用）。
/// </summary>
/// <remarks>
/// 問題：SQL Server 的 datetime2 不記錄時區。程式存進去的是 UTC，但 EF Core 讀回來時
/// DateTime.Kind 是 Unspecified，System.Text.Json 輸出時就不會加上結尾的「Z」，
/// 前端會把它當成本地時間解析，台灣會差 8 小時。
/// 做法：讀取時一律標上 DateTimeKind.Utc；寫入時若誤傳本地時間，先轉成 UTC。
/// </remarks>
public class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    toDatabase => toDatabase.Kind == DateTimeKind.Local ? toDatabase.ToUniversalTime() : toDatabase,
    fromDatabase => DateTime.SpecifyKind(fromDatabase, DateTimeKind.Utc));
