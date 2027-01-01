namespace TayaGioc.Core;

public enum WindowsProfileFilter { All, Different, ObservedDifferent, Conflict, Inapplicable, CanUse }

public sealed record WindowsProfileRow(string Id, string Scope, string Name, string Area,
    string Current, string Candidate, string Target, string Verdict, string Detail,
    bool CanUse, bool Different, bool? ObservedDifferent, bool CanReplace,
    bool DependencyConflict, bool Inapplicable)
{
    public string ScopeName => WindowsCatalog.ScopeName(Scope);

    public bool Matches(WindowsProfileFilter filter) => filter switch
    {
        WindowsProfileFilter.All => true,
        WindowsProfileFilter.Different => Different,
        WindowsProfileFilter.ObservedDifferent => ObservedDifferent == true,
        WindowsProfileFilter.Conflict => DependencyConflict,
        WindowsProfileFilter.Inapplicable => Inapplicable,
        WindowsProfileFilter.CanUse => CanUse,
        _ => throw new ArgumentOutOfRangeException(nameof(filter))
    };
}

public sealed record WindowsProfileReview(WindowsProfileRow[] Rows, string Summary, string Details)
{
    public bool CanReplace => Rows.All(r => r.CanReplace);
    public bool CanMerge => Rows.Any(r => r.CanUse);
}

public sealed partial class WindowsProfile
{
    public WindowsProfileReview Compare(PreferenceDraft current)
    {
        var candidates = Goals(current).ToDictionary(g => (g.Id, g.Scope));
        var rows = _goals.Keys.Union(candidates.Keys)
            .Select(key => CompareRow(current, candidates.GetValueOrDefault(key), _goals.GetValueOrDefault(key)))
            .ToArray();
        string summary = $"A/B 差异 {rows.Count(r => r.Different)} · 读数与 B 不同 {rows.Count(r => r.ObservedDifferent == true)}" +
            $" · 可加入 {rows.Count(r => r.CanUse)}";
        static IEnumerable<string> Groups(IEnumerable<IGrouping<string, WindowsProfileRow>> groups) =>
            groups.Select(g => $"{g.Key}    {g.Count(r => r.Different)} / {g.Count(r => r.ObservedDifferent == true)}");
        string details = string.Join("\n", new[]
        {
            $"A 当前目标 {current.Count} 项 · Build {current.Snapshot.Build}",
            $"B {Name} · {Count} 项 · Build {Build}",
            $"B 与读数一致 {rows.Count(r => r.ObservedDifferent == false)} 项 · 无法比较 {Count - rows.Count(r => r.ObservedDifferent.HasValue)} 项",
            "各分类与范围    A/B 差异 / 读数与 B 不同"
        }.Concat(Groups(rows.GroupBy(r => r.Area))).Concat(Groups(rows.GroupBy(r => r.ScopeName))));
        return new(rows, summary, details);
    }

