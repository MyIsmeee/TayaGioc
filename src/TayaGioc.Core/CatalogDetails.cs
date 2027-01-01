using System.Xml.Linq;

namespace TayaGioc.Core;

// A missing activation requirement means unverified. Neither the existence
// of a key nor an old build predicate establishes the effect of a change.
public enum ActivationNeed { Unknown, MayRequire, Required, NotRequired }
public sealed record ActivationRequirements(ActivationNeed ReopenApp = ActivationNeed.Unknown,
    ActivationNeed RestartExplorer = ActivationNeed.Unknown, ActivationNeed SignOut = ActivationNeed.Unknown,
    ActivationNeed RestartSystem = ActivationNeed.Unknown)
{
    private static string Label(ActivationNeed need) => need switch
    {
        ActivationNeed.MayRequire => "可能需要",
        ActivationNeed.Required => "需要",
        ActivationNeed.NotRequired => "无需",
        _ => "未核实"
    };

    public string Summary => $"重开应用 {Label(ReopenApp)} · 重启资源管理器 {Label(RestartExplorer)} · " +
        $"注销 {Label(SignOut)} · 系统重启 {Label(RestartSystem)}";
}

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
        var (risk, dependency) = GuidanceFor(rule.Id, scope, draft.Catalog, group.About);
        var recovery = rule.Restricted || rule.TopicOnly || rule.TaskGroup ? "仅供核对。" :
            rule.SupportsMixed ? "须逐字段核对，不能由组状态恢复。" : "预览目标不含执行记录，不能自动恢复。";
        var activation = rule.Id switch
        {
            _ when scope == "Default" || current.Status == RuleStatus.Inapplicable => new ActivationRequirements(),
            "D004" => new ActivationRequirements(RestartSystem: ActivationNeed.Required),
            "B060" or "B057" => new ActivationRequirements(ReopenApp: ActivationNeed.MayRequire),
            _ when rule.Section == "D02" => new ActivationRequirements(ReopenApp: ActivationNeed.MayRequire),
            _ => new ActivationRequirements()
        };
        return new(rule.Id, rule.Title, WindowsMenu.ForRule(rule.Id).Path, scope, current, selected?.Before,
            selected?.Target, rule.Note, risk, dependency, recovery, activation, string.Join('\n', evidence));
    }

    private static (string Risk, string? Dependency) GuidanceFor(string id, string scope, CatalogPlan plan,
        string fallback) => id switch
    {
        "D004" when scope == "Current" => ("隐藏后可能无法回看错过的通知。", "部分策略模板仅支持用户范围，系统字段不能证明已生效。"),
        "B019" => ("关闭自动更新可能延误补丁安装。", "计算机策略不能证明最近一次检查或安装成功。"),
        "D122" => ("用户自行安排的重启可覆盖这项限制。", "仅适用于计划安装模式（D126 的 AUOptions 为 4）。"),
        "D123" => ("这里只涉及 Windows 质量更新中的驱动。", "还需核对设备厂商的更新渠道。"),
        "D126" => ("安装模式不能证明自动更新已开启。", "请同时核对 B019 的 NoAutoUpdate 总策略。"),
        "B052" => ("限制可能影响依赖 Windows 定位的应用。", "用户目标不能解除计算机策略限制。"),
        "B053" => ("限制可能影响依赖传感器的应用。", PolicyContext(id, plan)),
        "B057" => ("已打开的终端可能保留旧值。", "新启动的 .NET CLI 默认继承父进程环境。"),
        "B059" => ("退出后仍会收集必需诊断数据。", "请在对应版本的 Visual Studio 中核对参与状态。"),
        "B060" => ("编辑器偏好受组织策略约束。", PolicyContext(id, plan)),
        "B062" => ("DiagTrack 正在运行也不能证明已发送诊断数据。", "诊断数据策略见 B064。"),
        "B064" => ("可选诊断可能包含崩溃转储。", "用户与计算机策略同时配置时从严。Windows 11 仅企业版和教育版支持关闭，不支持增强级别。"),
        "B068" => ("清单可包含应用、文件、设备和驱动。", "关闭客户体验改善计划后收集器停用，策略不能证明任务已运行。"),
        "B074" => ("隐藏反馈请求不影响诊断数据收集。", "策略未禁止时还需核对用户设置的通知频率。"),
        "B096" => ("记录可能包含按键、鼠标操作和屏幕截图。", "用户目标不能解除计算机策略限制。"),
        "B141" => ("启动配置不能说明服务当前是否运行。", "存在触发器也不能证明触发条件已满足。"),
        "B162" => ("多媒体调度服务（MMCSS）为低优先级任务保留 CPU 资源。", "配置比例不能表示实际 CPU 占用。"),
        "B167" => ("关闭节流可能增加后台耗电。", "还需核对应用例外与进程状态。"),
        "D153" => ("重新启动不会使用快速启动。", "开启快速启动与关闭休眠的目标冲突。"),
        "D154" => ("完整休眠文件会占用系统盘空间。", "关闭休眠与开启快速启动的目标冲突。"),
        _ => (fallback, null)
    };

    // Compare observed settings only. A pending goal cannot resolve policy precedence.
    private static string PolicyContext(string id, CatalogPlan plan)
    {
        var user = plan.Get(id, "Current");
        var system = plan.Get(id, "System");
        if (user.Status == RuleStatus.Matched && system.Status == RuleStatus.Matched && user.Value != system.Value)
            return id == "B060" ? "两级配置不同，系统策略优先。" : "两级配置不同，请复核实际访问限制。";
        if (system.Status == RuleStatus.Unknown || user.Status == RuleStatus.Unknown)
            return "有策略未能判定，不能依据另一项确认实际状态。";
        return id == "B060" ? "可用 VS Code 的策略诊断核对生效值。" : "请核对应用所需的具体传感器。";
    }

    public string Guidance => Dependency == null ? "" : Risk + Dependency + (Activation switch
    {
        { RestartSystem: ActivationNeed.Required } => "策略变更需系统重启后生效。",
        { ReopenApp: ActivationNeed.MayRequire } => "已运行的应用可能需要重新打开。",
        _ => ""
    });

    public string Tooltip => string.Join('\n', new[] { Category, Evidence, Risk, Dependency, Activation.Summary, Recovery }
        .Where(line => !string.IsNullOrWhiteSpace(line)));
}
