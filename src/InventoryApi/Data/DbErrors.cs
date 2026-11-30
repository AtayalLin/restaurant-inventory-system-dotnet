using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Data;

/// <summary>
/// 判斷資料庫寫入失敗的原因，讓程式只把「預期中的約束違反」轉成業務結果（例如 409），
/// 其他錯誤（逾時、死結、程式錯誤）照常往外拋，留下紀錄，不會被誤報成錯誤的原因。
/// </summary>
/// <remarks>
/// 使用情境：程式「先檢查、再寫入」之間有空檔，若剛好有別人改了資料，
/// 由資料庫的外鍵或唯一索引擋下寫入。這是第二道防線，第一道是程式自己的檢查。
/// </remarks>
public static class DbErrors
{
    // SQL Server 錯誤碼：547＝違反外鍵或 CHECK 約束；2601、2627＝違反唯一索引或唯一約束
    private static readonly int[] ConstraintErrorNumbers = [547, 2601, 2627];

    /// <summary>
    /// 這次失敗是否為違反「指定名稱」的約束。
    /// 比對約束名稱而不是只看錯誤碼：547 同時涵蓋外鍵與 CHECK 約束，只看錯誤碼會把不相關的錯誤也當成同一種
    /// </summary>
    public static bool IsViolationOf(this DbUpdateException ex, string constraintName) =>
        ex.InnerException is SqlException sql
        && ConstraintErrorNumbers.Contains(sql.Number)
        && sql.Message.Contains(constraintName, StringComparison.OrdinalIgnoreCase);
}
