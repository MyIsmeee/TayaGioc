namespace TayaGioc.Core;

// Machine observations attached to a topic. These never become a Current
// preference or evidence of the effective state of a service or application.
public static class MachineEvidence
{
    private const string Policies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\";
    public static IReadOnlyList<FieldLocator> Fields { get; } = Array.AsReadOnly<FieldLocator>(
    [
        new("B019", "System", FieldSource.Registry64, Policies + @"WindowsUpdate\AU", "NoAutoUpdate"),
        new("B064", "System", FieldSource.Registry64, Policies + "DataCollection", "AllowTelemetry"),
        new("B068", "System", FieldSource.Registry64, Policies + "AppCompat", "DisableInventory"),
        new("B074", "System", FieldSource.Registry64, Policies + "DataCollection", "DoNotShowFeedbackNotifications"),
        new("B162", "System", FieldSource.Registry64,
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness"),
        new("B167", "System", FieldSource.Registry64,
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff")
    ]);

    public static bool IsRecognized(string id, uint raw) => Meaning(id, raw) != null;

    public static string Label(string id, DwordEvidence value, uint? productType = null)
    {
        if (value.Value is not uint raw)
            return value.Reason is "键不存在" or "值不存在" ? "未配置" : "待核对";
        // PRODUCT_PROFESSIONAL / N and PRODUCT_CORE variants cannot use
        // level zero. Unknown product codes do not establish eligibility.
        return (id, raw, productType) switch
        {
            ("B064", 0, 0x30 or 0x31) => "专业版不支持关闭",
            ("B064", 0, 0x62 or 0x63 or 0x64 or 0x65) => "家庭版不支持关闭",
            _ => Meaning(id, raw) ?? "未识别"
        };
    }

    private static string? Meaning(string id, uint raw) => (id, raw) switch
    {
        ("B019", 0) => "启用自动更新",
        ("B019", 1) => "停用自动更新",
        ("B064", 0) => "请求关闭（限版本）",
        ("B064", 1) => "必需诊断",
        ("B064", 2) => "旧版增强",
        ("B064", 3) => "可选诊断",
        ("B068", 0) => "未禁止清单收集",
        ("B068", 1) => "禁止清单收集",
        ("B074", 0) => "未禁止反馈通知",
        ("B074", 1) => "禁止反馈通知",
        // The documented MMCSS interpretation is distinct from CPU usage.
        ("B162", 100) => "停用 MMCSS",
        ("B162", < 10 or > 100) => "按规则 20%",
        ("B162", _) => $"按规则 {raw / 10 * 10}%",
        ("B167", 0) => "由用户控制",
        ("B167", 1) => "关闭功耗节流",
        _ => null
    };

    public static string Describe(FieldLocator field, DwordEvidence value, uint? productType = null)
    {
        var source = field.Policy ? "系统策略" : "系统配置";
        var meaning = value.Value == null ? "" : "    ·    " + Label(field.Rule, value, productType);
        if (field.Rule == "B064" && value.Value == 0)
            meaning += productType is uint sku ? $"    ·    产品类型 0x{sku:X}" : "    ·    未取得产品类型";
        return $"{source} · {field.Name}    {value.Label}{meaning}";
    }
}
