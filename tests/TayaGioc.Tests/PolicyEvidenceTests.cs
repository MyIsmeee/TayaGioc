using TayaGioc.Core;

internal static class PolicyEvidenceTests
{
    public static void Run(Action<bool, string> check)
    {
        foreach (string id in new[] { "D004", "B064" })
        {
            var pair = FieldInventory.Latest.Where(f => f.Rule == id).ToArray();
            var user = pair.Single(f => f.Scope == "Current");
            var system = pair.Single(f => f.Scope == "System");
            check(pair.Length == 2 && pair.All(f => f.Policy && f.Source == FieldSource.Registry64) &&
                user.Path.StartsWith(@"HKEY_CURRENT_USER\") && system.Path.StartsWith(@"HKEY_LOCAL_MACHINE\") &&
                user.Path.Split('\\', 2)[1].Equals(system.Path.Split('\\', 2)[1], StringComparison.OrdinalIgnoreCase) &&
                user.Name == system.Name && WindowsCatalog.Rules[id].Options("System").Length == 0,
                $"{id} has independent policy sources without adding a system target");
        }

        static DwordEvidence Raw(uint n) => new(n, null);
        static string Compare(uint user, uint system) => PolicyEvidence.Diagnostics(Raw(user), Raw(system), 0x30)[2];
        check(Compare(1, 3).Contains("用户策略更严格") && Compare(3, 1).Contains("系统策略更严格") &&
            Compare(1, 1).Contains("配置相同"), "Diagnostic precedence follows the stricter supported request");
        var pro = PolicyEvidence.Diagnostics(Raw(0), Raw(3), 0x30);
        check(pro[0].Contains("用户策略") && pro[0].Contains("专业版不支持关闭") &&
            pro[1].Contains("系统策略") && pro[1].Contains("可选诊断") &&
            pro[2].Contains("版本限制") && Compare(1, 2).Contains("版本限制") &&
            Compare(0, 2).Contains("版本限制"), "Do not rank edition-limited or obsolete diagnostic levels");
        var unrecognized = PolicyEvidence.Diagnostics(Raw(99), Raw(0), null);
        check(unrecognized[0].Contains("0x00000063") && unrecognized[1].Contains("未取得产品类型") &&
            unrecognized[2].Contains("未识别"), "Retain raw unknown values and missing SKU evidence");

        var hidden = new RuleState(RuleStatus.Matched, "隐藏");
        check(PolicyEvidence.Notifications(hidden, Raw(0))[1].Contains("未判定优先级") &&
            PolicyEvidence.Notifications(hidden, Raw(1))[1].Contains("配置相同") &&
            PolicyEvidence.Notifications(hidden, Raw(2))[0].Contains("未识别") &&
            PolicyEvidence.Notifications(null, Raw(0))[1].Contains("未读取"),
            "Notification comparison uses only observed values and does not assume device precedence");
        foreach (string reason in new[] { "键不存在", "值不存在", "读取失败（Win32 5）", "类型或长度不符" })
        {
            var missing = new DwordEvidence(null, reason);
            var diagnostics = PolicyEvidence.Diagnostics(missing, Raw(1), null);
            var notifications = PolicyEvidence.Notifications(hidden, missing);
            check(diagnostics[0].Contains(reason) && diagnostics[2].Contains("未取得") &&
                PolicyEvidence.Diagnostics(Raw(1), missing, null)[1].Contains(reason) &&
                notifications[0].Contains(reason) && notifications[1].Contains("未取得"),
                $"Missing or unavailable evidence remains explicit for both policy sources: {reason}");
        }
        var draft = new PreferenceDraft(PreferenceSample.Create());
        string Guidance(string id) => CatalogDetails.Inspect(WindowsCatalog.Rules[id], "Current", draft).Guidance;
        check(Guidance("D004").Contains("模板") && Guidance("B062").Contains("B064") &&
            Guidance("B141").Contains("触发器"), "Template applicability and service status limitations");
    }
}
