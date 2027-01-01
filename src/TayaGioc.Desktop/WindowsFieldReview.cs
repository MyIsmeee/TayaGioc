using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private enum FieldFilter { All, Changed, Missing, Unavailable, NotCollected, Policy, Merged, Review }
    private FieldFilter _fieldFilter;
    private string? _fieldRule;

    private static readonly (FieldFilter Mode, string Name, Func<FieldReviewRow, bool> Match)[] FieldFilters =
    [
        (FieldFilter.All, "全部", _ => true),
        (FieldFilter.Changed, "有变化", r => r.Difference == FieldDifference.Changed),
        (FieldFilter.Missing, "缺键或值", r => r.Missing),
        (FieldFilter.Unavailable, "不可读", r => r.Unavailable),
        (FieldFilter.NotCollected, "版本未采集", r => r.NotCollected),
        (FieldFilter.Policy, "策略", r => r.Policy),
        (FieldFilter.Merged, "合并视图", r => r.Merged),
        (FieldFilter.Review, "需复核", r => r.RequiresReview)
    ];

    private bool HasFields(string id) => _fields.Rows.Any(r => r.Id == id);

    private void InspectNativeClick(object sender, RoutedEventArgs args) => InspectRule(_selected);

    private void InspectRule(string id)
    {
        if (_invalid || _pending != null || !HasFields(id)) return;
        _fieldRule = id;
        _fieldFilter = FieldFilter.All;
        Notice("");
        SelectView(View.Fields);
    }

    private void RenderFieldReview()
    {
        var baseline = _fields.Original;
        var reference = _fields.Reference;
        bool compare = _fields.Comparison != null;
        bool isLive = _fields.Live != null && reference == null;
        string right = isLive ? _stale ? "上次读数" : "本次读数" : compare ? "对照文件" : "原值文件";
        Reset.Content = "关闭原值";
        Reset.Visibility = baseline == null ? Visibility.Collapsed : Visibility.Visible;
        Reset.IsEnabled = baseline != null;
        ReviewTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        ReviewTitle.TextWrapping = TextWrapping.NoWrap;
        if (_fields.Rows.Length == 0)
        {
            ReviewTitle.Text = "尚未打开字段记录";
            var hint = Text("打开一份 .winfields.json 查看字段，再点「对照文件」比较第二份记录。\n离线核对不读取本机，不替换目标或备份。", "Quiet");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.LineHeight = 22;
            Rows.Children.Add(hint);
            return;
        }

        static string Describe(FieldSnapshot file) =>
            $"v{file.Version} · {file.Captured:yyyy-MM-dd HH:mm:ss zzz} · Build {file.Build} · 会话 {file.Session}";
        var rightFile = _fields.Right ?? baseline!;
        string source = reference != null ? _fields.ReferenceName! : isLive ? $"{Data.ContextLabel} · {right}" : _fields.OriginalName!;
        ReviewTitle.Text = compare ? $"{_fields.OriginalName}    →    {source}" : source;
        ReviewTitle.ToolTip = (compare ? $"{_fields.OriginalName}    {Describe(baseline!)}\n" : "") +
            $"{source}    {Describe(rightFile)}\n记录时间和会话编号不能证明设备或账户相同。";
        string provenance = isLive && Data.Context == PreferenceContext.Background ? "后台读数，未核对交互桌面" :
            isLive ? "本次采集" : compare ? "两份外部文件" : "外部原值文件";
        bool mixedVersions = compare && baseline!.Version != rightFile.Version;
        if (compare) provenance += $"    v{baseline!.Version} → v{rightFile.Version}";
        ReviewInfo.Text = compare
            ? $"{provenance}    ·    {_fields.Comparison!.Summary}"
            : $"{provenance}    ·    {Describe(rightFile)}    ·    " +
                (isLive ? "打开原值可比较" : "可再选择对照文件");
        if (_fieldRule != null)
            ReviewInfo.Text = $"{provenance}    ·    {WindowsMenu.ForRule(_fieldRule).Path}    ·    仅列出本项成员";
        ReviewInfo.Visibility = Visibility.Visible;
        ReviewInfo.ToolTip = ReviewTitle.ToolTip;
        if (compare && (baseline!.Build != rightFile.Build || baseline.Session != rightFile.Session))
        {
            ReviewInfo.Text = $"{provenance}    ·    环境不同    Build {baseline.Build} / {rightFile.Build}    ·    会话 {baseline.Session} / {rightFile.Session}    ·    不判断变化";
        }

        ComparisonFilters.Visibility = Visibility.Visible;
        var scope = _fieldRule == null ? _fields.Rows : _fields.Rows.Where(r => r.Id == _fieldRule).ToArray();
        if (_fieldRule != null)
        {
            var clear = ActionButton($"{_fieldRule}   ×", () => { ResetFieldView(); Render(); });
            clear.ToolTip = "清除本项限制，显示全部设置";
            clear.Margin = new Thickness(0, 0, 6, 3);
            ComparisonFilters.Children.Add(clear);
        }
        var visible = scope;
        foreach (var (mode, label, matches) in FieldFilters)
        {
            if (!compare && mode == FieldFilter.Changed) continue;
            if (!mixedVersions && mode == FieldFilter.NotCollected) continue;
            int count = scope.Count(matches);
            bool selected = _fieldFilter == mode;
            if (selected && mode != FieldFilter.All) visible = scope.Where(matches).ToArray();
            var button = ActionButton($"{label}  {count}", () =>
            {
                _fieldFilter = mode;
                _listOffset = 0;
                PageScroll.ScrollToTop();
                Render();
            });
            button.Tag = mode;
            button.Padding = new Thickness(6, 0, 6, 0);
            button.Height = 26;
            button.IsEnabled = count > 0;
            button.Margin = new Thickness(0, 0, 5, 3);
            AutomationProperties.SetName(button, label);
            SelectButton(button, selected);
            ComparisonFilters.Children.Add(button);
        }
        if (visible.Length == 0)
        {
            Rows.Children.Add(Text("没有符合条件的字段。可切换到「全部」查看。", "Quiet"));
            return;
        }

        static (FrameworkElement, double)[] Columns(FrameworkElement name, FrameworkElement field,
            FrameworkElement? before, FrameworkElement now, FrameworkElement verdict) => before == null
                ? [(name, 1.55), (field, 1.65), (now, 1.4), (verdict, -92)]
                : [(name, 1.65), (field, 1.45), (before, 1.12), (now, 1.12), (verdict, -82)];
        Row(true, Columns(Text("设置与范围", "Quiet"), Text("字段", "Quiet"),
            compare ? Text("原值", "Quiet") : null, Text(right, "Quiet"), Text(compare ? "核对结果" : "状态", "Quiet")));
        VirtualRows(visible, entry =>
        {
            var link = ReviewLink(entry.Id, entry.Name + "\n" + entry.ScopeName);
            if (!isLive) link.ToolTip += "\n将打开当前工作区的设置，外部读数只用于比较。";
            TextBlock Cell(string value, string role)
            {
                var cell = Text(value, role, 12);
                cell.Margin = new Thickness(0, 2, 6, 2);
                cell.TextWrapping = TextWrapping.Wrap;
                cell.TextTrimming = TextTrimming.CharacterEllipsis;
                cell.MaxHeight = 60;
                cell.ToolTip = entry.Detail;
                cell.ToolTipOpening += (_, _) => cell.ToolTip = new TextBlock
                    { Text = entry.Detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 500 };
                return cell;
            }
            var field = Cell(entry.Field, "Quiet");
            var now = Cell(entry.Now, entry.Unavailable ? "Quiet" : "Cyan");
            var state = Cell(entry.Verdict, entry.RequiresReview ? "Thermal" : "Quiet");
            return TableRow(false, Columns(link, field, compare ? Cell(entry.Before, "Violet") : null, now, state));
        });
    }
}
