using TayaGioc.Core;

internal static class WindowsFilterTests
{
    public static void Run(Action<bool, string> check)
    {
        var sample = PreferenceSample.Create();
        var draft = new PreferenceDraft(sample);
        bool Has(string id, SettingFilter filter) => WindowsFilters.Find(draft, id, filter).Length == 1;
        check(WindowsFilters.Find(draft, "").Length == 331 &&
            WindowsFilters.Find(draft, "", page: WindowsMenu.ForRule("D006")).Length == 12,
            "One result per setting and optional group scope");
        check(WindowsFilters.Find(draft, "游戏", page: WindowsMenu.ForRule("D006")).Length == 0 &&
            Has("B106", SettingFilter.Editable) && !Has("B106", SettingFilter.Observed), "Filter aliases and group search");
        check(Has("D003", SettingFilter.Inapplicable) && !Has("D003", SettingFilter.Editable) &&
            Has("D017", SettingFilter.ReadOnly) && !Has("D017", SettingFilter.Editable),
            "Version gates and restricted settings");
        check(Has("B004", SettingFilter.DraftOnly) && Has("B004", SettingFilter.Editable) &&
            Has("B147", SettingFilter.Checklist) && !Has("B147", SettingFilter.Editable),
            "Separate checklist and offline target");
        draft.Set("INPUT-02", new(12));
        draft.Catalog.Select("D006", "Default", "从不合并");
        draft.Catalog.Select("D006", "Current", "始终合并");
        draft.Catalog.Select("B147", "Current", "加入核对");
        check(draft.Count == 4 && WindowsFilters.Find(draft, "", SettingFilter.Selected).Length == 3 &&
            WindowsFilters.Find(draft, "", SettingFilter.Different) is [{ Id: "INPUT-02" }],
            "Multiple targets do not multiply rows or invent readings");
        draft.Clear();

        var observed = WindowsCatalog.Evaluate(null, build: sample.Build);
        observed["D006/Current"] = new(RuleStatus.Matched, "占满合并");
        observed["D046/System"] = new(RuleStatus.Mixed);
        observed["B006/Current"] = new(RuleStatus.Unset);
        observed["B071/System"] = new(RuleStatus.Matched, "部分启用");
        draft.Catalog.Refresh(observed);
        draft.Catalog.Select("D006", "Default", "从不合并");
        draft.Catalog.Select("B071", "System", "加入核对");
        check(Has("D006", SettingFilter.Observed) && !Has("D006", SettingFilter.Different) &&
            !Has("B071", SettingFilter.Different), "A template or checklist cannot differ from a session");
        check(Has("D046", SettingFilter.Pending) && Has("B006", SettingFilter.Pending) &&
            !Has("D046", SettingFilter.Observed), "Unresolved and mixed states");
        draft.Catalog.Select("D006", "Current", "从不合并");
        check(Has("D006", SettingFilter.Different), "Only compare to matching scope");
        draft.Catalog.Refresh(WindowsCatalog.Evaluate(null, build: sample.Build));
        check(Has("D006", SettingFilter.Conflict), "Refresh exposes outdated scope");
        draft.Clear();
        draft.Catalog.Select("D153", "System", "开启");
        draft.Catalog.Select("D154", "System", "关闭");
        check(WindowsFilters.Find(draft, "", SettingFilter.Conflict).Length == 2,
            "Both sides of a power conflict remain discoverable");
        draft.Clear();

        foreach (var id in new[] { "B135", "B057" })
        {
            var rule = WindowsCatalog.Rules[id];
            check(!rule.PlanOnly && draft.Catalog.Get(id, "Current").Status == RuleStatus.Offline,
                "Observed preferences stay offline in sample mode");
            var legacy = new PreferenceBackup(2, PreferenceBackup.Format, sample, [])
            {
                Selections = [new(id, "Current", new(RuleStatus.PlanOnly), "开启")]
            };
            var old = PreferenceBackup.Decode(legacy.Encode());
            check(!draft.CanUse(old, old.Selections!.Single()), "Draft-only backup remains reviewable without inferred evidence");
        }
        foreach (bool? flag in new bool?[] { true, false, null })
        {
            var values = WindowsCatalog.Evaluate(e => e.Name == "StickyKeys" ? flag : null);
            check(values["B135/Current"].Label == (flag == null ? "待核对" : flag.Value ? "开启" : "关闭"),
                "Sticky keys reads use the feature bit and propagate unavailable evidence");
        }
        foreach (var (raw, expected) in new[] { ("0", "开启"), ("1", "关闭"), ("true", "关闭"), ("FALSE", "开启"), ("2", "待核对") })
        {
            var values = WindowsCatalog.Evaluate(e => (string?)e.Attribute("Value") == "DOTNET_CLI_TELEMETRY_OPTOUT"
                ? raw.Equals((string?)e.Attribute("Data"), StringComparison.OrdinalIgnoreCase) : null);
            check(values["B057/Current"].Label == expected, "Explicit user .NET CLI opt-out mapping");
        }
    }
}