    private static WindowsProfileRow CompareRow(PreferenceDraft draft, Goal? a, Goal? b)
    {
        var goal = (b ?? a)!;
        var (id, scope) = (goal.Id, goal.Scope);
        var snapshot = draft.Snapshot;
        string name, observed, candidate, target, note;
        bool? different = null;
        string? blocked = null;
        bool conflict = false;
        bool inapplicable = false;
        if (goal.Value != null)
        {
            var rule = WindowsPreferences.Rule(id);
            var reading = snapshot.Get(id);
            name = rule.Name;
            observed = snapshot.Describe(rule, reading.Current);
            candidate = a == null ? "—" : snapshot.Describe(rule, a.Value);
            target = b == null ? "—" : snapshot.Describe(rule, b.Value);
            note = reading.Reason ?? (reading.ProfileDiffers() ? "会话值与用户配置不同。" : "");
            if (b?.Value is { } value)
            {
                inapplicable = !rule.Accepts(value, snapshot.Schemes);
                if (inapplicable) blocked = "计划缺失";
                else if (reading.Current == null) blocked = "缺少读数";
                else different = value != reading.Current;
            }
            if (rule.Kind == PreferenceKind.Scheme)
            {
                // Include IDs missing from the refreshed list when checking for
                // prefix collisions. Long custom names belong in the tooltip.
                Guid?[] ids = [reading.Current?.Scheme, a?.Value?.Scheme, b?.Value?.Scheme];
                string Plan(Guid? key, string column, string fallback)
                {
                    if (key is not Guid guid) return fallback;
                    var scheme = snapshot.Schemes.FirstOrDefault(p => p.Id == guid);
                    note += $"\n{column}  {scheme?.Name ?? "计划缺失"}\n{guid:D}";
                    if (scheme is { Name.Length: <= 6 } && !snapshot.Schemes.Any(p => p.Id != guid && p.Name == scheme.Name))
                        return scheme.Name;
                    string code = guid.ToString("N");
                    bool collision = ids.Concat(snapshot.Schemes.Select(p => (Guid?)p.Id))
                        .Any(other => other is Guid value && value != guid && value.ToString("N")[..8] == code[..8]);
                    return collision ? string.Join("\n", code[..8], code[8..16], code[16..24], code[24..]) :
                        $"{code[..8]}\n{(scheme is { Name.Length: <= 6 } ? scheme.Name : scheme == null ? "计划缺失" : "电源计划")}";
                }
                observed = Plan(ids[0], "活动", observed);
                candidate = Plan(ids[1], "A", candidate);
                target = Plan(ids[2], "B", target);
            }
        }
        else
        {
            var rule = WindowsCatalog.Rules[id];
            var state = draft.Catalog.Get(id, scope);
            name = rule.Title;
            observed = state.Label;
            candidate = a?.Choice ?? "—";
            target = b?.Choice ?? "—";
            bool checklist = rule.TopicOnly || rule.TaskGroup;
            note = checklist ? "仅加入关注清单，不指定开关。" :
                state.Status == RuleStatus.Template ? "仅拟定新用户偏好。" :
                state.Status != RuleStatus.Matched ? "仅预览目标，未确认当前值。" : "只比较匹配读数，不代表实际效果。";
            if (b?.Choice is { } choice)
            {
                inapplicable = state.Status == RuleStatus.Inapplicable || !rule.AppliesToBuild(snapshot.Build) ||
                    !rule.Options(scope, snapshot.Build).Contains(choice);
                if (inapplicable) blocked = "不适用";
                else if (!checklist && state.Status == RuleStatus.Matched) different = state.Value != choice;
                conflict = draft.Catalog.WouldConflict(new(id, scope, state, choice));
            }
        }
        // A goal equal to the reading would be silently removed by the editor.
        // Keep that file in comparison mode rather than loading a partial copy.
        if (different == false) blocked = "已符合";
        string verdict = b == null ? "仅 A" : blocked ?? (conflict ? "依赖冲突" :
            a == null ? "可加入" : a == b ? "A/B 一致" : "保留 A");
        string comparison = b == null ? "B 未列此项" : different switch
        {
            true => "读数与 B 不同", false => "读数已符合 B", _ => "读数与 B 无法比较"
        };
        string detail = $"{id} · {WindowsCatalog.ScopeName(scope)} · {comparison} · {verdict}\n{note}";
        if (conflict) detail += "\n开启快速启动与关闭休眠冲突，不能合并这两个目标。";
        return new(id, scope, name, WindowsMenu.ForRule(id).Area, observed, candidate, target, verdict, detail.TrimEnd(),
            b != null && a == null && blocked == null && !conflict, a != b, different, blocked == null,
            conflict, inapplicable);
    }

    private static PreferenceDraft EmptyLike(PreferenceDraft source)
    {
        var result = new PreferenceDraft(source.Snapshot);
        result.Catalog.UseReadingsFrom(source.Catalog);
        return result;
    }

    public PreferenceDraft Replace(PreferenceDraft current)
    {
        if (!Compare(current).CanReplace)
            throw new InvalidDataException("部分目标已符合、缺少读数或不适用，请在对照中选择可加入的项目。");
        var result = EmptyLike(current);
        foreach (var goal in _goals.Values) goal.Stage(result);
        if (!Matches(result) || result.HasConflict) throw new InvalidDataException("无法完整载入方案，原目标已保留。");
        result.MarkSaved();
        return result;
    }

    public int Merge(PreferenceDraft current, WindowsProfileRow? only = null,
        WindowsProfileFilter filter = WindowsProfileFilter.All)
    {
        // Re-evaluate against the latest snapshot and A, including on recycled
        // row clicks. Never act on the caller's CanUse or its display strings.
        var additions = Compare(current).Rows.Where(r => r.CanUse && r.Matches(filter) && (only == null || only == r))
            .Select(r => _goals[(r.Id, r.Scope)]).ToArray();
        if (additions.Length == 0) return 0;
        var trial = EmptyLike(current);
        foreach (var item in additions) item.Stage(trial);
        if (trial.HasConflict || trial.Count != additions.Length)
            throw new InvalidDataException("目标无法合并，原候选已保留。");
        foreach (var item in additions) item.Stage(current);
        return additions.Length;
    }
}
