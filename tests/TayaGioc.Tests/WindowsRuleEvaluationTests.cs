using System.Xml.Linq;
using TayaGioc.Core;

internal static class WindowsRuleEvaluationTests
{
    public static void Run(Action<bool, string> check)
    {
        var rules = WindowsCatalog.Rules;
        var sample = WindowsCatalog.Evaluate(null, build: 26100);
        check(sample["D003/Current"].Status == RuleStatus.Inapplicable &&
            sample["D003/Default"].Status == RuleStatus.Inapplicable &&
            sample["D023/Default"].Status == RuleStatus.Inapplicable &&
            sample["D024/Default"].Status == RuleStatus.Template,
            "OS gates apply to offline preferences and new-user templates");
        check(rules["D023"].AppliesToBuild(16298) && !rules["D023"].AppliesToBuild(16299) &&
            !rules["D024"].AppliesToBuild(16298) && rules["D024"].AppliesToBuild(16299),
            "Adjacent build limits do not overlap");
        var simulated = WindowsCatalog.Evaluate(e => e.Name == "OSVersion" ?
            WindowsCatalog.VersionMatches(e, new Version(10, 0, 26100)) : null);
        check(simulated["D003/Default"].Status == RuleStatus.Inapplicable &&
            simulated["D023/Default"].Status == RuleStatus.Inapplicable &&
            simulated["D024/Current"].Status == RuleStatus.Unknown &&
            simulated["D024/Default"].Status == RuleStatus.Template,
            "A missing current value alone does not invalidate the template");

        static RuleState Evaluate(string key, Func<XElement, bool?> fields) =>
            WindowsCatalog.Evaluate(e => e.Name == "OSVersion" ? true : fields(e), build: 26100)[key];
        check(rules.Values.Count(r => r.SupportsMixed) == 19, "Explicit mixed-state definitions");
        foreach (var rule in rules.Values.Where(r => r.SupportsMixed))
        {
            string scope = rule.Scopes[0], key = WindowsCatalog.Key(rule.Id, scope);
            var options = rule.Options(scope);
            RuleState Test(bool? first, bool? rest) => Evaluate(key, e => e.Parent?.Name != "test" ||
                e.Ancestors("rule").Single().Attribute("id")!.Value != rule.Id
                ? !e.Ancestors("Not").Any() : e.PreviousNode == null ? first : rest);
            check(Test(true, true).Value == options[0] && Test(false, false).Value == options[1],
                $"{key} unanimous members");
            check(Test(true, false) == new RuleState(RuleStatus.Mixed) &&
                Test(false, true) == new RuleState(RuleStatus.Mixed), $"{key} mixed in either order");
            check(Test(false, null).Status == RuleStatus.Unknown && Test(null, true).Status == RuleStatus.Unknown,
                $"{key} incomplete evidence cannot prove an opposite state");
            check(Test(null, null).Status == RuleStatus.Unknown, $"{key} inaccessible members stay unknown");
        }
        var folders = Evaluate("D046/System", e => (string?)e.Attribute("Value") != "ThisPCPolicy" ||
            !e.Attribute("Key")!.Value.Contains("31C0DD25", StringComparison.OrdinalIgnoreCase));
        check(folders.Label == "混合状态" && folders.Value == null, "Twelve hidden and two visible comparisons");
        check(Evaluate("D011/Current", e => (string?)e.Attribute("Data") == "0").Value == "关闭" &&
            Evaluate("D011/Current", e => (string?)e.Attribute("Data") == "1").Value == "开启" &&
            Evaluate("D011/Current", e => (string?)e.Attribute("Data") == "2").Status == RuleStatus.Unknown,
            "Taskbar clock accepts only its two explicit codes");
        check(Evaluate("D086/System", e => e.Ancestors("when").Any()).Value == "隐藏" &&
            Evaluate("D086/System", e => e.Parent?.Name == "Or" && e.PreviousNode != null).Value == "显示" &&
            Evaluate("D086/System", e => e.Ancestors("when").Any() ? true : null).Status == RuleStatus.Unknown,
            "Gadget menu checks both registrations and propagates unreadable evidence");
        foreach (var id in new[] { "D016", "D153", "D154" })
        {
            var rule = rules[id];
            var current = Evaluate(WindowsCatalog.Key(id, rule.Scopes[0]), _ => true);
            check(rule.Unverified && current.Status == RuleStatus.Unknown && current.Value == null &&
                rule.Note != null && rule.Fields.Length > 0 && rule.Options(rule.Scopes[0]).Length > 0,
                $"{id} unverified mapping keeps the plan vocabulary without inferring readings");
        }
    }
}
