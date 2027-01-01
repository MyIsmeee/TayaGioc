using System.Xml.Linq;

namespace TayaGioc.Core;

// A missing activation requirement means unverified. Neither the existence
// of a key nor an old build predicate establishes the effect of a change.
public enum ActivationNeed { Unknown, MayRequire, Required, NotRequired }
public sealed record ActivationRequirements(ActivationNeed ReopenApp = ActivationNeed.Unknown,
    ActivationNeed RestartExplorer = ActivationNeed.Unknown, ActivationNeed SignOut = ActivationNeed.Unknown,
    ActivationNeed RestartSystem = ActivationNeed.Unknown);

public sealed record CatalogDetails(string Id, string Title, string Category, string Scope,
    RuleState Current, RuleState? Original, string? Target, string? Impact, string Risk,
    string? Dependency, string Recovery, ActivationRequirements Activation, string Evidence)
{
    public static CatalogDetails Inspect(CatalogRule rule, string scope, PreferenceDraft draft,
        CatalogObservations? observations = null)
    {
        var current = draft.Catalog.Get(rule.Id, scope);
        var selected = draft.Catalog.Selection(rule.Id, scope);
        var group = WindowsCatalog.Sections.Single(s => s.Id == rule.Section);
        var evidence = new List<string>
        {
            $"{rule.Id} · {WindowsCatalog.ScopeName(scope)} · Build {draft.Snapshot.Build}",
            $"本次 {current.Label}    目标 {selected?.Target ?? "保持"}"
        };
        if (selected != null) evidence.Add("选择时    " + selected.Before.Label);
        if (observations != null && current.Status == RuleStatus.Unknown)
            foreach (var source in new[] { "when", scope })
                if (observations.Missing.TryGetValue(WindowsCatalog.Key(rule.Id, source), out var reasons))
                    evidence.Add(string.Join("、", reasons));
        if (current.Status == RuleStatus.Template) evidence.Add("仅拟定模板，未读取新用户配置。");
        else if (current.Status == RuleStatus.Unset) evidence.Add("没有查到对应配置值，不能推断默认状态。");
        else if (current.Status == RuleStatus.Unknown) evidence.Add("证据缺失、类型不符或未匹配已知取值。");
        else if (current.Status == RuleStatus.Inapplicable) evidence.Add("系统版本或组件条件不满足。");
        else if (current.Status == RuleStatus.Mixed) evidence.Add("各成员未取得一致结果。");
        foreach (var gate in rule.Definition.Element("when")?.Descendants("OSVersion") ?? [])
            evidence.Add($"版本条件    {(string?)gate.Attribute("Compare") ?? "="} {gate.Value}");
        if (rule.Definition.Element(scope) is { } node)
        {
            if (node.Descendants("RegExist").Any(q => ((string?)q.Attribute("Key"))?.StartsWith(
                @"HKEY_CLASSES_ROOT\", StringComparison.OrdinalIgnoreCase) == true))
                evidence.Add("类注册表合并了用户和计算机配置，无法单凭读数判断来源。");
            var fields = node.Descendants().Select(q => q.Name.LocalName switch
            {
                "RegExist" => $"{(string?)q.Attribute("Key")}\\{(string?)q.Attribute("Value")}  " +
                    $"{(string?)q.Attribute("Type")}  {((string?)q.Attribute("Wow64") == "True" ? "32" : "64")} 位",
                "QueryServiceStart" => $"服务启动配置    {(string?)q.Attribute("Name")} · Start",
                "StickyKeys" => "SPI_GETSTICKYKEYS · SKF_STICKYKEYSON",
                "ScheduledTask" => (string?)q.Attribute("path"),
                _ => null
            }).OfType<string>().Distinct().ToArray();
            evidence.AddRange(fields.Take(4));
            if (fields.Length > 4) evidence.Add($"共 {fields.Length} 个字段，已列出前 4 个。");
        }
        string? dependency = rule.Id switch
        {
            "D153" => "快速启动需要休眠文件，不能同时选择关闭休眠。",
            "D154" => "关闭休眠与开启快速启动的目标冲突。",
            "B060" => "系统策略优先于用户策略。",
            _ => null
        };
        var recovery = rule.Restricted || rule.TopicOnly || rule.TaskGroup ? "仅供核对。" :
            rule.SupportsMixed ? "须逐字段核对，不能由组状态恢复。" : "预览目标不含执行记录，不能自动恢复。";
        var activation = rule.Id == "B060" || rule.Section == "D02"
            ? new ActivationRequirements(ReopenApp: ActivationNeed.MayRequire)
            : new ActivationRequirements();
        if (activation.ReopenApp == ActivationNeed.MayRequire) evidence.Add("已运行的应用可能需要重新打开。");
        return new(rule.Id, rule.Title, WindowsMenu.ForRule(rule.Id).Path, scope, current, selected?.Before,
            selected?.Target, rule.Note, group.About, dependency, recovery, activation, string.Join('\n', evidence));
    }

    public string Tooltip => string.Join('\n', new[] { Category, Evidence, Risk, Dependency, Recovery }
        .Where(line => !string.IsNullOrWhiteSpace(line)));
}
