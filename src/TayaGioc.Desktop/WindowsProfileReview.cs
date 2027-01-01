using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private static readonly (WindowsProfileFilter Mode, string Name, string Hint)[] ProfileFilters =
    [
        (WindowsProfileFilter.All, "全部", "每个设置与作用域只计一项，同一项可以符合多个筛选条件"),
        (WindowsProfileFilter.Different, "A/B 差异", "两个方案的目标不同，包括仅在一侧选择的目标"),
        (WindowsProfileFilter.ObservedDifferent, "读数不同", "本次读数明确与 B 不同，排除模板、关注项和缺测"),
        (WindowsProfileFilter.Conflict, "依赖冲突", "与 A 中已有目标存在依赖冲突的 B 目标"),
        (WindowsProfileFilter.Inapplicable, "不适用", "当前环境不支持的 B 目标，包括未列出的电源计划"),
        (WindowsProfileFilter.CanUse, "可加入", "可以补入 A 的缺项，保留 A 中已有目标")
    ];

    private WindowsProfileFilter _comparisonFilter;

    private void RenderComparisonFilters(WindowsProfileRow[] rows)
    {
        ComparisonFilters.Visibility = Visibility.Visible;
        foreach (var (mode, name, hint) in ProfileFilters)
        {
            int count = rows.Count(row => row.Matches(mode));
            var button = ActionButton($"{name}  {count}", () =>
            {
                if (_comparisonFilter == mode) return;
                _comparisonFilter = mode;
                _listOffset = 0;
                PageScroll.ScrollToTop();
                Render();
            });
            button.Tag = mode;
            button.ToolTip = hint;
            button.Height = 26;
            button.Padding = new Thickness(7, 0, 7, 0);
            button.Margin = new Thickness(0, 0, 5, 2);
            SelectButton(button, _comparisonFilter == mode);
            ComparisonFilters.Children.Add(button);
        }
    }

    private void RenderComparison(WindowsProfile comparison)
    {
        var review = comparison.Compare(Draft);
        ReviewTitle.Text = $"方案 B    {comparison.Name}";
        ReviewTitle.TextWrapping = TextWrapping.NoWrap;
        ReviewTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        ReviewTitle.ToolTip = $"{comparison.Name}    ·    Build {comparison.Build}\n{_comparisonPath ?? "对照快照"}";
        ReviewInfo.Text = review.Summary;
        ReviewInfo.Visibility = _showBreakdown ? Visibility.Visible : Visibility.Collapsed;
        ReviewInfo.ToolTip = review.Details;
        Reset.Content = "结束比较";
        Reset.IsEnabled = true;
        ShowAll.Content = _showBreakdown ? "返回明细" : "差异汇总";
        ShowAll.Visibility = review.Rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        MergeProfile.Visibility = _showBreakdown ? Visibility.Collapsed : Visibility.Visible;
        MergeProfile.IsEnabled = !_showBreakdown && !_stale && review.Rows.Any(r => r.CanUse && r.Matches(_comparisonFilter));
        MergeProfile.Content = _comparisonFilter == WindowsProfileFilter.All ? "补入缺项" : "补入筛选项";
        MergeProfile.ToolTip = "仅补入当前列表中可加入的目标，保留 A 的已有候选";
        AdoptProfile.Visibility = _comparisonPath == null ? Visibility.Collapsed : Visibility.Visible;
        AdoptProfile.IsEnabled = !_stale && review.CanReplace;
        AdoptProfile.ToolTip = review.CanReplace ? "确认后打开整份方案 B，替换 A 的全部候选" :
            "部分目标不适用或无法完整保留。请逐项核对，已有候选不会被替换";
        ToolTipService.SetShowOnDisabled(AdoptProfile, true);
        if (_showBreakdown || review.Rows.Length == 0)
        {
            var report = Text(review.Rows.Length == 0 ? "两份方案均未选择目标。" : review.Details);
            report.TextWrapping = TextWrapping.Wrap;
            report.LineHeight = 23;
            report.ToolTip = null;
            Rows.Children.Add(report);
            return;
        }
        RenderComparisonFilters(review.Rows);
        var rows = _comparisonFilter == WindowsProfileFilter.All ? review.Rows :
            review.Rows.Where(row => row.Matches(_comparisonFilter)).ToArray();
        if (rows.Length == 0)
        {
            Rows.Children.Add(Text("没有符合条件的目标。选择「全部」查看两份方案。", "Quiet"));
            return;
        }
        Row(true, (Text("设置与范围", "Quiet"), 1.8), (Text("本次读数", "Quiet"), 1),
            (Text("目标 A", "Quiet"), 1), (Text("目标 B", "Quiet"), 1),
            (Text("核对", "Quiet"), 1), (Text("补入 A", "Quiet"), -56));
        VirtualRows(rows, ComparisonRow);
    }

    private Border ComparisonRow(WindowsProfileRow entry)
    {
        TextBlock Cell(string value, string role)
        {
            var cell = Text(value, role);
            cell.Margin = new Thickness(0, 2, 6, 2);
            cell.TextWrapping = TextWrapping.Wrap;
            cell.MaxHeight = 100;
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            cell.ToolTip = value + "\n" + entry.Detail;
            return cell;
        }
        var use = ActionButton("加入", () => AddFromComparison(entry));
        use.IsEnabled = !_stale && entry.CanUse;
        use.ToolTip = entry.Detail;
        ToolTipService.SetShowOnDisabled(use, true);
        var link = ReviewLink(entry.Id, entry.Name + "\n" + entry.ScopeName);
        return TableRow(false, (link, 1.8), (Cell(entry.Current, "Cyan"), 1),
            (Cell(entry.Candidate, "Accent"), 1), (Cell(entry.Target, "Violet"), 1),
            (Cell(entry.Verdict, entry.DependencyConflict || entry.Inapplicable ? "Thermal" :
                entry.Different ? "Ink" : "Quiet"), 1), (use, -56));
    }
}
