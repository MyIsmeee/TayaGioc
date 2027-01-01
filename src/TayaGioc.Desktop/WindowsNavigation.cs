using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    internal StackPanel Sidebar { get; } = new();
    internal StackPanel SearchBar { get; } = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _search = new()
    {
        Width = 170, Height = 30, MaxLength = 64, Padding = new Thickness(6, 0, 6, 0),
        VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "查找设置、分类、编号或字段，可用空格组合关键词，按 Esc 清除"
    };
    private readonly Dictionary<SettingsPage, Button> _tabs = [];
    private readonly Dictionary<string, SettingsPage> _lastPage = [];
    private readonly List<(Button Rail, Button Compact, Func<bool> Active)> _links = [];
    private bool _clearing;
    private View _beforeSearch;
    private double _beforeSearchOffset;

    internal void UseRail(bool visible)
    {
        CompactNav.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        if (visible) AreaPicker.Visibility = Visibility.Collapsed;
        UpdateSectionTitle();
    }

    private void UpdateSectionTitle() =>
        SectionName.Visibility = CompactNav.Visibility == Visibility.Visible && _view is View.Preview or View.Restore or View.Fields or View.Services
            ? Visibility.Collapsed : Visibility.Visible;

    private void BuildNavigation()
    {
        var picker = ActionButton("分类  ▾", () =>
        {
            CloseFilters();
            AreaPicker.Visibility = AreaPicker.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        });
        picker.Margin = new Thickness(0, 0, 5, 0);
        CompactNav.Children.Add(picker);
        Link("我的调整", "\uE9D5", () => SelectView(View.Preview), () => _view == View.Preview);
        Link("恢复核对", "\uE72C", () => SelectView(_recoveryMode), () => _view is View.Restore or View.Fields);
        var caption = Text("功能分类", "Quiet", 12);
        caption.Margin = new Thickness(10, 13, 0, 7);
        Sidebar.Children.Add(caption);
        foreach (var area in WindowsMenu.Pages.GroupBy(p => p.Area))
        {
            string key = area.Key;
            _lastPage.Add(key, area.First());
            string icon = key switch
            {
                "桌面与任务栏" => "\uE770", "资源管理器" => "\uE8B7", "右键菜单" => "\uE8FD",
                "输入与设备" => "\uE765", "游戏与性能" => "\uE7FC", "电源与启动" => "\uE945",
                "账户与隐私" => "\uE77B", "应用权限" => "\uE72E", "网络与安全" => "\uEA18",
                "更新与维护" => "\uE895", _ => "\uE71D"
            };
            Link(key, icon, () => SelectView(View.Browse, _lastPage[key]),
                () => _view is View.Browse or View.Services && _page.Area == key, area.Sum(p => p.Count));
            foreach (var page in area)
            {
                var tab = ActionButton("", () => SelectView(View.Browse, page));
                tab.Margin = new Thickness(0, 0, 5, 3);
                AutomationProperties.SetName(tab, page.Path);
                _tabs.Add(page, tab);
                Groups.Children.Add(tab);
            }
        }

        BuildFilters();
        SearchBar.Children.Add(Text("查找  ", "Quiet"));
        AutomationProperties.SetName(_search, "查找优化设置");
        _search.SetResourceReference(BackgroundProperty, "InputSurface");
        _search.SetResourceReference(BorderBrushProperty, "ControlLine");
        _search.SetResourceReference(ForegroundProperty, "Ink");
        _search.SetResourceReference(TextBox.CaretBrushProperty, "Accent");
        SearchBar.Children.Add(_search);
        var clear = ActionButton("清除", ExitSearch);
        clear.Height = 30;
        clear.Margin = new Thickness(6, 0, 0, 0);
        SearchBar.Children.Add(clear);
        _search.TextChanged += (_, _) =>
        {
            if (_clearing || _draft == null) return;
            ShowResults();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && (_view == View.Search || FilterPanel.Visibility == Visibility.Visible))
            {
                ExitSearch();
                e.Handled = true;
            }
            if (e.Key == Key.Enter && _view == View.Search && Matches() is [var match])
            {
                Locate(match);
                e.Handled = true;
            }
        };
    }

    private void Link(string name, string glyph, Action action, Func<bool> active, int? count = null)
    {
        var rail = ActionButton("", action);
        rail.Height = 29;
        rail.Padding = new Thickness(9, 0, 9, 0);
        rail.Margin = new Thickness(0, 0, 0, 1);
        rail.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(rail, name);
        var line = new DockPanel();
        var icon = Text(glyph, "Quiet", 15);
        icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.Width = 25;
        icon.ToolTip = name;
        line.Children.Add(icon);
        if (count is int total)
        {
            var number = Text(total.ToString(), "Quiet", 12);
            DockPanel.SetDock(number, Dock.Right);
            line.Children.Add(number);
        }
        line.Children.Add(new TextBlock { Text = name });
        rail.Content = line;
        Sidebar.Children.Add(rail);
        var compact = ActionButton(name, action);
        compact.Margin = new Thickness(0, 0, count == null ? 10 : 5, count == null ? 0 : 3);
        if (count == null) CompactNav.Children.Add(compact);
        else AreaPicker.Children.Add(compact);
        _links.Add((rail, compact, active));
    }

    private void UpdateNavigation()
    {
        UpdateSectionTitle();
        foreach (var (rail, compact, active) in _links)
        {
            bool selected = active();
            SelectButton(rail, selected);
            SelectButton(compact, selected);
            if (!selected) rail.Background = rail.BorderBrush = Brushes.Transparent;
        }
        Groups.Visibility = _view == View.Browse ? Visibility.Visible : Visibility.Collapsed;
        _lastPage[_page.Area] = _page;
        foreach (var (page, tab) in _tabs)
        {
            tab.Visibility = page.Area == _page.Area ? Visibility.Visible : Visibility.Collapsed;
            if (page.Area != _page.Area) continue;
            bool differs = page.Preferences.Any(r => Data.Get(r.Id).ProfileDiffers());
            tab.Content = $"{page.Name}  {page.Count}" + (differs ? " *" : "");
            tab.ToolTip = differs ? "会话读数与用户配置不同" : page.Path;
            SelectButton(tab, page == _page);
        }
    }

    private void ClearSearch()
    {
        _filter = SettingFilter.All;
        _filterPage = null;
        FilterPanel.Visibility = Visibility.Collapsed;
        _clearing = true;
        try { _search.Clear(); }
        finally { _clearing = false; }
    }

    private WindowsMenu.Entry[] Matches() => WindowsFilters.Find(Draft, _search.Text, _filter, _filterPage);

    private void Locate(WindowsMenu.Entry entry)
    {
        var bookmark = new SearchBookmark(_search.Text, _filter, _filterPage, _page, _selected, _expanded);
        SelectView(View.Browse, entry.Page, entry.Id, (View.Search, ReviewScroll?.VerticalOffset ?? 0));
        _bookmark = bookmark;
        BackToReview.Content = "‹ 返回查找结果";
    }

    private void LocateRule(CatalogRule rule) => SelectView(View.Browse, WindowsMenu.ForRule(rule.Id), rule.Id);

    private static void WrapTitle(Button button, string title)
    {
        var label = Text(title);
        label.TextWrapping = TextWrapping.Wrap;
        button.Height = double.NaN;
        button.MinHeight = 29;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Content = label;
    }

    private void RenderMatches()
    {
        var results = Matches();
        var range = _filterPage == null ? "全部分类" : _filterPage.Name;
        var status = _filter == SettingFilter.All ? "" : $"  ·  {Filters.Single(f => f.Mode == _filter).Name}";
        ReviewTitle.Text = $"{range}{status}    ·    匹配 {results.Length} 项";
        Reset.Content = "退出查找";
        Reset.IsEnabled = true;
        if (results.Length == 0)
        {
            var query = _search.Text.Trim();
            var help = _filterPage != null || _filter != SettingFilter.All ? null : WindowsCatalog.Rules.Values.FirstOrDefault(r => r.Intro &&
                (r.Id.Equals(query, StringComparison.OrdinalIgnoreCase) || r.Title == query));
            if (help != null) ReviewTitle.Text = "分类说明";
            var message = Text(help == null ? "没有匹配的设置，请更换关键词或筛选条件。" :
                help.Title + "    " + WindowsCatalog.Sections.Single(s => s.Id == help.Section).About, "Quiet");
            message.TextWrapping = TextWrapping.Wrap;
            Rows.Children.Add(message);
            return;
        }
        Row(true, (Text("  设置", "Quiet"), 1.6), (Text("分类路径", "Quiet"), 1.5),
            (Text("当前值", "Quiet"), 1.1), (Text("目标", "Quiet"), 1.1));
        VirtualRows(results, entry =>
        {
            var locate = ActionButton("", () => Locate(entry));
            var name = entry.DisplayName(Data);
            WrapTitle(locate, name);
            locate.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            locate.Margin = new Thickness(0, 0, 8, 0);
            locate.ToolTip = $"{name}    {entry.Id}";
            AutomationProperties.SetName(locate, name);
            TextBlock current, goal;
            if (entry.Page.Editor != null)
            {
                var rule = WindowsPreferences.Rule(entry.Id);
                current = DisplayValue(Data, rule, Data.Get(entry.Id).Current);
                goal = Draft.Target(entry.Id) is { } target ? DisplayValue(Data, rule, target, "Accent") : Text("保持", "Quiet");
            }
            else
            {
                var rule = WindowsCatalog.Rules[entry.Id];
                var scopes = rule.Scopes.Where(s => s != "Default").ToArray();
                current = Text(rule.Id == "B064" ? $"用户  {DiagnosticUserLabel}\n系统  {MachineLabel(rule.Id)}" :
                    rule.Id == "D004" ? $"用户  {StateFor(rule, "Current")}\n系统  {NotificationSystemLabel}" :
                    IsServiceTopic(rule.Id) ? ServiceTopicLabel(rule.Id) :
                    MachineTopics.ContainsKey(rule.Id) ? "系统 · " + MachineLabel(rule.Id) :
                    scopes.Length == 1 ? StateFor(rule, scopes[0]) :
                    string.Join("\n", scopes.Select(s => WindowsCatalog.ScopeName(s) + "  " + StateFor(rule, s))));
                var label = GoalLabel(rule);
                goal = Text(label, Pending(label) ? "Accent" : "Quiet");
                if (_filter == SettingFilter.Conflict) goal.SetResourceReference(TextBlock.ForegroundProperty, "Thermal");
            }
            var path = Text(entry.Page.Path, "Quiet");
            path.TextWrapping = TextWrapping.Wrap;
            if (entry.Page.Editor != PreferenceGroup.Power)
                current.TextWrapping = goal.TextWrapping = TextWrapping.Wrap;
            return TableRow(false, (locate, 1.6), (path, 1.5), (current, 1.1), (goal, 1.1));
        });
    }
}
