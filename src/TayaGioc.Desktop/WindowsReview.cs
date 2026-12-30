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
    }

    private void RenderPreview()
    {
        ReviewTitle.Text = $"我的调整    ·    变更预览   {Draft.Count} 项";
        Reset.Content = "清空目标";
        Reset.IsEnabled = Draft.Count > 0;
        if (Draft.Count == 0)
        {
            Rows.Children.Add(Text("尚未选择目标。可从前四个分组逐项选择，原值保持不变。", "Quiet"));
            return;
        }
        Row(true, (Text("设置", "Quiet"), 1.6), (Text("当前", "Quiet"), 1), (Text("目标", "Quiet"), 1),
            (Text("原值记录", "Quiet"), 1.1), (Text("操作", "Quiet"), -60));
        foreach (var rule in WindowsPreferences.Rules)
        {
            string id = rule.Id;
            if (Draft.Target(id) is not { } goal) continue;
            var reading = Data.Get(id);
            bool partial = reading.Stored.Any(f => f.State == StoredState.Unavailable);
            string state = Draft.Conflict(id) ? "存在冲突" : reading.ProfileDiffers() ? "会话与配置不同" :
                partial ? "记录不全" : Draft.Dirty ? "待保存" : "已导出";
            Row(false, (ItemTitle(rule), 1.6), (Text(Data.Describe(rule, reading.Current), "Cyan"), 1),
                (Text(Data.Describe(rule, goal), "Accent"), 1), (Text(state, partial || Draft.Conflict(id) || reading.ProfileDiffers() ? "Thermal" : "Quiet"), 1.1),
                (ActionButton("移除", () => { Draft.Set(id, null); Render(); }), -60));
        }
    }

    private bool _showAll;

    private void ToggleAll(object sender, RoutedEventArgs args)
    {
        _showAll = !_showAll;
        Render();
    }

    private void RenderRecovery()
    {
        Reset.Content = "关闭备份";
        Reset.IsEnabled = _archive != null;
        ReviewTitle.Text = "恢复核对    ·    仅预览";
        var info = Text("保存备份会记录 12 项原值及目标。打开备份后按拟定顺序逆序核对，已变化的原值需人工确认。\n" +
            "恢复前须确认设备与账户、策略、应用日志和写后值。没有应用记录时，不认定任何差异由本程序造成。", "Quiet", 12);
        info.TextWrapping = TextWrapping.Wrap;
        info.LineHeight = 20;
        if (_archive == null)
        {
            Rows.Children.Add(info);
            return;
        }
        var source = _archive.Original;
        string stamp = source.Context == PreferenceContext.Sample ? "" : $"    ·    {source.Captured:yyyy-MM-dd HH:mm:ss zzz}";
        var banner = Text($"外部备份    {source.ContextLabel}    ·    Build {source.Build}{stamp}    ·    {_archive.Targets.Length} 项目标", "Violet");
        bool filter = _archive.Targets.Length is > 0 and < 12;
        ShowAll.Visibility = filter ? Visibility.Visible : Visibility.Collapsed;
        ShowAll.Content = _showAll ? "只看备份目标" : "查看全部 12 项";
        banner.Margin = new Thickness(0, 0, 0, 6);
        Rows.Children.Add(banner);
        Row(true, (Text("项目", "Quiet"), 1.7), (Text("备份原值", "Quiet"), 1), (Text("备份目标", "Quiet"), 1),
            (Text("本次读数", "Quiet"), 1), (Text("核对结果", "Quiet"), 1.2));
        foreach (var entry in _archive.Review(Data))
        {
            if (filter && !_showAll && entry.Target == null) continue;
            var rule = WindowsPreferences.Rule(entry.Id);
            Row(false, (ItemTitle(rule), 1.7), (Text(source.Describe(rule, entry.Original.Current), "Violet"), 1),
                (Text(entry.Target == null ? "保持" : source.Describe(rule, entry.Target)), 1),
                (Text(Data.Describe(rule, entry.Now.Current), "Cyan"), 1),
                (Text(entry.Verdict, entry.Status == RecoveryStatus.Original ? "Quiet" : "Thermal"), 1.2));
        }
        info.Margin = new Thickness(0, 7, 0, 0);
        Rows.Children.Add(info);
    }

    private void ResetClick(object sender, RoutedEventArgs args)
    {
        if (_view == Search) { _search.Clear(); return; }
        if (_view == Restore) { _archive = null; Notice(""); }
        else Draft.Clear();
        Render();
    }
}
