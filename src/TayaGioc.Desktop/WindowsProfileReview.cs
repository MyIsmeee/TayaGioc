using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private void RenderComparison(WindowsProfile comparison)
    {
        var review = comparison.Compare(Draft);
        ReviewTitle.Text = $"方案 B    {comparison.Name}";
        ReviewTitle.TextWrapping = TextWrapping.NoWrap;
        ReviewTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        ReviewTitle.ToolTip = $"{comparison.Name}    ·    Build {comparison.Build}\n{_comparisonPath ?? "对照快照"}";
        ReviewInfo.Text = review.Summary;
        ReviewInfo.Visibility = Visibility.Visible;
        ReviewInfo.ToolTip = review.Details;
        Reset.Content = "结束比较";
        Reset.IsEnabled = true;
        ShowAll.Content = _showBreakdown ? "查看明细" : "差异汇总";
        ShowAll.Visibility = MergeProfile.Visibility = Visibility.Visible;
        MergeProfile.IsEnabled = !_stale && review.CanMerge;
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
        Row(true, (Text("设置与范围", "Quiet"), 1.8), (Text("本次读数", "Quiet"), 1),
            (Text("目标 A", "Quiet"), 1), (Text("目标 B", "Quiet"), 1),
            (Text("核对", "Quiet"), 1), (Text("补入 A", "Quiet"), -56));
        VirtualRows(review.Rows, ComparisonRow);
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
            (Cell(entry.Verdict, entry.Different ? "Ink" : "Quiet"), 1), (use, -56));
    }
}
