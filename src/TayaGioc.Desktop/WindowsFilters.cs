using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private static readonly (SettingFilter Mode, string Name, string Hint)[] Filters =
    [
        (SettingFilter.All, "全部", "包含说明和关注项，同一个设置只列一次"),
        (SettingFilter.Editable, "可调整", "至少一个范围可拟定目标，包括离线意向"),
        (SettingFilter.Observed, "有读数", "有会话值、配置匹配、字段数值或任务组读数。服务按启动配置筛选，运行状态请看服务一览"),
        (SettingFilter.Selected, "已选择", "已指定目标或加入核对清单"),
        (SettingFilter.Different, "有差异", "目标与同一范围的读数不同，或会话与用户配置不一致"),
        (SettingFilter.Pending, "待核对", "读数缺失、未配置或成员状态混合"),
        (SettingFilter.Conflict, "存在冲突", "原值漂移、目标计划消失或电源目标冲突"),
        (SettingFilter.ReadOnly, "只读", "只提供核对或保护说明"),
        (SettingFilter.DraftOnly, "仅草案", "没有可靠的读数，只记录离线目标"),
        (SettingFilter.Checklist, "核对清单", "可加入关注的主题和计划任务"),
        (SettingFilter.Inapplicable, "条件不符", "所有范围都不满足适用条件")
    ];

    private Button _filterButton = null!;
    private readonly Dictionary<SettingFilter, Button> _filters = [];
    private SettingFilter _filter;
    private SettingsPage? _filterPage;
    private sealed record SearchBookmark(string Query, SettingFilter Filter, SettingsPage? Scope,
        SettingsPage Page, string Selected, string? Expanded);
    private SearchBookmark? _bookmark;

    private void BuildFilters()
    {
        _filterButton = ActionButton("筛选  ▾", () =>
        {
            if (FilterPanel.Visibility == Visibility.Visible) CloseFilters();
            else
            {
                AreaPicker.Visibility = Visibility.Collapsed;
                FilterPanel.Visibility = Visibility.Visible;
                RefreshFilters();
            }
        });
        _filterButton.Height = 30;
        _filterButton.Margin = new Thickness(0, 0, 8, 0);
        _filterButton.ToolTip = "按状态筛选全部分类或当前子组，可同时输入关键词";
        AutomationProperties.SetName(_filterButton, "按设置状态筛选");
        SearchBar.Children.Add(_filterButton);
        foreach (var (mode, name, hint) in Filters)
        {
            var button = ActionButton(name, () =>
            {
                _filter = mode;
                CloseFilters();
                ShowResults(true);
            });
            button.ToolTip = hint;
            button.Margin = new Thickness(0, 0, 5, 4);
            button.Height = 27;
            button.Padding = new Thickness(6, 0, 6, 0);
            AutomationProperties.SetName(button, name);
            FilterOptions.Children.Add(button);
            _filters.Add(mode, button);
        }
    }

    private void RefreshFilters()
    {
        bool open = FilterPanel.Visibility == Visibility.Visible;
        var active = _view == View.Search && (_filter != SettingFilter.All || _filterPage != null);
        _filterButton.Content = (active ? Filters.Single(f => f.Mode == _filter).Name : "筛选") + (open ? "  ▴" : "  ▾");
        SelectButton(_filterButton, open || active);
        if (!open) return;

        FilterScope.Children.Clear();
        var caption = Text("筛选范围    ", "Quiet", 12);
        FilterScope.Children.Add(caption);
        foreach (var page in new SettingsPage?[] { null, _page })
        {
            var choice = ActionButton(page == null ? "全部分类" : $"仅本组 · {page.Name}", () =>
            {
                _filterPage = page;
                ShowResults(true);
            });
            choice.Height = 25;
            choice.Margin = new Thickness(0, 0, 6, 0);
            SelectButton(choice, page == _filterPage);
            FilterScope.Children.Add(choice);
        }
        FilterScope.Children.Add(Text("  按设置计数，同一项可符合多种状态", "Quiet", 12));
        var entries = WindowsFilters.Find(Draft, _search.Text, page: _filterPage);
        var states = entries.Select(e => WindowsFilters.Describe(e, Draft)).ToArray();
        foreach (var (mode, name, _) in Filters)
        {
            int count = mode == SettingFilter.All ? states.Length : states.Count(s => (s & mode) != 0);
            var button = _filters[mode];
            button.Content = $"{name}  {count}";
            SelectButton(button, _filter == mode);
        }
    }

    private void HideFilters(object sender, RoutedEventArgs args) => CloseFilters();

    private void CloseFilters()
    {
        FilterPanel.Visibility = Visibility.Collapsed;
        RefreshFilters();
    }

    private void ShowResults(bool browseAll = false)
    {
        if (_view != View.Search)
        {
            _beforeSearch = _view;
            _beforeSearchOffset = ReviewScroll?.VerticalOffset ?? 0;
        }
        bool searching = browseAll || _filter != SettingFilter.All || _filterPage != null ||
            !string.IsNullOrWhiteSpace(_search.Text);
        _view = searching ? View.Search : _beforeSearch;
        _listOffset = searching ? 0 : _beforeSearchOffset;
        AreaPicker.Visibility = Visibility.Collapsed;
        Render();
        PageScroll.ScrollToTop();
    }

    private void ExitSearch()
    {
        ClearSearch();
        if (_view == View.Search) ShowResults();
        else RefreshFilters();
    }

    private void RestoreSearch(SearchBookmark bookmark)
    {
        _bookmark = null;
        _page = bookmark.Page;
        _expanded = bookmark.Expanded;
        _selected = bookmark.Selected;
        _filter = bookmark.Filter;
        _filterPage = bookmark.Scope;
        _clearing = true;
        try { _search.Text = bookmark.Query; }
        finally { _clearing = false; }
    }
}
