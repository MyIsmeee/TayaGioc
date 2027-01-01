using System.Text;
using System.Xml.Linq;
using TayaGioc.Core;

internal static class WindowsEvidenceTests
{
    public static void Run(Action<bool, string> check)
    {
        static RuleState Read(string id, string scope, uint type, byte[]? bytes, string? hive = null)
        {
            var absent = new HashSet<XElement>();
            bool? Probe(XElement item)
            {
                if (item.Name == "OSVersion") return true;
                if (item.Name != "RegExist" || (string?)item.Ancestors("rule").Single().Attribute("id") != id)
                    return null;
                if (hive != null && !((string)item.Attribute("Key")!).StartsWith(hive + '\\')) return null;
                if (bytes != null) return CatalogEvidence.Matches(item, type, bytes);
                if (item.Attribute("Type") == null) return false;
                absent.Add(item);
                return null;
            }
            return WindowsCatalog.Evaluate(Probe, absent: absent, build: 26100)[WindowsCatalog.Key(id, scope)];
        }

        static byte[] Text(string value) => Encoding.Unicode.GetBytes(value + '\0');
        foreach (var (scope, hive) in new[] { ("Current", "HKEY_CURRENT_USER"), ("System", "HKEY_LOCAL_MACHINE") })
        {
            RuleState Sensor(byte[]? bytes, uint type = 4) => Read("B053", scope, type, bytes, hive);
            check(Sensor(BitConverter.GetBytes(1)).Label == "关闭" && Sensor(BitConverter.GetBytes(0)).Label == "开启",
                $"Sensor policy polarity and hive for {scope}");
            check(Sensor(null).Status == RuleStatus.Unset && Sensor([1]).Status == RuleStatus.Unknown &&
                Sensor(BitConverter.GetBytes(2)).Status == RuleStatus.Unknown && Sensor(Text("1"), 1).Status == RuleStatus.Unknown,
                "Do not turn missing, truncated, out-of-domain or text values into policy flags");
            foreach (var (raw, label) in new[] { ("all", "开启"), ("off", "关闭"), ("error", "仅错误和崩溃"), ("crash", "仅崩溃") })
                check(Read("B060", scope, 1, Text(raw), hive).Label == label, $"VS Code {scope} policy {raw}");
            check(Read("B060", scope, 1, null, hive).Status == RuleStatus.Unset &&
                Read("B060", scope, 2, Text("off"), hive).Status == RuleStatus.Unknown &&
                Read("B060", scope, 1, Text("OFF"), hive).Status == RuleStatus.Unknown &&
                Read("B060", scope, 1, Text("all\0off"), hive).Status == RuleStatus.Unknown &&
                Read("B060", scope, 1, Encoding.Unicode.GetBytes("off"), hive).Status == RuleStatus.Unknown,
                "Policy values require an exact, terminated string with one recognized level");
        }
        foreach (string id in new[] { "B053", "B060" })
        {
            var old = new PreferenceBackup(2, PreferenceBackup.Format, PreferenceSample.Create(), [])
            {
                Selections = [new(id, "Current", new(RuleStatus.PlanOnly), "开启")]
            };
            var loaded = PreferenceBackup.Decode(old.Encode());
            check(!new PreferenceDraft(old.Original).CanUse(loaded, loaded.Selections!.Single()),
                "Legacy policy drafts remain reviewable without becoming observations");
        }
        foreach (var id in new[] { "D026", "D027", "D028", "D030", "D048" })
            check(Read(id, "Current", 4, null).Status == RuleStatus.Unset, $"{id} absence does not establish a default");
        foreach (var id in new[] { "D063", "D064", "D065", "D066", "D067", "D068" })
            check(Read(id, "System", 4, BitConverter.GetBytes(2)).Status == RuleStatus.Unknown &&
                Read(id, "System", 4, BitConverter.GetBytes(0)).Label == "显示", $"{id} explicit icon codes only");
        foreach (var id in new[] { "D057", "D058", "D113", "D114" })
            check(Read(id, "Current", 4, BitConverter.GetBytes(8)).Status == RuleStatus.Unknown,
                $"{id} nonmatching number has no implicit opposite");
        check(Read("D113", "Current", 4, BitConverter.GetBytes(10)).Label == "开启" &&
            Read("D113", "Current", 4, null).Status == RuleStatus.Unset, "Hexadecimal A is ten, absence is not zero");
        check(Read("D106", "Current", 1, Text("NO")).Label == "关闭" &&
            Read("D106", "Current", 1, Text("maybe")).Status == RuleStatus.Unknown, "Explicit form completion flags");
        check(Read("D039", "System", 2, Text(@"%SystemRoot%\Blank.ico")).Label == "隐藏" &&
            Read("D041", "System", 2, Text("other.ico")).Status == RuleStatus.Unknown,
            "A shell icon override alone cannot establish hiding");
        check(new DwordEvidence(0, null).FastStartupPolicyLabel == "使用本机偏好" &&
            new DwordEvidence(0, null).FastStartupLabel == "关闭" &&
            new DwordEvidence(1, null).FastStartupPolicyLabel == "要求快速启动" &&
            new DwordEvidence(null, "键不存在").FastStartupLabel == "键不存在" &&
            new DwordEvidence(2, null).FastStartupLabel.StartsWith("未识别"), "Separate policy, preference and missing evidence");
        foreach (string id in new[] { "B052", "B096", "B059" })
        {
            check(new DwordEvidence(0, null).MachinePolicyLabel(id) == (id == "B059" ? "退出可选诊断" : "未禁止") &&
                new DwordEvidence(1, null).MachinePolicyLabel(id) == (id == "B059" ? "参与可选诊断" : "禁止"),
                $"{id} machine-only policy polarity");
            check(new DwordEvidence(null, "值不存在").MachinePolicyLabel(id) == "值不存在" &&
                new DwordEvidence(2, null).MachinePolicyLabel(id).StartsWith("未识别") &&
                Read(id, "Current", 4, BitConverter.GetBytes(1)).Status == RuleStatus.PlanOnly,
                $"{id} machine policy cannot be used as a user observation");
        }

        var topics = MachineEvidence.Fields.ToDictionary(field => field.Rule);
        check(!System.Text.Json.JsonSerializer.Serialize(new DwordEvidence(1, null)).Contains("FastStartup"),
            "Do not export startup interpretations on unrelated DWORDs");
        check(topics.Count == 6 && topics.Values.All(field =>
            field.Scope == "System" && field.Source == FieldSource.Registry64 &&
            field.Path.StartsWith(@"HKEY_LOCAL_MACHINE\") && field.Policy == (field.Rule != "B162")),
            "Machine topics have a fixed view, including the power policy outside the Policies branch");
        foreach (var (id, field) in topics)
        {
            var rule = WindowsCatalog.Rules[id];
            check(rule.TopicOnly && rule.Options("Current") is ["加入核对"] && rule.Options("System").Length == 0 &&
                Read(id, "Current", 4, BitConverter.GetBytes(1)).Status == RuleStatus.Reference,
                $"{id} machine evidence does not create a system target or a user observation");
            foreach (string reason in new[] { "键不存在", "值不存在", "类型或长度不符", "读取失败（Win32 5）" })
            {
                var missing = new DwordEvidence(null, reason);
                var text = MachineEvidence.Describe(field, missing);
                check(text.Contains(field.Name) && text.Contains(reason) &&
                    MachineEvidence.Label(id, missing) == (reason.EndsWith("不存在") ? "未配置" : "待核对"),
                    $"{id} preserves absence or unreadable evidence: {reason}");
            }
        }
        static string Label(string id, uint raw) => MachineEvidence.Label(id, new(raw, null));
        check(MachineEvidence.Label("B064", new(0, null), 0x30) == "专业版不支持关闭" &&
            MachineEvidence.Label("B064", new(0, null), 0x65) == "家庭版不支持关闭" &&
            MachineEvidence.Label("B064", new(0, null), 0xFFFF).Contains("限版本") &&
            MachineEvidence.Label("B064", new(1, null), 0x30) == "必需诊断" &&
            MachineEvidence.Label("B019", new(0, null), 0x30) == "启用自动更新",
            "Edition evidence only narrows diagnostic level zero and never confirms adoption");
        foreach (string id in topics.Keys)
            check(MachineEvidence.IsRecognized(id, 0) && MachineEvidence.IsRecognized(id, 1) &&
                MachineEvidence.IsRecognized(id, 2) == (id is "B064" or "B162") &&
                MachineEvidence.IsRecognized(id, uint.MaxValue) == (id == "B162"),
                $"{id} recognition respects the field's domain");
        check(!MachineEvidence.IsRecognized("D126", 1) && MachineEvidence.IsRecognized("B064", 3) &&
            !MachineEvidence.IsRecognized("B064", 4), "Do not apply another rule's policy interpretation");
        foreach (var (id, zero, one) in new[]
        {
            ("B019", "启用自动更新", "停用自动更新"), ("B068", "未禁止清单收集", "禁止清单收集"),
            ("B074", "未禁止反馈通知", "禁止反馈通知"), ("B167", "由用户控制", "关闭功耗节流")
        })
            check(Label(id, 0) == zero && Label(id, 1) == one && Label(id, 2) == "未识别" &&
                MachineEvidence.Describe(topics[id], new(2, null)).Contains("0x00000002"),
                $"{id} only decodes explicit policy values and keeps unrecognized DWORDs");
        check(Label("B064", 0).Contains("限版本") && Label("B064", 1) == "必需诊断" &&
            Label("B064", 2) == "旧版增强" && Label("B064", 3) == "可选诊断" && Label("B064", 4) == "未识别",
            "The legacy enhanced level and edition-dependent setting remain distinct");
        check(Label("B162", 0) == "按规则 20%" && Label("B162", 9) == "按规则 20%" &&
            Label("B162", 10) == "按规则 10%" && Label("B162", 99) == "按规则 90%" &&
            Label("B162", 100) == "停用 MMCSS" && Label("B162", 101) == "按规则 20%" &&
            Label("B162", uint.MaxValue) == "按规则 20%" &&
            MachineEvidence.Describe(topics["B162"], new(99, null)).Contains("99 (0x00000063)"),
            "MMCSS rounding, out-of-range values and the special 100 code preserve the stored DWORD");
    }
}
