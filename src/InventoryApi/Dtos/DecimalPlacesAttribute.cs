using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Dtos;

/// <summary>
/// 限制小數位數，與資料庫欄位的精確度一致（例如 decimal(10,2) 就標 [DecimalPlaces(2)]）。
/// </summary>
/// <remarks>
/// 沒有這個檢查時，超過的位數會被 SQL Server 自動四捨五入，不會有任何錯誤：
/// 配方用量輸入 0.015 會存成 0.02，每份多扣約 33% 庫存，而且 API 回傳的數字和使用者輸入的不同。
/// 寧可明確回 400，請使用者修正。
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class DecimalPlacesAttribute(int maxPlaces) : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext context)
    {
        // null（未提供）交給 [Required] 或其他規則判斷；decimal? 有值時也會以 decimal 傳進來
        if (value is decimal number && decimal.Round(number, maxPlaces) != number)
        {
            return new ValidationResult(
                $"{context.DisplayName} 最多只能有 {maxPlaces} 位小數",
                context.MemberName is { } member ? [member] : null);
        }
        return ValidationResult.Success;
    }
}
