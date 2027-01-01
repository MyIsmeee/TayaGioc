using System.Text;
using System.Text.Json;
using TayaGioc.Core;

internal static class FieldSnapshotTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var fields = FieldInventory.All;
        var draft = new PreferenceDraft(PreferenceSample.Create());
        draft.Catalog.Select("B060", "Current", "仅崩溃");
        var detail = CatalogDetails.Inspect(WindowsCatalog.Rules["B060"], "Current", draft);
        check(detail.Original?.Status == RuleStatus.Offline && detail.Target == "仅崩溃" &&
            detail.Activation.ReopenApp == ActivationNeed.MayRequire && detail.Tooltip.Contains("TelemetryLevel"),
            "Policy metadata distinguishes original and candidate");
        check(WindowsMenu.Pages.SelectMany(p => p.Rules).All(rule => rule.Scopes.All(scope =>
            CatalogDetails.Inspect(rule, scope, draft).Category == WindowsMenu.ForRule(rule.Id).Path)),
            "All expanded menu details are available per scope");
        CatalogDetails Inspect(string rule, string scope = "Current") =>
            CatalogDetails.Inspect(WindowsCatalog.Rules[rule], scope, draft);
        var notification = Inspect("D004");
        check(notification.Activation == new ActivationRequirements(RestartSystem: ActivationNeed.Required) &&
            notification.Guidance.Contains("系统重启") && notification.Tooltip.Contains("注销 未核实") &&
            Inspect("D004", "Default").Activation == new ActivationRequirements(),
            "Action Center reboot guidance never implies a sign out or a template change");
        check(Inspect("B057").Activation.ReopenApp == ActivationNeed.MayRequire &&
            Inspect("D153", "System").Activation.RestartSystem == ActivationNeed.Unknown &&
            Inspect("D154", "System").Guidance.Contains("快速启动"),
            "Process inheritance and startup behavior are distinct from reboot requirements");
        check(Inspect("D122", "System").Guidance.Contains("AUOptions") &&
            Inspect("D126", "System").Guidance.Contains("B019") &&
            Inspect("B064").Guidance.Contains("从严") && Inspect("B068").Guidance.Contains("体验改善计划"),
            "Policy guidance identifies related settings and limits");
        check(MachineEvidence.Fields.All(f => Inspect(f.Rule) is
            { Guidance.Length: > 0, Current.Status: RuleStatus.Reference, Target: null }),
            "Machine evidence never turns a topic into an observed user preference");
        var policies = WindowsCatalog.Evaluate(null);
        foreach (var rule in new[] { "B053", "B060" })
        {
            policies[rule + "/Current"] = new(RuleStatus.Matched, "开启");
            policies[rule + "/System"] = new(RuleStatus.Matched, "关闭");
            draft.Catalog.Refresh(policies);
            var policy = Inspect(rule);
            check(policy.Guidance.Contains("两级配置不同") && policy.Guidance.Contains("系统策略优先") == (rule == "B060") &&
                Inspect(rule, "System").Guidance == policy.Guidance && policy.Current.Value == "开启",
                "Only VS Code reports known system precedence without replacing user evidence");
            policies[rule + "/System"] = new(RuleStatus.Unknown);
            draft.Catalog.Refresh(policies);
            check(Inspect(rule).Guidance.Contains("未能判定"), "Unknown policy cannot establish an effective value");
        }
        var observations = new CatalogObservations("other");
        var group = WindowsCatalog.Rules["B077"];
        observations.Tasks[group.TaskNames[0]] = "已停用";
        check(observations.Describe(group).First().StartsWith("已停用") &&
            observations.Describe(group).Last().StartsWith("未读取") &&
            observations.CliProcess == "未识别" && new CatalogObservations(null).CliProcess == "未设置",
            "Do not guess unknown task state or echo arbitrary environment content");
        check(fields.DistinctBy(f => f.Id).Count() == fields.Count && fields.All(f =>
            f.Scope is "Current" or "System" && WindowsMenu.ForRule(f.Rule) != null), "Fixed field manifest");
        check(fields.Count(f => f.Source == FieldSource.TaskEnabled) == 21 &&
            fields.Count(f => f.Source == FieldSource.ServiceStart) == 9 &&
            fields.Count(f => f.Rule == "INPUT-01") == 3 &&
            fields.Count(f => f.Rule == "D046") == 14 && fields.Count(f => f.Rule == "D046" &&
                f.Source == FieldSource.Registry32) == 7, "Members, service modes and registry views");
        check(fields.Count(f => f.Rule is "B053" or "B060" && f.Policy) == 4, "User and system policy evidence");
        var rows = fields.Select(f => new FieldReading(f.Id, FieldKind.Unavailable, Issue: FieldIssue.AccessDenied)).ToArray();
        var original = new FieldSnapshot(FieldSnapshot.Format, 1, DateTimeOffset.UtcNow, 26100, 0, rows);
        var id = fields[0].Id;
        FieldReading Raw(uint type, params byte[] data) => FieldReading.Registry(id, 0, 0, type, data);
        var cases = new[]
        {
            FieldReading.Registry(id, 2, 0, 0, []), FieldReading.Registry(id, 0, 2, 0, []),
            Raw(4, 0, 0, 0, 0), Raw(11, 255, 255, 255, 255, 255, 255, 255, 255),
            Raw(1, 0, 0), Raw(3), Raw(3, 0, 255), Raw(1, Encoding.Unicode.GetBytes("文本\0"))
        };
        check(cases[0].Kind == FieldKind.MissingKey && cases[1].Kind == FieldKind.MissingValue &&
            cases[2].Data == "0" && cases[3].Data == "18446744073709551615" && cases[4].Data == "" &&
            cases[5].Data == "" && cases[6].Data == "00FF" && cases[7].Data == "文本", "Typed registry values");
        check(Raw(4, 0).Issue == FieldIssue.InvalidData && Raw(1, 65, 0).Issue == FieldIssue.InvalidData &&
            Raw(1, 0, 0, 0, 0).Issue == FieldIssue.InvalidData && Raw(2).Issue == FieldIssue.UnsupportedType &&
            FieldReading.Registry(id, 5, 0, 0, []).Issue == FieldIssue.AccessDenied &&
            FieldReading.Registry(id, 0, 234, 3, []).Issue == FieldIssue.TooLarge, "Preserve failed probe reasons");
        foreach (var value in cases)
        {
            rows[0] = value;
            check(FieldSnapshot.Decode(original.Encode()).Fields.SequenceEqual(rows), "Evidence round trip");
        }
        var task = fields.First(f => f.Source == FieldSource.TaskEnabled);
        var scheme = fields.Single(f => f.Source == FieldSource.ActiveScheme);
        void Set(FieldLocator locator, FieldKind kind, string data) =>
            rows[Array.IndexOf(rows, rows.Single(row => row.Id == locator.Id))] = new(locator.Id, kind, data);
        Set(task, FieldKind.Flag, "0");
        Set(scheme, FieldKind.Scheme, Guid.NewGuid().ToString("D"));
        var copy = FieldSnapshot.Decode(original.Encode());
        var shared = fields.First(f => f.Rule == "D045");
        Set(shared, FieldKind.String, "Show");
        reject(() => original.Encode(), "Shared registration cannot disagree across groups");
        rows[Array.FindIndex(rows, item => item.Id == shared.Id)] = copy.Fields.Single(item => item.Id == shared.Id);
        check(fields.Count(f => f.Merged) == 16 && fields.Count == 118, "Merged class views retain provenance");
        Array.Reverse(copy.Fields);
        check(original.Compare(copy).Count(c => c.Difference == FieldDifference.Same) == 3 &&
            original.Compare(copy).Any(c => c.Difference == FieldDifference.Unknown), "Order independent, absence of proof");
        Set(task, FieldKind.Flag, "1");
        Set(scheme, FieldKind.Scheme, Guid.NewGuid().ToString("D"));
        rows[0] = cases[4];
        check(original.Compare(copy).Count(c => c.Difference == FieldDifference.Changed) == 3, "Type and member drift");
        check(original.Compare(copy with { Session = 1 }).All(c => c.Difference == FieldDifference.OtherContext) &&
            original.Compare(copy with { Build = 26300 }).All(c => c.Difference == FieldDifference.OtherContext), "Environment drift");
        using var report = JsonDocument.Parse(original.DifferenceReport(copy));
        check(report.RootElement.GetProperty("groups").EnumerateArray().All(g => g.GetProperty("requiresReview").GetBoolean()),
            "Any unavailable member or drift requires manual review");
        reject(() => FieldSnapshot.Decode(original.DifferenceReport(copy)), "Diff is not an original");
        reject(() => FieldSnapshot.Decode(new byte[FieldSnapshot.MaxBytes + 1]), "Bounded field file");
        reject(() => (original with { Fields = rows[1..] }).Encode(), "Incomplete inventory");
        var json = Encoding.UTF8.GetString(original.Encode());
        foreach (string extra in new[] { "\"kind\":\"fake\",", "\"path\":\"other\",", "\"applied\":true," })
            reject(() => FieldSnapshot.Decode(Encoding.UTF8.GetBytes(json.Insert(1, extra))), "Unknown or duplicate property");
        foreach (var bad in new FieldReading[]
        {
            rows[1], new("other", FieldKind.String, ""), new(id, FieldKind.Binary, "0"),
            new(id, FieldKind.Dword, "-1"), new(id, FieldKind.Qword, "18446744073709551616"),
            new(id, FieldKind.Unavailable), new(id, FieldKind.MissingKey, ""), new(id, FieldKind.Flag, "1")
        })
        {
            rows[0] = bad;
            reject(() => original.Encode(), "Bad field identity, type, value or reason");
        }
        rows[0] = cases[0];
        Set(task, FieldKind.Flag, "2");
        reject(() => original.Encode(), "Invalid task state");
        Set(task, FieldKind.Flag, "1");
        Set(scheme, FieldKind.Scheme, Guid.Empty.ToString("D"));
        reject(() => original.Encode(), "Invalid scheme");
        foreach (string rule in new[] { "B053", "B060" })
        {
            var legacy = new CatalogSelection(rule, "Current", new(RuleStatus.PlanOnly), "关闭");
            legacy.Validate();
            reject((legacy with { Scope = "System" }).Validate, "Legacy intention is user-only");
            reject((legacy with { Target = "仅崩溃" }).Validate, "Legacy intention cannot assert new vocabulary");
        }
    }
}
