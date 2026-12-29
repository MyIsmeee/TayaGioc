using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TayaGioc.Core;

// Platform and workload descriptions come from the report, never from the replay machine.
public sealed record WorkloadResult(
    string CsvSha256, string Platform, string Workload, string Version, string Scenario,
    string Unit, decimal Completed, DateTimeOffset Start, DateTimeOffset End)
{
    private const int Limit = 32 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string Template(string csvSha256, DateTimeOffset start, DateTimeOffset end)
    {
        CheckRange(start, end);
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1, csvSha256 = Hash(csvSha256), start, end,
            platform = "", workload = "", version = "", scenario = "", unit = "", completed = (decimal?)null
        }, Indented);
    }

    public static WorkloadResult Open(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        long size = file.Length;
        if (size > Limit) throw new InvalidDataException("负载结果超过 32 KiB。");
        var bytes = new byte[(int)size];
        file.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        try { return Parse(Utf8.GetString(bytes)); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("请用 UTF-8 保存负载结果。", ex); }
    }

    public static WorkloadResult Parse(string json)
    {
        try
        {
            if (string.IsNullOrEmpty(json) || json.Length > Limit || Utf8.GetByteCount(json) > Limit)
                throw new InvalidDataException("负载结果为空或超过 32 KiB。");
            using var document = JsonDocument.Parse(json.AsMemory(json[0] == '\uFEFF' ? 1 : 0),
                new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 1 });
            var root = document.RootElement;
            if (root.EnumerateObject().Count() != 10 || root.GetProperty("schemaVersion").GetInt32() != 1)
                throw new InvalidDataException("请保留负载结果模板中的全部字段与版本号，不要增加其他字段。");

            DateTimeOffset Time(string name)
            {
                var field = root.GetProperty(name);
                if (!Regex.IsMatch(field.GetString() ?? "",
                    @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-5][0-9]:[0-5][0-9](\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-5][0-9])\z")
                    || !field.TryGetDateTimeOffset(out var time))
                    throw new InvalidDataException($"{name} 需要带时区的完整时间，秒后最多 7 位小数。");
                return time;
            }

            string Text(string name)
            {
                string value = root.GetProperty(name).GetString() ?? "";
                if (value.Length is 0 or > 128 || value.Trim() != value || !Visible(value))
                    throw new InvalidDataException($"{name} 需填写 1–128 个字符，不能包含首尾空白或控制字符。");
                return value;
            }

            var start = Time("start");
            var end = Time("end");
            CheckRange(start, end);
            var number = root.GetProperty("completed");
            // Check the original precision before conversion so distinct amounts cannot round to the same value.
            if (number.ValueKind != JsonValueKind.Number ||
                !Regex.IsMatch(number.GetRawText(), @"\A[0-9]{1,16}(\.[0-9]{1,9})?\z") ||
                !number.TryGetDecimal(out decimal completed) || completed is < 0.000000001m or > 1_000_000_000_000_000m)
                throw new InvalidDataException("completed 应为 0.000000001 到 10¹⁵ 之间的十进制数，最多 9 位小数，不接受指数。");
            return new(Hash(root.GetProperty("csvSha256").GetString()), Text("platform"), Text("workload"),
                Text("version"), Text("scenario"), Text("unit"), completed, start, end);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException)
        {
            throw new InvalidDataException("负载结果格式错误，请检查编码、字段名、类型及重复项。", ex);
        }
    }

    private static string Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit)
        ? value.ToUpperInvariant() : throw new InvalidDataException("csvSha256 必须是 64 位十六进制字符串。");

    private static void CheckRange(DateTimeOffset start, DateTimeOffset end)
    {
        if (start >= end) throw new InvalidDataException("负载结束时间必须晚于开始时间。");
    }

    internal static bool Visible(string value)
    {
        bool hasBase = false;
        foreach (var rune in value.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator || rune.Value is 0xFFFD or 0x034F or 0x115F or 0x1160
                or 0x2800 or 0x3164 or 0xFFA0) return false;
            if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.SpaceSeparator)) hasBase = true;
        }
        return hasBase;
    }
}
