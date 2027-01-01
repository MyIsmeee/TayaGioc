using TayaGioc.Core;

internal static class WindowsSearchTests
{
    public static void Run(Action<bool, string> check)
    {
        var taskbar = WindowsMenu.Search("任务栏").Select(r => r.Id).ToList();
        check(taskbar.Contains("D006") && taskbar.Contains("D011") && taskbar.Contains("D002") &&
            !taskbar.Contains("D016") && !taskbar.Contains("UI-01"),
            "Partial parent name must not include unrelated wallpaper or animation settings");
        check(taskbar.IndexOf("D006") < taskbar.IndexOf("D011") && taskbar.IndexOf("D011") < taskbar.IndexOf("D002"),
            "Direct taskbar matches precede aliases and subgroup matches");
        var desktop = WindowsMenu.Pages.Where(p => p.Area == "桌面与任务栏");
        check(WindowsMenu.Search("桌面与任务栏").Length == desktop.Sum(p => p.Count),
            "Full area name still finds the complete category");
        check(WindowsMenu.Search("  桌面与任务栏  b106  ") is [{ Id: "D011" }] &&
            WindowsMenu.Search("B106 游戏").Length == 0, "All search terms must match the same setting");

        var sample = PreferenceSample.Create();
        foreach (var field in FieldInventory.Services)
            check(WindowsMenu.Search(field.Path).Any(entry => entry.Id == field.Rule),
                $"Service name lookup for {field.Rule}");
        check(WindowsMenu.Search("DiagTrack") is [{ Id: "B062" }] &&
            WindowsMenu.Search("DelayedAutoStart").Length == 10, "Find each service once across configuration fields");
        foreach (var field in MachineEvidence.Fields.Concat(FieldInventory.Supplement))
            check(WindowsMenu.Search(field.Name).Any(entry => entry.Id == field.Rule),
                $"Supplemental field search for {field.Rule}");
        check(WindowsMenu.Search("系统更新 NoAutoUpdate") is [{ Id: "B019" }] &&
            WindowsMenu.Search("调度 SystemResponsiveness") is [{ Id: "B162" }] &&
            WindowsMenu.Search("NoAutoUpdate AUOptions").Length == 0, "Keep update controls and mode separate");
        var plan = WindowsMenu.Search("电源计划 高性能").Single();
        var scheme = WindowsCatalog.Rules["B153"].Plan!.Value;
        check(plan.Id == "POWER-01" && plan.MatchedAlias?.Plan == scheme &&
            plan.DisplayName(sample).Contains("高性能计划 · 未列出"),
            "Identify a missing plan alias without claiming it is active");
        check(WindowsMenu.Search("b153").Single().MatchedAlias?.Plan == scheme &&
            WindowsMenu.Search("B153 B154").Length == 0 &&
            WindowsMenu.Search("性能计划").Single(r => r.Id == "POWER-01").MatchedAlias == null,
            "Resolve an exact alias and avoid guessing between two matching plans");
        var listed = sample with { Schemes = [.. sample.Schemes, new(scheme, "本地别名")] };
        check(plan.DisplayName(listed).EndsWith("已列出"), "Resolve installed plans by GUID");
        PreferenceSnapshot WithActive(Guid? id) => listed with
        {
            Readings = listed.Readings.Select(r => r.Id == "POWER-01"
                ? r with { Current = id is Guid value ? PreferenceValue.Power(value) : null }
                : r).ToArray()
        };
        check(plan.DisplayName(WithActive(scheme)).EndsWith("活动") &&
            plan.DisplayName(WithActive(null)).EndsWith("列表不可用"), "Separate active and unavailable plan evidence");
    }
}
