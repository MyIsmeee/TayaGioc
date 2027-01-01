using System.Globalization;
using System.Text;

namespace TayaGioc.Core;

public sealed record FieldReviewRow(string FieldId, string Id, string Scope, string Name, string Field,
    string Before, string Now, string Verdict, string Detail, FieldDifference Difference,
    bool Missing, bool Unavailable, bool RequiresReview, bool Policy, bool Merged, bool NotCollected)
{
    public string ScopeName => WindowsCatalog.ScopeName(Scope);
}

public sealed class FieldReview
{
    private static readonly (WindowsMenu.Entry Entry, FieldLocator Field)[] Order = WindowsMenu.All
        .GroupJoin(FieldInventory.Latest, entry => entry.Id, field => field.Rule,
            (entry, fields) => fields.Select(field => (entry, field))).SelectMany(group => group).ToArray();

    public FieldReviewRow[] Rows { get; }
    public string Summary { get; }

    public FieldReview(FieldSnapshot original, FieldSnapshot current)
    {
        var changes = original.Compare(current).ToDictionary(change => change.Id);
        Rows = Order.Where(item => changes.ContainsKey(item.Field.Id)).Select(item =>
        {
            var change = changes[item.Field.Id];
            return Describe(item.Entry, item.Field, change.Current, change);
        }).ToArray();
        int changed = Rows.Count(r => r.Difference == FieldDifference.Changed);
        int unknown = Rows.Count(r => r.Difference is FieldDifference.OtherContext or FieldDifference.Unknown);
        Summary = $"{Rows.Length} 项    ·    有变化 {changed}    ·    无法比较 {unknown}    ·    需复核 {Rows.Count(r => r.RequiresReview)}";
    }

    public static FieldReviewRow[] Inspect(FieldSnapshot snapshot)
    {
        var readings = snapshot.Validate();
        return Order.Where(item => readings.ContainsKey(item.Field.Id))
            .Select(item => Describe(item.Entry, item.Field, readings[item.Field.Id], null)).ToArray();
    }

    private static FieldReviewRow Describe(WindowsMenu.Entry entry, FieldLocator field,
        FieldReading current, FieldChange? change)
    {
        var original = change?.Original;
        static bool Missing(FieldReading? value) => value?.Kind is FieldKind.MissingKey or FieldKind.MissingValue;
        static bool Failed(FieldReading? value) => value is { Kind: FieldKind.Unavailable, Issue: not FieldIssue.NotCollected };
        bool missing = Missing(original) || Missing(current);
        bool unavailable = Failed(original) || Failed(current);
        bool notCollected = original?.Issue == FieldIssue.NotCollected || current.Issue == FieldIssue.NotCollected;
        bool review = change?.RequiresReview ?? (unavailable || field.Merged || field.Policy && !missing);
        string verdict = change?.Difference switch
        {
            FieldDifference.OtherContext => "环境不同",
            FieldDifference.Unknown => "无法比较",
            FieldDifference.Changed => "有变化",
            FieldDifference.Same => review ? "一致待核" : "一致",
            _ when unavailable => "未读取",
            _ when missing => current.Kind == FieldKind.MissingKey ? "缺键" : "缺值",
            _ when field.Merged => "合并视图",
            _ when field.Policy => "策略值",
            _ => "已读取"
        };
        string path = field.Source switch
        {
            FieldSource.ServiceStart => @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + field.Path + @"\Start",
            FieldSource.TaskEnabled => @"\Microsoft\Windows\" + field.Label,
            _ => field.Label
        };
        var detail = new StringBuilder()
            .AppendLine($"{field.Rule} · {entry.Name} · {WindowsCatalog.ScopeName(field.Scope)}")
            .AppendLine(path);
        if (original != null) detail.AppendLine("原记录    " + Format(original, false));
        detail.Append("读数    " + Format(current, false));
        if (change?.Difference == FieldDifference.OtherContext)
            detail.Append("\n系统版本或会话不同，未判定配置变化。");
        if (field.Merged) detail.Append("\n用户和计算机的合并视图，来源需复核。");
        if (field.Policy) detail.Append("\n策略字段，不能据此确认实际生效状态。");
        if (field.Source == FieldSource.ServiceStart) detail.Append("\n启动配置不能证明服务正在运行。");
        if (field.Name == "DelayedAutoStart") detail.Append("\n延迟只适用于自动启动，不能确定启动时刻。");
        string before = original == null ? "—" : Format(original);
        string now = Format(current);
        // Keep the actual differing part visible when truncation hides a change.
        if (change?.Difference == FieldDifference.Changed && before == now &&
            original?.Data is { } left && current.Data is { } right)
        {
            int offset = left.AsSpan().CommonPrefixLength(right.AsSpan());
            if (current.Kind == FieldKind.Scheme)
            {
                int start = Math.Clamp(offset - 4, 0, left.Length - 8);
                before = "GUID …" + left.Substring(start, 8) + "…";
                now = "GUID …" + right.Substring(start, 8) + "…";
            }
            else if (current.Kind == FieldKind.Binary)
                detail.Append($"\n首个差异在第 {offset / 2 + 1} 字节。");
            else if (current.Kind == FieldKind.String)
                detail.Append($"\n首个差异在第 {offset + 1} 个 UTF-16 代码单元。");
        }
        return new(field.Id, field.Rule, field.Scope, entry.Name, ShortName(field),
            before, now, verdict, detail.ToString(),
            change?.Difference ?? FieldDifference.Unknown, missing, unavailable, review, field.Policy, field.Merged, notCollected);
    }

