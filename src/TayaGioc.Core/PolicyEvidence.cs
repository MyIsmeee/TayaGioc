namespace TayaGioc.Core;

// Compare only captured settings. Neither a preview target nor a policy
// comparison establishes the effective behavior of Windows.
public static class PolicyEvidence
{
    public static string[] Diagnostics(DwordEvidence user, DwordEvidence system, uint? productType)
    {
        var systemField = MachineEvidence.Fields.Single(f => f.Rule == "B064");
        string meaning = user.Value == null ? "" : "    ·    " + MachineEvidence.Label("B064", user, productType);
        if (user.Value == 0 && system.Value != 0)
            meaning += productType is uint sku ? $"    ·    产品类型 0x{sku:X}" : "    ·    未取得产品类型";
        // Level 2 is obsolete on Windows 11. Level 0 depends on edition.
        // Compare these codes as stored, but never rank an unsupported request.
        string comparison = (user.Value, system.Value) switch
        {
            (null, _) or (_, null) => "未取得两级完整配置，不推断诊断级别。",
            (> 3, _) or (_, > 3) => "存在未识别值，不比较诊断级别。",
            (var a, var b) when a == b => "两级配置相同，未核实实际发送情况。",
            (1, 3) => "两级配置不同，用户策略更严格。未核实实际发送情况。",
            (3, 1) => "两级配置不同，系统策略更严格。未核实实际发送情况。",
            _ => "两级配置不同，涉及版本限制，不推断实际级别。"
        };
        return
        [
            $"用户策略 · {systemField.Name}    {user.Label}{meaning}",
            MachineEvidence.Describe(systemField, system, productType),
            comparison
        ];
    }

    public static string[] Notifications(RuleState? user, DwordEvidence system)
    {
        string? meaning = system.Value switch { 0 => "显示", 1 => "隐藏", _ => null };
        string suffix = system.Value == null ? "" : "    ·    " + (meaning ?? "未识别");
        string comparison = user is { Status: RuleStatus.Matched, Value: "显示" or "隐藏" } && meaning != null
            ? user.Value == meaning ? "两级配置相同。" : "两级配置不同，未判定优先级。"
            : "未取得两级可比较的配置。";
        return
        [
            $"系统字段 · DisableNotificationCenter    {system.Label}{suffix}",
            $"当前用户 · {user?.Label ?? "未读取"}    ·    {comparison}"
        ];
    }
}
