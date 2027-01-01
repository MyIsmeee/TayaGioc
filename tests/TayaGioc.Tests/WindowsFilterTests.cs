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

        FieldSnapshot Fields(string value) => new(FieldSnapshot.Format, FieldInventory.LatestVersion, sample.Captured, sample.Build, sample.Session,
            FieldInventory.Latest.Select(field => field.Rule is "D153" or "B019" or "B052" or "D016"
                ? new FieldReading(field.Id, FieldKind.Dword, value)
                : new FieldReading(field.Id, FieldKind.Unavailable, Issue: FieldIssue.QueryFailed)).ToArray());
        var topics = WindowsCatalog.Evaluate(null, build: sample.Build);
        draft.Catalog.Refresh(topics, Fields("0"));
        draft.Catalog.Select("B019", "Current", "加入核对");
        draft.Catalog.Select("B052", "Current", "开启");
        draft.Catalog.Select("D153", "System", "开启");
        draft.Catalog.Select("D016", "Default", "高");
        check(Has("B019", SettingFilter.Checklist) && Has("B019", SettingFilter.Selected) &&
            Has("B019", SettingFilter.Observed) && !Has("B019", SettingFilter.Editable) &&
            !Has("B019", SettingFilter.Different) && Has("B064", SettingFilter.Pending) &&
            !Has("B064", SettingFilter.Observed), "Machine evidence does not make a bookmark editable");
        draft.Catalog.Refresh(topics, Fields("1"));
        check(!Has("B019", SettingFilter.Conflict) && !Has("B052", SettingFilter.Conflict) &&
            !Has("D016", SettingFilter.Conflict) && Has("D153", SettingFilter.Conflict) &&
            draft.Catalog.ChangedOriginals("D153", "System").Count() == 2,
            "Only the matching scope tracks machine policy and preference drift");
        draft.Catalog.Refresh(topics, Fields("0"));
        check(!draft.HasConflict, "Restoring both startup fields clears the conflict");
        draft.Clear();
        draft.Catalog.Refresh(topics, Fields("2"));
        check(Has("B019", SettingFilter.Observed) && Has("B019", SettingFilter.Pending),
            "An unrecognized DWORD is visible but still needs review");
        var supplement = Fields("1");
        var start = FieldInventory.Services.Single(f => f.Rule == "B062");
        var delay = FieldInventory.Delayed.Single(f => f.Rule == "B062");
        void SetValue(string id, string value)
        {
            int index = Array.FindIndex(supplement.Fields, row => row.Id == id);
            supplement.Fields[index] = new(id, FieldKind.Dword, value);
        }
        SetValue(delay.Id, "1");
        SetValue(FieldInventory.AdditionalPolicies.Single(f => f.Rule == "B064").Id, "1");
        SetValue(FieldInventory.AdditionalPolicies.Single(f => f.Rule == "D004" && f.Scope == "System").Id, "1");
        draft.Catalog.Refresh(topics, supplement);
        check(!Has("B062", SettingFilter.Observed) && Has("B062", SettingFilter.Pending) &&
            Has("B064", SettingFilter.Observed) && Has("B064", SettingFilter.Pending) &&
            Has("D004", SettingFilter.Observed) && !Has("D004", SettingFilter.Different),
            "Explicit policy evidence is independent, delay alone does not supply a start type");
        SetValue(start.Id, "2");
        draft.Catalog.Refresh(topics, supplement);
        check(Has("B062", SettingFilter.Observed) && !Has("B062", SettingFilter.Pending) &&
            Has("B062", SettingFilter.Checklist) && !Has("B062", SettingFilter.Editable),
            "A diagnostic service reading cannot enable editing");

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
