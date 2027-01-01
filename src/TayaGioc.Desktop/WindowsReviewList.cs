using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public sealed class WindowsReviewList : ListBox
{
    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        ((ListBoxItem)element).Content = ((Func<Border>)item)();
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        ((ListBoxItem)element).Content = null;
        base.ClearContainerForItemOverride(element, item);
    }
}

public partial class WindowsPage
{
    private Func<Border>[]? _rowFactories;
    private double? _listOffset;
    private (View Origin, double Offset)? _returnTo;

    private VirtualizingStackPanel? ReviewScroll
    {
        get
        {
            if (ReviewList.Template?.FindName("Presenter", ReviewList) is ItemsPresenter presenter &&
                VisualTreeHelper.GetChildrenCount(presenter) > 0)
                return VisualTreeHelper.GetChild(presenter, 0) as VirtualizingStackPanel;
            return null;
        }
    }

    // Each recycled item gets a fresh row and handlers for its current stable ID.
    // Never keep buttons from off-screen rows in the editor's title dictionary.
    private void VirtualRows<T>(IReadOnlyList<T> items, Func<T, Border> render) =>
        _rowFactories = items.Select(item => (Func<Border>)(() => render(item))).ToArray();

    private void BindReviewList()
    {
        bool show = _rowFactories is { Length: > 0 };
        bool reset = show && (_listOffset ?? 0) == 0 && ReviewScroll?.VerticalOffset > 0;
        ReviewPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        ReviewList.ItemsSource = _rowFactories;
        if (show)
        {
            ReviewList.ApplyTemplate();
            ReviewScroll?.SetVerticalOffset(_listOffset ?? 0);
            // A replacement with the same number of items can retain the previous
            // scroll anchor when row heights change. Explicitly reveal row zero.
            if (reset) ReviewList.ScrollIntoView(_rowFactories![0]);
        }
        _listOffset = null;
    }

    private Button ReviewLink(string id, string title)
    {
        var page = WindowsMenu.ForRule(id);
        var button = ActionButton("", () =>
        {
            var origin = _view;
            var offset = ReviewScroll?.VerticalOffset ?? 0;
            SelectView(View.Browse, page, id, (origin, offset));
            BackToReview.Content = origin switch
            {
                View.Restore => "‹ 返回恢复核对", View.Fields => "‹ 返回字段核对",
                View.Services => "‹ 返回服务一览", _ => "‹ 返回我的调整"
            };
        });
        WrapTitle(button, title);
        button.ToolTip = $"前往 {page.Path} · {id}";
        AutomationProperties.SetName(button, $"前往{title}");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Margin = new Thickness(0, 2, 8, 2);
        return button;
    }

    private void BackClick(object sender, RoutedEventArgs args)
    {
        if (_returnTo is not { } target || _invalid || _pending != null) return;
        _returnTo = null;
        _listOffset = target.Offset;
        _view = target.Origin;
        if (_view == View.Services) _page = WindowsMenu.ForRule("B141");
        _selected = "";
        _expanded = null;
        if (_view == View.Search && _bookmark != null) RestoreSearch(_bookmark);
        Render();
    }

    private TextBlock DisplayValue(PreferenceSnapshot snapshot, PreferenceRule rule,
        PreferenceValue? value, string role = "Ink")
    {
        var label = Text(snapshot.Describe(rule, value), role);
        label.Margin = new Thickness(0, 0, 8, 0);
        if (value?.Scheme is not Guid id) return label;
        var plan = snapshot.Schemes.FirstOrDefault(p => p.Id == id);
        label.ToolTip = $"{plan?.Name ?? "计划缺失"}\n{id:D}";
        IEnumerable<PowerChoice> plans = snapshot.Schemes;
        if (_view == View.Restore && _archive != null) plans = Data.Schemes.Concat(_archive.Original.Schemes);
        var others = plans.Where(p => p.Id != id).ToArray();
        if (plan == null || others.Any(p => p.Name == plan.Name) || plan.Name.Length > 6)
        {
            // A truncated identifier is useful only if it distinguishes the plans
            // in both snapshots. Fall back to the full ID for a prefix collision.
            var code = id.ToString("N");
            string index = others.Any(p => p.Id.ToString("N")[..8] == code[..8])
                ? string.Join("\n", code[..8], code[8..16], code[16..24], code[24..]) : code[..8];
            label.Text = $"{index}\n{plan?.Name ?? "计划缺失"}";
            label.FontSize = 12;
        }
        return label;
    }
}