    // Similar settings often have the same value name in two registry views
    // or multiple keys. Keep that distinction visible even in the narrow view.
    public static string ShortName(FieldLocator field)
    {
        string view = field.Source == FieldSource.Registry32 ? "32 位" : "64 位";
        return field.Source switch
        {
            FieldSource.TaskEnabled => field.Path[(field.Path.LastIndexOf('\\') + 1)..],
            FieldSource.ServiceStart => field.Path + " · Start",
            FieldSource.SessionFlag => "会话开关",
            FieldSource.ActiveScheme => "活动计划",
            _ when field.Rule == "D012" => field.Path.EndsWith(@"\DWM", StringComparison.Ordinal) ? "窗口颜色" : "个性化颜色",
            _ when field.Rule == "D035" => field.Policy ? "系统策略" : "登录偏好",
            _ when field.Rule == "D153" => field.Policy ? "强制策略" : "快速启动偏好",
            _ when field.Rule == "D042" => field.Path.Contains(@"\Background\", StringComparison.Ordinal) ? "目录背景" : "目录",
            _ when field.Name == "ThisPCPolicy" => $"{view} · {field.Path.Substring(field.Path.LastIndexOf('{') + 1, 8)}",
            _ when field.Merged => $"{view} · {field.Name}",
            _ => field.Name
        };
    }

    public static string Format(FieldReading reading, bool compact = true)
    {
        string data = reading.Data ?? "";
        return reading.Kind switch
        {
            FieldKind.MissingKey => "键不存在",
            FieldKind.MissingValue => "值不存在",
            FieldKind.Dword => "DWORD " + data,
            FieldKind.Qword => "QWORD " + data,
            FieldKind.String => data.Length == 0 ? "空字符串" : $"字符串 “{SafeText(data, compact ? 12 : 160)}”",
            FieldKind.Binary => data.Length == 0 ? "空二进制" :
                $"二进制 {SafeText(data, compact ? 12 : 128)}（{data.Length / 2} 字节）",
            FieldKind.Flag => data switch { "1" => "已启用", "0" => "已停用", _ => "未知标志" },
            FieldKind.Scheme => compact && data.Length > 16 ? $"GUID {data[..8]}…{data[^4..]}" : $"GUID {data}",
            _ => reading.Issue switch
            {
                FieldIssue.AccessDenied => "无读取权限",
                FieldIssue.UnsupportedType => "类型未支持",
                FieldIssue.InvalidData => "数据无效",
                FieldIssue.TooLarge => "超过读取上限",
                FieldIssue.NotFound => "未找到对象",
                FieldIssue.NotCollected => "该版本未采集",
                _ => "查询失败"
            }
        };
    }

    // Imported strings may contain controls, paragraph breaks or directional
    // overrides. Bound the rendered length, including any escaped sequences.
    private static string SafeText(string value, int limit)
    {
        var result = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            bool escape = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            string? escaped = escape ? $"\\u{{{rune.Value:X}}}" : rune.Value == '\\' ? "\\\\" : null;
            if (result.Length + (escaped?.Length ?? rune.Utf16SequenceLength) > limit)
                return result.Append('…').ToString();
            if (escaped != null) result.Append(escaped);
            else result.Append(rune);
        }
        return result.ToString();
    }
}
