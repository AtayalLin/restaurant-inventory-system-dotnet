using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventoryApi.Dtos;

/// <summary>
/// 只接受「有寫明時區」的時間（結尾是 Z 或 +08:00 這類 offset），例如 2026-12-06T09:30:00+08:00（PR 2-11）。
/// </summary>
/// <remarks>
/// 預設的 System.Text.Json 遇到沒有時區的時間（2026-12-06T09:30:00），會套用伺服器的本機時區：
/// 台灣的開發機是 +08:00、Docker 容器通常是 UTC，同一個請求在不同機器上會差 8 小時。
/// 盤點的系統數量依這個時間回推，差 8 小時就會把一整天的出餐算錯，所以沒有時區就回 400，請前端明確送出
/// </remarks>
public sealed class ExplicitOffsetDateTimeConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        if (text is null || !ExplicitOffset.IsMatch(text)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            throw new JsonException("時間必須寫明時區，例如 2026-12-06T09:30:00+08:00 或 2026-12-06T01:30:00Z");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("O", CultureInfo.InvariantCulture));

    /// <summary>
    /// 完整比對格式：日期、T／t／空白、時間（秒與小數可省略）、結尾是 Z 或 ±hh:mm（ISO 8601／RFC 3339）。
    /// 不用「找分隔字元再看結尾」：前面多一個空白就會把日期裡的 - 誤認成時區
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex ExplicitOffset = new(
        @"^\d{4}-\d{2}-\d{2}[Tt ]\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?([Zz]|[+-]\d{2}:\d{2})$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
