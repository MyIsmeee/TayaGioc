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
    }
}
