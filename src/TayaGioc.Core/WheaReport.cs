using System.Globalization;

namespace TayaGioc.Core;

public sealed record WheaEntry(DateTimeOffset Timestamp, int EventId, int? Level, string ApicId)
{
    // Only the numeric identifier may leave the event reader. In particular,
    // never pass through a raw XML value, a message or a machine name.
    public static string NormalizeApicId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var value = raw.AsSpan().Trim();
        bool hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(hex ? value[2..] : value, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out var id) ? id.ToString(CultureInfo.InvariantCulture) : "";
    }
}

public sealed record WheaReport(
    int Days, DateTimeOffset CheckedAt, IReadOnlyList<WheaEntry> Entries,
    bool Truncated, bool Available, string Note)
{
    public const int Limit = 500;

    // The log reader provides newest records first. Request one extra relevant
    // event to distinguish a full page from an actually truncated result.
    public static WheaReport FromNewest(int days, DateTimeOffset checkedAt, DateTimeOffset? oldestSystemEvent,
        IEnumerable<WheaEntry> records, bool logEnabled = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
        var start = checkedAt.AddDays(-days);
        var rows = records.Where(e => e.Timestamp >= start && e.Timestamp <= checkedAt)
            .Take(Limit + 1).OrderByDescending(e => e.Timestamp).ToArray();
        bool truncated = rows.Length > Limit;
        var notes = new List<string>();
        if (!logEnabled) notes.Add("系统日志已停用，当前记录可能不完整。");
        if (oldestSystemEvent is null) notes.Add("无法确认系统日志是否覆盖整个查询时段。");
        else if (oldestSystemEvent > start) notes.Add("系统日志未覆盖整个查询时段。");
        if (truncated) notes.Add($"匹配超过 {Limit} 条，仅展示最近 {Limit} 条。");
        if (rows.Length == 0) notes.Add("在可读记录中未发现 WHEA 事件，仍需测试验证稳定性。");
        else notes.Add("仅展示事件元数据。APIC ID 不能直接对应 BIOS 核心编号或判定故障原因。");
        return new(days, checkedAt, truncated ? rows[..Limit] : rows, truncated, true, string.Concat(notes));
    }
}
