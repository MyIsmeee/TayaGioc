using System.Xml.Linq;
using TayaGioc.Core;

internal static class WindowsCatalogTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var catalog = WindowsCatalog.Rules;
        var sections = WindowsCatalog.Sections;
        check(sections.Where(s => s.Id[0] == 'D').Select(s => s.Rules.Length)
            .SequenceEqual([11, 5, 6, 13, 23, 4, 6, 7, 24, 2, 15, 3, 1, 9, 2, 4, 10, 2, 1, 1, 12]),
            "Dism++ 10.1.1002.1 SystemOptimization group order");
        check(sections.DistinctBy(s => s.Id).Count() == 33 && catalog.Count == 352 &&
            Enumerable.Range(1, 161).All(i => catalog.ContainsKey($"D{i:000}")) &&
            Enumerable.Range(1, 191).All(i => catalog.ContainsKey($"B{i:000}")), "Complete source index");
        check(catalog.Values.Where(r => !string.IsNullOrEmpty(r.Topic)).DistinctBy(r => r.Topic).Count() == 189 &&
            catalog.Values.Count(r => r.Topic == "") == 2, "Separate wiki topics from screenshot additions");
        check(catalog.Values.All(r => r.Alias == null || WindowsPreferences.Rules.Any(s => s.Id == r.Alias) ||
            catalog.TryGetValue(r.Alias, out var destination) && destination.Alias == null), "One-hop aliases");
        var pages = WindowsMenu.Pages;
        var menuIds = pages.SelectMany(p => p.Rules).Select(r => r.Id);
        var settings = catalog.Values.Where(r => r.Alias == null && !r.Intro).Select(r => r.Id);
        check(pages.Count == 51 && pages.Select(p => p.Area).Distinct().Count() == 11 &&
            pages.DistinctBy(p => p.Path).Count() == pages.Count && pages.All(p => p.Count > 0),
            "Every menu path is unique and nonempty");
        check(menuIds.Order().SequenceEqual(settings.Order()) && pages.Sum(p => p.Count) == 331 &&
            pages.SelectMany(p => p.Preferences).Select(p => p.Id).Order()
                .SequenceEqual(WindowsPreferences.Rules.Select(r => r.Id).Order()),
            "One entry per setting, no headings or duplicate aliases");
        check(catalog.Values.Where(r => !r.Intro).All(r => WindowsMenu.Search(r.Id) is [var match] &&
            match.Id == (r.Alias ?? r.Id)), "Original IDs resolve to exactly one menu destination");
        check(WindowsMenu.Search("任务栏 秒") is [{ Id: "D011" }] &&
            WindowsMenu.Search("任务栏 B106") is [{ Id: "D011" }] &&
            WindowsMenu.Search("资源管理器 hidefileext") is [{ Id: "SHELL-01" }] &&
            WindowsMenu.Search("鼠标指针加速") is [{ Id: "INPUT-01" }] &&
            WindowsMenu.Search("高性能计划") is [{ Id: "POWER-01" }], "Multi-word and alias search");
        check(WindowsMenu.Search("Dism++").Length == 0 && WindowsMenu.Search("BoosterX").Length == 0 &&
            WindowsMenu.Search("  ").Length == 0, "No provider filters or empty search floods");
        check(WindowsMenu.ForRule("B108") == WindowsMenu.ForRule("D006") &&
            WindowsMenu.ForRule("D011") != WindowsMenu.ForRule("D006") &&
            WindowsMenu.ForRule("D011").Area == WindowsMenu.ForRule("D006").Area,
            "Taskbar actions and system tray have distinct sibling groups");
        var offline = WindowsCatalog.Evaluate(null);
        check(offline["D001/Current"].Status == RuleStatus.Offline && offline["D001/Default"].Status == RuleStatus.Template &&
            offline["D017/System"].Status == RuleStatus.Reference, "No live observations on samples");
        check(catalog["D001"].Options("Current", 19045).Length == 3 &&
            catalog["D001"].Options("Current", 26100).Length == 4 &&
            catalog["D036"].Options("Current", 26100).SequenceEqual(["此电脑", "主页", "下载", "OneDrive"]),
            "Build-gated taskbar search and Explorer choices");
        var modern = WindowsCatalog.Evaluate(e => e.Name.LocalName switch
        {
            "OSVersion" => true,
            "RegExist" => (string?)e.Attribute("Data") is null or "3",
            "ScheduledTask" => ((string)e.Attribute("path")!).EndsWith("Device User"),
            _ => null
        });
        check(modern["D001/Current"].Value == "图标和标签" && modern["D036/Current"].Value == "下载",
            "Windows 11 option encodings are independent");
        check(modern["B077/System"].Value == "部分启用" && catalog.Values.Sum(r => r.TaskNames.Length) == 21,
            "Task groups preserve mixed enabled flags");
        check(catalog.Values.Count(r => r.TaskGroup) == 11 && WindowsCatalog.Evaluate(e =>
            e.Name == "ScheduledTask" && ((string)e.Attribute("path")!).EndsWith("Device User") ? true : null)
            ["B077/System"].Status == RuleStatus.Unknown, "Partial read cannot infer a group value");
        check(catalog.Values.Where(r => r.Restricted || r.Intro).All(r => r.Scopes.All(s => r.Options(s).Length == 0)),
            "Restricted and explanatory entries cannot stage targets");
        check(catalog["D063"].Options("System").SequenceEqual(["显示", "隐藏"]) &&
            catalog["D063"].Options("Current").SequenceEqual(["跟随系统", "显示", "隐藏"]), "Scope-specific options");
        var seen = new HashSet<string>();
        WindowsCatalog.Evaluate(x => { seen.Add(x.Name.LocalName); return null; });
        check(seen.All(n => n is "RegExist" or "QueryServiceStart" or "ScheduledTask" or "FileExist" or "ImageFlags" or "OSVersion" or "Arch"),
            "Predicates only");
        var none = WindowsCatalog.Evaluate(_ => null);
        check(none["D065/Current"].Status == RuleStatus.Unknown, "NOT must preserve unreadable fields");
        check(WindowsCatalog.Evaluate(_ => false)["D002/Current"].Status == RuleStatus.Inapplicable, "Version filter");
        var absent = new HashSet<XElement>();
        var missing = WindowsCatalog.Evaluate(x =>
        {
            if (x.Name == "OSVersion") return true;
            if (x.Attribute("Data") == null) return false;
            absent.Add(x);
            return null;
        }, default, absent);
        check(missing["D002/Current"].Status == RuleStatus.Unset, "Missing field never fabricates zero");
        check(missing["D001/Current"].Status == RuleStatus.Unset && missing["D006/Current"].Status == RuleStatus.Unset &&
            missing["D063/Current"].Value == "跟随系统", "Absent configuration distinguishes explicit inheritance");
        absent.Clear();
        var mixed = WindowsCatalog.Evaluate(x =>
        {
            if (x.Name == "OSVersion") return true;
            if (x.Attribute("Data") == null) return false;
            if ((string?)x.Attribute("Data") == "0") absent.Add(x);
            return null;
        }, default, absent);
        check(mixed["D063/Current"].Status == RuleStatus.Unknown, "Partial absence cannot establish inheritance");
        var simulated = WindowsCatalog.Evaluate(x =>
        {
            if (x.Name == "OSVersion") return true;
            if ((string?)x.Attribute("Value") == "TaskbarGlomLevel")
                return x.Attribute("Data") == null || (string?)x.Attribute("Data") == "2";
            return null;
        });
        check(simulated["D006/Current"] == new RuleState(RuleStatus.Matched, "从不合并"), "Combo predicates");
        try { WindowsCatalog.Evaluate(null, new CancellationToken(true)); throw new InvalidOperationException(); }
        catch (OperationCanceledException) { check(true, "Cancel catalog traversal"); }

        var draft = new PreferenceDraft(PreferenceSample.Create());
        check(draft.Backup().SchemaVersion == 1, "Old file format unchanged without selections");
        draft.Catalog.Select("D006", "Current", "始终合并");
        draft.Catalog.Select("D006", "Default", "从不合并");
        draft.Catalog.Select("B147", "Current", "加入核对");
        draft.Catalog.Select("B004", "Current", "开启");
        check(draft.Count == 4 && draft.Dirty, "Independent scopes, checklist and offline targets");
        var plan = draft.Backup();
        var loaded = PreferenceBackup.Decode(plan.Encode());
        check(loaded.SchemaVersion == 2 && loaded.Selections!.SequenceEqual(plan.Selections!), "Catalog round trip");
        var first = loaded.Selections![0];
        var fresh = new PreferenceDraft(PreferenceSample.Create());
        check(fresh.CanUse(loaded, first) && !draft.CanUse(loaded, first), "Never silently replace existing goals");
        var previousBuild = loaded.Original with { Build = 19045 };
        check(!fresh.CanUse(loaded with { Original = previousBuild }, first), "Reject cross-build selection");
        var old = loaded with { Original = previousBuild, Selections = [new("D001", "Current", new(RuleStatus.Offline), "图标和标签")] };
        reject(old.Validate, "Reject Windows 11-only choice on previous builds");
        var explorer = loaded with
        {
            Selections = [new("D036", "Current", new(RuleStatus.Matched, "主页"), "此电脑"),
                new("D036", "Default", new(RuleStatus.Template), "主页")]
        };
        var json = System.Text.Json.Nodes.JsonNode.Parse(explorer.Encode())!;
        var entries = json["selections"]!;
        entries[0]!["before"]!["value"] = "快速访问";
        entries[1]!["target"] = "快速访问";
        PreferenceBackup Reload() => PreferenceBackup.Decode(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(json));
        check(Reload().Selections!.SequenceEqual(explorer.Selections!), "Explorer Home legacy evidence and template");
        entries[1]!["id"] = "D001";
        reject(() => Reload(), "Explorer label migration cannot affect another rule");
        check(WindowsMenu.Search("计划任务").Count(e => catalog[e.Id].TaskGroup) == 11,
            "All scheduled tasks can be found together");
        var common = new PreferenceDraft(PreferenceSample.Create());
        common.Set("SHELL-01", new(1));
        var legacy = common.Backup();
        var choice = legacy.Review(fresh.Snapshot).First();
        check(fresh.CanUse(legacy, choice) && !common.CanUse(legacy, choice), "Per-row review for v1 plans");
        check(!fresh.CanUse(legacy, choice with { Status = RecoveryStatus.TargetOnly }), "No reusing an inferred write");
        foreach (var invalid in new[] { first with { Id = "D000" }, first with { Id = "D017" },
            first with { Scope = "Other" }, first with { Target = "unknown" },
            first with { Before = new(RuleStatus.Template) }, first with { Before = new(RuleStatus.Inapplicable) },
            first with { Before = new(RuleStatus.Matched, first.Target) }, first with { Before = new(RuleStatus.Unknown, "fake") } })
            reject(invalid.Validate, "Reject invalid catalog evidence");
        reject((loaded with { Selections = [first, first] }).Validate, "Duplicate scope");
        reject((loaded with { SchemaVersion = 1 }).Validate, "No catalog in v1");
        draft.Catalog.Refresh(simulated);
        check(draft.HasConflict, "Draft does not silently rebase");
        reject(() => draft.Backup(), "Do not save stale observations");
        draft.Catalog.Select("D006", "Current", null);
        check(!draft.HasConflict && draft.Count == 3, "Only the drifted entry was removed");
        draft.Clear();
        check(!draft.Dirty && draft.Count == 0, "Reset both groups");
        var full = new PreferenceDraft(PreferenceSample.Create());
        foreach (var rule in catalog.Values)
            foreach (string scope in rule.Scopes)
                if (rule.Options(scope) is [var firstOption, ..]) full.Catalog.Select(rule.Id, scope, firstOption);
        check(full.Count > 250 && PreferenceBackup.Decode(full.Backup().Encode()).Selections!.Length == full.Count,
            "Every selectable scope fits in one backup");
    }
}
