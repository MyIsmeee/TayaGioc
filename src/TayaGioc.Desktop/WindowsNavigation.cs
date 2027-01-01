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
        VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "输入设置名、规则编号或字段名，按 Esc 清除"
    };
    private readonly Dictionary<int, Button> _categories = [];
    private bool _clearing;
    private int _beforeSearch;

    internal void UseRail(bool visible) => Groups.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;

    private void BuildNavigation()
    {
        foreach (var (i, name) in new[] { "常用  12", "Dism++  161", "BoosterX  191" }.Index())
        {
            var select = ActionButton(name, () => ChangeProvider(i));
            select.Margin = new Thickness(0, 0, 6, 0);
            Providers.Children.Add(select);
        }
        foreach (int index in new[] { Preview, 0, 1, 2, 3, Restore })
        {
            var button = ActionButton("", () => SelectView(index));
            button.Height = 29;
            button.Margin = new Thickness(0, 0, 0, 2);
            button.Padding = new Thickness(12, 0, 12, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _categories.Add(index, button);
            UpdateCategory(index, "");
        }
        SearchBar.Children.Add(Text("查找规则    ", "Quiet"));
        AutomationProperties.SetName(_search, "查找优化规则");
        _search.SetResourceReference(BackgroundProperty, "InputSurface");
        _search.SetResourceReference(BorderBrushProperty, "ControlLine");
        _search.SetResourceReference(ForegroundProperty, "Ink");
        _search.SetResourceReference(TextBox.CaretBrushProperty, "Accent");
        SearchBar.Children.Add(_search);
        var clear = ActionButton("清除", () => _search.Clear());
        clear.Height = 30;
        clear.Margin = new Thickness(6, 0, 0, 0);
        SearchBar.Children.Add(clear);
        _search.TextChanged += (_, _) =>
        {
            if (_clearing || _draft == null) return;
            if (_view != Search) _beforeSearch = _view;
            _view = _search.Text.Trim().Length > 0 ? Search : _beforeSearch;
            _selected = "";
            Render();
            PageScroll.ScrollToTop();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _search.Clear();
            if (e.Key == Key.Enter && _view == Search)
            {
                var standard = Matches();
                var others = CatalogMatches();
                if (standard.Length + others.Length == 1)
                {
                    if (standard.Length == 1) Locate(standard[0]);
                    else LocateRule(others[0]);
                }
            }
        };
    }

    private void UpdateCategory(int index, string count)
    {
        var button = _categories[index];
        string caption = GroupsText[index];
        string[] glyphs = ["\uE8B7", "\uE765", "\uE790", "\uE945", "\uE9D5", "\uE72C"];
        var line = new DockPanel();
        var icon = Text(glyphs[index], _view == index ? "Accent" : "Quiet", 15);
        icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.Width = 25;
        line.Children.Add(icon);
        var number = Text(count, count.Contains('*') ? "Thermal" : "Quiet", 12);
        DockPanel.SetDock(number, Dock.Right);
        line.Children.Add(number);
        line.Children.Add(Text(caption, _view == index ? "Accent" : "Ink"));
        button.Content = line;
        button.ToolTip = index == Preview ? "变更预览 · 汇总已选目标" : caption;
        AutomationProperties.SetName(button, caption);
        SelectButton(button, _view == index);
        if (_view != index)
            button.Background = button.BorderBrush = Brushes.Transparent;
    }

    private void ClearSearch()
    {
        _clearing = true;
        try { _search.Clear(); }
        finally { _clearing = false; }
    }

    private PreferenceRule[] Matches()
    {
        var query = _search.Text.Trim();
        return WindowsPreferences.Rules.Where(rule =>
            new[] { rule.Name, rule.Id, rule.Source, GroupsText[(int)rule.Group], rule.Scope, rule.Impact }
                .Concat(rule.Fields).Any(text => text.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    private void Locate(PreferenceRule rule)
    {
        SelectView((int)rule.Group);
        ShowDetails(rule.Id);
        PageScroll.ScrollToTop();
    }

    private void RenderMatches()
    {
        var results = Matches();
        var extra = CatalogMatches();
        ReviewTitle.Text = $"匹配 {results.Length + extra.Length} 项    ·    点击名称定位到所属分组";
        Reset.Content = "退出查找";
        Reset.IsEnabled = true;
        Row(true, (Text("  设置", "Quiet"), 1.55), (Text("分组", "Quiet"), 1.1), (Text("作用域", "Quiet"), 1.1),
            (Text("当前值", "Quiet"), 1), (Text("目标值", "Quiet"), 1));
        foreach (var rule in results)
        {
            var locate = ActionButton(rule.Name, () => Locate(rule));
            locate.Margin = new Thickness(0, 0, 8, 0);
            var target = Draft.Target(rule.Id);
            Row(false, (locate, 1.55), (Text(GroupsText[(int)rule.Group]), 1.1), (Text(rule.Scope, "Quiet"), 1.1),
                (Text(Data.Describe(rule, Data.Get(rule.Id).Current), "Cyan"), 1),
                (Text(target == null ? "保持" : Data.Describe(rule, target), target == null ? "Quiet" : "Accent"), 1));
        }
        foreach (var rule in extra)
        {
            var section = SectionOf(rule);
            var locate = ActionButton("", () => LocateRule(rule));
            locate.Content = Text(rule.Title);
            locate.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            locate.Margin = new Thickness(0, 0, 8, 0);
            var resolved = Resolve(rule);
            Row(false, (locate, 1.55), (Text(section.Name), 1.1), (Text(section.Provider, "Quiet"), 1.1),
                (Text(StateFor(rule, resolved.Scopes[0]), "Cyan"), 1), (Text(GoalLabel(rule), "Accent"), 1));
        }
        if (results.Length + extra.Length == 0) Rows.Children.Add(Text("没有匹配的规则，请尝试设置名称、编号或字段名。", "Quiet"));
    }
}
