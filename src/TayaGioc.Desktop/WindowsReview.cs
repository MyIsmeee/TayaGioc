using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private void RenderPower()
    {
        const string id = "POWER-01";
        var rule = WindowsPreferences.Rule(id);
        var current = Data.Get(id);
        var title = ItemTitle(rule);
        title.Content = "计划名称";
        Row(true, (title, 1.65), (Text("计划 GUID", "Quiet", 12), 2.8),
            (Text("当前值", "Quiet", 12), -70), (Text("目标值", "Quiet", 12), -105));
        if (Draft.Conflict(id))
        {
            var conflict = ActionButton("计划已变化 · 清除冲突", () => { Draft.Set(id, null); Render(); });
            conflict.SetResourceReference(ForegroundProperty, "Thermal");
            Rows.Children.Add(conflict);
        }
        if (current.Current == null)
        {
            Rows.Children.Add(Text(current.Reason ?? "未读取活动计划。", "Thermal"));
            return;
        }
        foreach (var plan in Data.Schemes)
        {
            bool active = plan.Id == current.Current.Scheme;
            bool chosen = plan.Id == Draft.Target(id)?.Scheme;
            var pick = ActionButton(active ? "保持" : chosen ? "取消选择" : "选作目标", () =>
            {
                Draft.Set(id, active || chosen ? null : PreferenceValue.Power(plan.Id));
                Render();
            });
            SelectButton(pick, chosen || active && Draft.Target(id) == null);
            pick.IsEnabled = !Draft.Conflict(id);
            var label = Text(plan.Name, chosen ? "Accent" : "Ink");
            var guid = Text(plan.Id.ToString(), "Quiet", 12);
            Row(false, (label, 1.65), (guid, 2.8), (Text(active ? "活动" : "—", active ? "Cyan" : "Quiet"), -70),
                (pick, -105));
        }
        var missing = WindowsCatalog.Rules.Values
            .Where(r => r.Plan is Guid scheme && !Data.Schemes.Any(p => p.Id == scheme)).Select(r => r.Title).ToArray();
        if (missing.Length > 0)
        {
            var note = Text("计划列表中未找到    " + string.Join("、", missing), "Quiet", 12);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 8, 0, 0);
            Rows.Children.Add(note);
        }
    }

    private void RenderPreview()
    {
        ReviewTitle.Text = "变更预览";
        Reset.Content = "清空目标";
        Reset.IsEnabled = Draft.Count > 0;
        if (Draft.Count == 0)
        {
            Rows.Children.Add(Text("尚未选择目标。请按功能分类逐项选择。", "Quiet"));
            return;
        }
        var scopes = Draft.Catalog.Items
            .Where(item => WindowsCatalog.Rules[item.Id] is not { TopicOnly: true } and not { TaskGroup: true })
            .Select(item => WindowsCatalog.ScopeName(item.Scope))
            .Concat(WindowsPreferences.Rules.Where(rule => Draft.Target(rule.Id) != null)
                .Select(rule => rule.Group == PreferenceGroup.Power ? "系统" : "当前用户")).ToArray();
        ReviewInfo.Text = string.Join("    ·    ", scopes.GroupBy(s => s).Select(g => $"{g.Key} {g.Count()}")
            .Append($"关注项 {Draft.Count - scopes.Length}"));
        ReviewInfo.Visibility = Visibility.Visible;
        ReviewInfo.ToolTip = "按目标作用域统计，同一设置可以选择多个范围";
        Row(true, (Text("设置", "Quiet"), 1.6), (Text("当前", "Quiet"), 1), (Text("目标", "Quiet"), 1),
            (Text("范围或状态", "Quiet"), 1.1), (Text("操作", "Quiet"), -60));
        var entries = WindowsPreferences.Rules.Where(r => Draft.Target(r.Id) != null)
            .Select(rule => (Func<Border>)(() => PreferencePreview(rule)))
            .Concat(Draft.Catalog.Items.Select(item => (Func<Border>)(() => CatalogPreview(item))));
        _rowFactories = entries.ToArray();
    }

    private Border PreferencePreview(PreferenceRule rule)
    {
        string id = rule.Id;
        var reading = Data.Get(id);
        bool partial = reading.Stored.Any(f => f.State == StoredState.Unavailable);
        string state = Draft.Conflict(id) ? "存在冲突" : reading.ProfileDiffers() ? "会话与配置不同" :
            partial ? "记录不全" : rule.Group == PreferenceGroup.Power ? "系统" : "当前用户";
        return TableRow(false, (ReviewLink(id, rule.Name), 1.6), (DisplayValue(Data, rule, reading.Current, "Cyan"), 1),
            (DisplayValue(Data, rule, Draft.Target(id), "Accent"), 1),
            (Text(state, partial || Draft.Conflict(id) || reading.ProfileDiffers() ? "Thermal" : "Quiet"), 1.1),
            (ActionButton("移除", () => { Draft.Set(id, null); Render(); }), -60));
    }

    private Border CatalogPreview(CatalogSelection item)
    {
        var rule = WindowsCatalog.Rules[item.Id];
        bool conflict = Draft.Catalog.Conflict(item) || (item.Id is "D153" or "D154" && Draft.DependencyConflict != null);
        return TableRow(false, (ReviewLink(rule.Id, rule.Title), 1.6),
            (Text(Draft.Catalog.Get(item.Id, item.Scope).Label, "Cyan"), 1),
            (Text(item.Target, "Accent"), 1), (Text(conflict ? "存在冲突" : rule.TopicOnly || rule.TaskGroup ? "仅关注" :
                WindowsCatalog.ScopeName(item.Scope), conflict ? "Thermal" : "Quiet"), 1.1),
            (ActionButton("移除", () => { Draft.Catalog.Select(item.Id, item.Scope, null); Render(); }), -60));
    }

    private bool _showAll;
    private double _comparisonOffset;

    private void ToggleAll(object sender, RoutedEventArgs args)
    {
        if (_view == View.Preview)
        {
            if (!_showBreakdown) _comparisonOffset = ReviewScroll?.VerticalOffset ?? 0;
            _showBreakdown = !_showBreakdown;
            _listOffset = _showBreakdown ? 0 : _comparisonOffset;
            PageScroll.ScrollToTop();
        }
        else
        {
            _showAll = !_showAll;
            _listOffset = 0;
        }
        Render();
    }

    private void RenderRecovery()
    {
        Reset.Content = "关闭备份";
        Reset.IsEnabled = _archive != null;
        ReviewTitle.Text = "选用只加入「我的调整」，不写入系统";
        if (_archive == null)
        {
            var info = Text("打开备份后可对照原值、目标和本次读数。扩展规则只记录匹配状态。\n" +
                "恢复前须确认设备与账户、策略、应用日志和写后值。没有应用记录时，不认定任何差异由本程序造成。", "Quiet");
            info.TextWrapping = TextWrapping.Wrap;
            info.LineHeight = 20;
            Rows.Children.Add(info);
            return;
        }
        var archive = _archive;
        var source = archive.Original;
        string stamp = source.Context == PreferenceContext.Sample ? "" : $"    ·    {source.Captured:yyyy-MM-dd HH:mm:ss zzz}";
        int count = archive.Targets.Length + (archive.Selections?.Length ?? 0);
        ReviewInfo.Text = $"{_archiveName ?? "外部备份"}    ·    {source.ContextLabel}    ·    Build {source.Build}{stamp}    ·    {count} 项目标";
        ReviewInfo.ToolTip = ReviewInfo.Text;
        ReviewInfo.Visibility = Visibility.Visible;
        bool filter = count > 0 && archive.Targets.Length < WindowsPreferences.Rules.Count;
        ShowAll.Visibility = filter ? Visibility.Visible : Visibility.Collapsed;
        ShowAll.Content = _showAll ? "只看备份目标" : "展开全部原值";
        Row(true, (Text("项目", "Quiet"), 1.7), (Text("备份原值", "Quiet"), 1), (Text("备份目标", "Quiet"), 1),
            (Text("本次读数", "Quiet"), 1), (Text("核对结果", "Quiet"), 1.2), (Text("预览", "Quiet"), -55));
        var catalog = (archive.Selections ?? []).Reverse()
            .Select(item => (Func<Border>)(() => CatalogRecovery(archive, item)));
        var preferences = archive.Review(Data).Where(entry => !filter || _showAll || entry.Target != null)
            .Select(entry => (Func<Border>)(() => PreferenceRecovery(archive, entry)));
        _rowFactories = catalog.Concat(preferences).ToArray();
    }

    private Border CatalogRecovery(PreferenceBackup archive, CatalogSelection entry)
    {
        var source = archive.Original;
        var rule = WindowsCatalog.Rules[entry.Id];
        var current = Draft.Catalog.Get(entry.Id, entry.Scope);
        string result = source.Context != Data.Context || source.Session != Data.Session || source.Build != Data.Build ?
            "环境不同" : current.Status == RuleStatus.Inapplicable ? "条件不符" :
            current.Status is RuleStatus.Unknown or RuleStatus.Mixed ? "证据不足" :
            rule.TopicOnly || rule.TaskGroup ? "仅关注" : rule.PlanOnly || entry.Before.Status == RuleStatus.PlanOnly ? "仅草案" : current.Status == RuleStatus.Template ? "仅模板" :
            current.Status == RuleStatus.Offline ? "模拟预览" :
            Draft.Catalog.Conflict(entry) ? "匹配已变化" : "匹配未变";
        var link = ReviewLink(rule.Id, rule.TopicOnly ? rule.Title : rule.Title + "\n" + WindowsCatalog.ScopeName(entry.Scope));
        var use = Candidate(Draft.CanUse(archive, entry), Draft.Catalog.Target(entry.Id, entry.Scope) == entry.Target,
            () => Draft.Catalog.Select(entry.Id, entry.Scope, entry.Target));
        return TableRow(false, (link, 1.7), (Text(entry.Before.Label, "Violet"), 1), (Text(entry.Target), 1),
            (Text(current.Label, "Cyan"), 1), (Text(result, result == "匹配未变" ? "Quiet" : "Thermal"), 1.2), (use, -55));
    }

    private Border PreferenceRecovery(PreferenceBackup archive, RecoveryRow entry)
    {
        var rule = WindowsPreferences.Rule(entry.Id);
        var use = Candidate(Draft.CanUse(archive, entry), entry.Target != null && Draft.Target(entry.Id) == entry.Target,
            () => Draft.Set(entry.Id, entry.Target));
        if (entry.Target == null) use.Visibility = Visibility.Hidden;
        var target = entry.Target == null ? Text("保持") : DisplayValue(archive.Original, rule, entry.Target);
        return TableRow(false, (ReviewLink(rule.Id, rule.Name), 1.7),
            (DisplayValue(archive.Original, rule, entry.Original.Current, "Violet"), 1),
            (target, 1), (DisplayValue(Data, rule, entry.Now.Current, "Cyan"), 1),
            (Text(entry.Verdict, entry.Status == RecoveryStatus.Original ? "Quiet" : "Thermal"), 1.2), (use, -55));
    }

    private Button Candidate(bool available, bool selected, Action add)
    {
        var button = ActionButton(selected ? "已选" : "选用", () => { add(); Render(); });
        button.IsEnabled = !_stale && available;
        button.ToolTip = "仅核对一致、没有其他候选时可选用。已有目标需先在「我的调整」移除。";
        ToolTipService.SetShowOnDisabled(button, true);
        return button;
    }

    private void ResetClick(object sender, RoutedEventArgs args)
    {
        if (_view == View.Search) { ExitSearch(); return; }
        if (_view == View.Services) { LocateRule(WindowsCatalog.Rules["B141"]); return; }
        if (_view == View.Fields) { ClearFields(); return; }
        if (_view == View.Preview && _comparison != null)
        {
            EndComparison();
            Notice("");
            Render();
            return;
        }
        if (_view == View.Restore) { _archive = null; _archiveName = null; Notice(""); }
        else Draft.Clear();
        Render();
    }
}
