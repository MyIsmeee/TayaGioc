using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private int _provider = 1;
    private RuleSection _section = WindowsCatalog.Sections[0];
    private string? _expanded;
    private bool _onlyValues;
    private readonly Dictionary<string, Button> _chapterButtons = [];
    private int _shownProvider = -1;

    private static RuleSection SectionOf(CatalogRule rule) => WindowsCatalog.Sections.Single(s => s.Id == rule.Section);
    private static CatalogRule Resolve(CatalogRule rule) =>
        rule.Alias is { } id && WindowsCatalog.Rules.TryGetValue(id, out var linked) ? linked : rule;

    private CatalogRule[] CatalogMatches()
    {
        string query = _search.Text.Trim();
        return WindowsCatalog.Rules.Values.Where(rule =>
            new[] { rule.Id, rule.Title, rule.Topic ?? "", SectionOf(rule).Name, SectionOf(rule).Provider }
                .Concat(rule.Fields).Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    private RuleSection[] Chapters() => WindowsCatalog.Sections
        .Where(s => s.Id[0] == (_provider == 1 ? 'D' : 'B')).ToArray();

    private void ChangeProvider(int provider)
    {
        if (provider == 0) { SelectView(0); return; }
        _provider = provider;
        SelectSection(Chapters()[0]);
    }

    private void SelectSection(RuleSection section, string? expanded = null)
    {
        if (expanded != null || section != _section) _onlyValues = false;
        _provider = section.Id[0] == 'D' ? 1 : 2;
        _section = section;
        _expanded = expanded;
        SelectView(Catalog);
    }

    private void LocateRule(CatalogRule rule)
    {
        SelectSection(SectionOf(rule), rule.Id);
        _chapterButtons[_section.Id].BringIntoView();
    }

    private void UpdateNavigation()
    {
        for (int i = 0; i < Providers.Children.Count; i++)
            SelectButton((Button)Providers.Children[i], i == _provider);
        if (_shownProvider != _provider)
        {
            _shownProvider = _provider;
            Sidebar.Children.Clear();
            Groups.Children.Clear();
            _chapterButtons.Clear();
            Sidebar.Children.Add(_categories[Preview]);
            Sidebar.Children.Add(_categories[Restore]);
            var caption = Text(_provider switch { 1 => "系统优化    /    21 组", 2 => "优化主题    /    12 组", _ => "常用设置" }, "Quiet", 12);
            caption.Margin = new Thickness(10, 13, 0, 7);
            Sidebar.Children.Add(caption);
            if (_provider == 0)
            {
                for (int i = 0; i < 4; i++) Sidebar.Children.Add(_categories[i]);
                foreach (var button in _groups) Groups.Children.Add(button);
            }
            else
            {
                foreach (var section in Chapters())
                {
                    var button = ActionButton("", () => SelectSection(section));
                    button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    button.Height = 29;
                    button.Padding = new Thickness(9, 0, 9, 0);
                    button.Margin = new Thickness(0, 0, 0, 1);
                    button.ToolTip = section.Name;
                    AutomationProperties.SetName(button, section.Name);
                    _chapterButtons.Add(section.Id, button);
                    Sidebar.Children.Add(button);
                }
                Groups.Children.Add(ActionButton("‹ 上一组", () => StepChapter(-1)));
                Groups.Children.Add(ActionButton("下一组 ›", () => StepChapter(1)));
                Groups.Children.Add(_groups[Preview]);
                Groups.Children.Add(_groups[Restore]);
            }
        }
        if (_provider == 0) return;
        foreach (var section in Chapters())
        {
            var button = _chapterButtons[section.Id];
            bool selected = _view == Catalog && section.Id == _section.Id;
            var content = new DockPanel();
            var count = Text(section.Rules.Length.ToString(), selected ? "Accent" : "Quiet", 12);
            DockPanel.SetDock(count, Dock.Right);
            content.Children.Add(count);
            content.Children.Add(Text(section.Name, selected ? "Accent" : "Ink"));
            button.Content = content;
            SelectButton(button, selected);
            if (!selected) button.Background = button.BorderBrush = Brushes.Transparent;
        }
    }

    private void StepChapter(int offset)
    {
        var sections = Chapters();
        int index = Array.IndexOf(sections, _section);
        SelectSection(sections[(index + offset + sections.Length) % sections.Length]);
    }

    private bool HasValue(CatalogRule source)
    {
        if (!_live) return false;
        var rule = Resolve(source);
        if (rule.Plan is Guid plan) return Data.Schemes.Any(s => s.Id == plan);
        if (rule.Alias is { } id) return Data.Get(id).Current != null;
        return rule.Scopes.Any(scope => Draft.Catalog.Get(rule.Id, scope).Status == RuleStatus.Matched);
    }

    private string StateFor(CatalogRule source, string scope)
    {
        var rule = Resolve(source);
        if (scope == "Default") return "仅模板";
        if (rule.Alias is { } alias)
        {
            var current = Data.Get(alias).Current;
            if (rule.Plan is Guid plan)
                return !Data.Schemes.Any(p => p.Id == plan) ? "未安装" : current?.Scheme == plan ? "活动" : "可用";
            if (alias == "SHELL-01" && current != null) return current.Number == 1 ? "显示" : "隐藏";
            return Data.Describe(WindowsPreferences.Rule(alias), current);
        }
        return Draft.Catalog.Get(rule.Id, scope).Label;
    }

    private string GoalLabel(CatalogRule source)
    {
        var rule = Resolve(source);
        if (rule.Alias is { } alias)
        {
            var value = Draft.Target(alias);
            if (value == null || rule.Plan != null && rule.Plan != value.Scheme) return "保持";
            return Data.Describe(WindowsPreferences.Rule(alias), value);
        }
        var targets = rule.Scopes.Select(s => Draft.Catalog.Target(rule.Id, s)).OfType<string>().ToArray();
        return targets.Length switch { 0 => rule.Intro ? "简介" : rule.Restricted ? "只读" : rule.TopicOnly ? "核对" : "保持",
            1 => targets[0], _ => $"{targets.Length} 个范围" };
    }

    private void RenderCatalog()
    {
        bool dism = _provider == 1;
        var hint = Text(_section.About, "Quiet", 12);
        hint.TextWrapping = TextWrapping.Wrap;
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        var filter = ActionButton(_onlyValues ? "显示全部" : "只看有值", () =>
        {
            _onlyValues = !_onlyValues;
            _expanded = null;
            Render();
        });
        filter.Margin = new Thickness(12, 0, 0, 0);
        filter.Height = 25;
        filter.IsEnabled = _live;
        filter.ToolTip = "只显示本组中有明确配置匹配结果或已读取关联值的项目";
        filter.FontSize = 12;
        SelectButton(filter, _onlyValues);
        DockPanel.SetDock(filter, Dock.Right);
        bar.Children.Add(filter);
        bar.Children.Add(hint);
        FixedHeader.Children.Add(bar);
        var header = Text("  规则名称", "Quiet", 12);
        if (dism)
            Row(true, (header, 2.5), (Text("当前用户", "Quiet", 12), .91), (Text("新用户", "Quiet", 12), .75),
                (Text("系统", "Quiet", 12), .96), (Text("目标", "Quiet", 12), -94));
        else
            Row(true, (header, 2.5), (Text("依据", "Quiet", 12), 1), (Text("当前状态", "Quiet", 12), 1),
                (Text("目标", "Quiet", 12), -94));
        var visible = _section.Rules.Where(r => !_onlyValues || HasValue(r)).ToArray();
        if (visible.Length == 0) Rows.Children.Add(Text("本组没有已核对的配置值，可选择「显示全部」查看原因。", "Quiet"));
        foreach (var source in visible)
        {
            var rule = Resolve(source);
            bool expanded = _expanded == source.Id;
            var title = ActionButton("", () => ExpandRule(source));
            title.Padding = new Thickness(5, 0, 5, 0);
            title.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            title.Margin = new Thickness(0, 2, 8, 2);
            title.Height = double.NaN;
            title.MinHeight = 30;
            title.Background = title.BorderBrush = Brushes.Transparent;
            var name = Text((expanded ? "⌄   " : "›   ") + source.Title, expanded ? "Accent" : "Ink", 14);
            name.TextWrapping = TextWrapping.Wrap;
            var labels = new StackPanel();
            labels.Children.Add(name);
            if (source.Note != null && !expanded && !dism)
            {
                var sub = Text(source.Note, rule.Restricted ? "Thermal" : "Quiet", 12);
                sub.Margin = new Thickness(16, 4, 8, 3);
                sub.TextWrapping = TextWrapping.Wrap;
                sub.LineHeight = 17;
                labels.Children.Add(sub);
                labels.Margin = new Thickness(0, 6, 0, 3);
            }
            title.Content = labels;
            title.ToolTip = source.Note ?? _section.About;
            AutomationProperties.SetName(title, source.Title);
            string goal = GoalLabel(source);
            var pick = ActionButton("", () => ExpandRule(source));
            bool pending = goal is not ("保持" or "核对" or "只读" or "简介");
            pick.Content = Text(goal + "  ⌄", pending ? "Accent" : "Quiet");
            SelectButton(pick, pending);
            pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            pick.ToolTip = "展开查看适用条件、影响和预览选项";
            AutomationProperties.SetName(pick, source.Title + " 目标");
            TextBlock State(string scope)
            {
                if (!rule.Scopes.Contains(scope)) return Text("—", "Quiet");
                var state = StateFor(source, scope);
                return Text(state, state switch
                {
                    "待核对" or "条件不符" => "Thermal",
                    "未配置" or "仅模板" or "仅说明" or "未接入" or "离线" or "未安装" => "Quiet", _ => "Cyan"
                }, 13);
            }
            if (dism)
                Row(false, (title, 2.5), (State("Current"), .91), (State("Default"), .75), (State("System"), .96), (pick, -94));
            else
            {
                string basis = source.Alias != null ? "关联设置" : source.Topic == "" ? "截图条目" :
                    rule.Restricted ? "保护项目" : rule.TaskGroup ? "计划任务" : rule.TopicOnly || rule.Intro ? "公开主题" :
                    rule.PlanOnly ? "离线草案" : rule.Scopes[0] == "System" ? "系统配置" : "用户配置";
                Row(false, (title, 2.5), (Text(basis, "Quiet", 12), 1), (State(rule.Scopes[0]), 1), (pick, -94));
            }
            if (expanded) Rows.Children.Add(RuleDetails(source, rule));
        }
    }

    private void ExpandRule(CatalogRule source)
    {
        _expanded = _expanded == source.Id ? null : source.Id;
        Render();
    }

    private FrameworkElement RuleDetails(CatalogRule source, CatalogRule rule)
    {
        var panel = new StackPanel();
        var box = new Border { Child = panel, CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 8, 12, 10),
            Margin = new Thickness(0, 0, 0, 6) };
        box.SetResourceReference(BackgroundProperty, "InputSurface");
        var sourceText = _section.Provider + "   /   " + source.Id;
        if (source.Alias != null) sourceText += "   ·   关联 " + source.Alias;
        var context = Text(sourceText, "Blue", 12);
        panel.Children.Add(context);
        void Info(string message, string role = "Quiet")
        {
            var text = Text(message, role, 12);
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(0, 4, 0, 0);
            text.LineHeight = 19;
            panel.Children.Add(text);
        }
        if (source.Note != null || rule.Note != null) Info(source.Note ?? rule.Note!, "Ink");
        if (rule.Intro) Info(_section.About);
        else if (rule.Restricted) Info("此项仅供核对，不提供更改目标。", "Thermal");
        else if (rule.Alias is { } id)
        {
            var native = WindowsPreferences.Rule(id);
            Info(native.Impact);
            var link = ActionButton("打开常用设置  ›", () => Locate(native));
            link.Margin = new Thickness(0, 6, 0, 0);
            link.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(link);
        }
        else
        {
            if (rule.TaskGroup)
            {
                Info("按任务的启用标志汇总。只要有成员不可读，整组就标为待核对。");
                Info("任务    " + string.Join("、", rule.TaskNames));
            }
            else if (rule.TopicOnly) Info("当前只收录优化主题。加入核对会保存关注项，不代表已读取设置或支持执行。");
            else if (rule.PlanOnly) Info("仅记录离线目标，没有可靠的本机读数，不能作为恢复原值。", "Thermal");
            else
            {
                Info("读数仅表示配置条件匹配，不保证当前系统实际生效。未配置不等于关闭。");
                if (rule.Fields.Length > 0) Info("核对字段    " + string.Join("、", rule.Fields.Take(4)));
            }
            foreach (var scope in rule.Scopes)
            {
                var state = Draft.Catalog.Get(rule.Id, scope);
                if (state.Status == RuleStatus.Inapplicable)
                {
                    Info("当前系统或组件不满足规则条件，跳过目标编辑。", "Thermal");
                    continue;
                }
                if (scope == "Default") Info("新用户仅作模板草案，不读取或改写默认配置。");
                var line = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
                var label = Text(rule.TopicOnly ? "核对清单" : WindowsCatalog.ScopeName(scope), "Quiet");
                label.Width = 76;
                line.Children.Add(label);
                var target = Draft.Catalog.Target(rule.Id, scope);
                bool conflict = Draft.Catalog.Items.Any(t => t.Id == rule.Id && t.Scope == scope && Draft.Catalog.Conflict(t));
                if (conflict) Info("来源已变化，请清除原目标再核对。", "Thermal");
                foreach (var option in new string?[] { null }.Concat(rule.Options(scope)))
                {
                    var choice = ActionButton(option ?? (rule.TopicOnly ? "移除" : "保持"), () =>
                    {
                        Draft.Catalog.Select(rule.Id, scope, option);
                        Render();
                    });
                    choice.Margin = new Thickness(0, 0, 6, 3);
                    choice.IsEnabled = option == null || (!conflict && state.Value != option);
                    SelectButton(choice, target == option);
                    line.Children.Add(choice);
                }
                panel.Children.Add(line);
            }
        }
        box.Loaded += (_, _) => { if (box.IsVisible) RevealDetails(); };
        return box;
    }

    internal void RevealDetails()
    {
        if (_view != Catalog || _expanded == null) return;
        var box = Rows.Children.OfType<Border>().FirstOrDefault(b => b.Child is StackPanel);
        if (box == null) return;
        PageScroll.UpdateLayout();
        var y = box.TranslatePoint(new Point(), PageScroll).Y;
        if (y < 40 || y + box.ActualHeight > PageScroll.ViewportHeight)
            PageScroll.ScrollToVerticalOffset(Math.Max(0, PageScroll.VerticalOffset + y - 68));
    }
}
