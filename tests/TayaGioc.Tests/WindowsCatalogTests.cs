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
        var offline = WindowsCatalog.Evaluate(null);
        check(offline["D001/Current"].Status == RuleStatus.Offline && offline["D001/Default"].Status == RuleStatus.Template &&
            offline["D017/System"].Status == RuleStatus.Reference, "No live observations on samples");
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
            if (x.Attribute("Data") != null) absent.Add(x);
            return null;
        }, default, absent);
        check(missing["D002/Current"].Status == RuleStatus.Unset, "Missing field never fabricates zero");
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
                if (rule.Options(scope) is [var choice, ..]) full.Catalog.Select(rule.Id, scope, choice);
        check(full.Count > 250 && PreferenceBackup.Decode(full.Backup().Encode()).Selections!.Length == full.Count,
            "Every selectable scope fits in one backup");
    }
}
