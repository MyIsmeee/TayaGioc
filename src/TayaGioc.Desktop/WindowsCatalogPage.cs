using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private string? _expanded;
    private bool _onlyValues;

    private bool HasValue(CatalogRule rule) => _live &&
        rule.Scopes.Any(scope => Draft.Catalog.Get(rule.Id, scope).Status == RuleStatus.Matched);

    private string StateFor(CatalogRule rule, string scope)
    {
        var state = Draft.Catalog.Get(rule.Id, scope);
        if (state.Status == RuleStatus.Template) return rule.Restricted ? "仅说明" : "仅模板";
        return state.Label;
    }

    private static bool Pending(string goal) => goal is not ("保持" or "核对" or "只读");

    private string GoalLabel(CatalogRule rule)
    {
        var targets = rule.Scopes.Where(s => Draft.Catalog.Target(rule.Id, s) != null).ToArray();
        return targets.Length switch
        {
            0 => rule.Restricted ? "只读" : rule.TopicOnly || rule.TaskGroup ? "核对" : "保持",
            1 => (rule.Scopes.Length == 1 ? "" : WindowsCatalog.ScopeName(targets[0]) + " · ") +
                Draft.Catalog.Target(rule.Id, targets[0]), _ => $"{targets.Length} 个范围"
        };
    }

    private void RenderCatalog()
    {
        var visible = _page.Rules.Where(r => !_onlyValues || HasValue(r)).ToArray();
        var bar = new DockPanel();
        var filter = ActionButton(_onlyValues ? "显示全部" : "只看有值", () =>
        {
            _onlyValues = !_onlyValues;
            _expanded = null;
            Render();
            PageScroll.ScrollToTop();
        });
        filter.Margin = new Thickness(6, 0, 12, 0);
        filter.Height = 25;
        filter.ToolTip = "仅显示本组有明确配置或任务状态的项目";
        filter.FontSize = 12;
        SelectButton(filter, _onlyValues);
        filter.Visibility = _live ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.SetDock(filter, Dock.Right);
        bar.Children.Add(filter);
        string label = _onlyValues ? $"  有值 {visible.Length} / {_page.Count}" : "  设置名称";
        bar.Children.Add(Text(label, "Quiet", 12));
        Row(true, (bar, 2.5), (Text("当前用户", "Quiet", 12), .91), (Text("新用户", "Quiet", 12), .75),
            (Text("系统", "Quiet", 12), .96), (Text("目标", "Quiet", 12), -108));
        if (visible.Length == 0) Rows.Children.Add(Text("本组没有已核对的配置值，可选择「显示全部」查看原因。", "Quiet"));
        foreach (var rule in visible)
        {
            bool expanded = _expanded == rule.Id;
            var title = ActionButton("", () => ExpandRule(rule));
            title.Padding = new Thickness(5, 0, 5, 0);
            title.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            title.Margin = new Thickness(0, 2, 8, 2);
            title.Height = double.NaN;
            title.MinHeight = 30;
            title.Background = title.BorderBrush = Brushes.Transparent;
            var name = Text((expanded ? "⌄   " : "›   ") + rule.Title, expanded ? "Accent" : "Ink", 14);
            name.TextWrapping = TextWrapping.Wrap;
            title.Content = name;
            title.ToolTip = rule.Note ?? rule.Title;
            AutomationProperties.SetName(title, rule.Title);
            string goal = GoalLabel(rule);
            var pick = ActionButton("", () => ExpandRule(rule));
            bool pending = Pending(goal);
            var goalText = Text(goal + "  ⌄", pending ? "Accent" : "Quiet", 12);
            if (pending && rule.Scopes.Length > 1) goalText.Text = goalText.Text.Replace(" · ", "\n");
            goalText.TextWrapping = TextWrapping.Wrap;
            pick.Content = goalText;
            pick.Height = double.NaN;
            pick.MinHeight = 29;
            pick.VerticalAlignment = VerticalAlignment.Center;
            SelectButton(pick, pending);
            pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            pick.ToolTip = "展开查看适用条件、影响和预览选项";
            AutomationProperties.SetName(pick, rule.Title + " 目标");
            TextBlock State(string scope)
            {
                if (!rule.Scopes.Contains(scope)) return Text("—", "Quiet");
                var state = StateFor(rule, scope);
                return Text(state, state switch
                {
                    "待核对" or "条件不符" or "混合状态" => "Thermal",
                    "未配置" or "仅模板" or "仅说明" or "未接入" or "离线" or "未安装" => "Quiet", _ => "Cyan"
                }, 13);
            }
            Row(false, (title, 2.5), (State("Current"), .91), (State("Default"), .75), (State("System"), .96), (pick, -108));
            if (expanded) Rows.Children.Add(RuleDetails(rule));
        }
    }

    private void ExpandRule(CatalogRule rule)
    {
        _expanded = _expanded == rule.Id ? null : rule.Id;
        Render();
    }

    private FrameworkElement RuleDetails(CatalogRule rule)
    {
        var panel = new StackPanel();
        var box = new Border { Child = panel, CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 8, 12, 10),
            Margin = new Thickness(0, 0, 0, 6) };
        box.SetResourceReference(BackgroundProperty, "InputSurface");
        var kind = rule.Restricted ? "只读说明" : rule.TaskGroup ? "计划任务" :
            rule.TopicOnly ? "核对清单" : rule.PlanOnly || rule.Unverified ? "离线草案" : "配置核对";
        panel.Children.Add(Text($"{rule.Id}    ·    {kind}", "Blue", 12));
        void Info(string message, string role = "Quiet")
        {
            var text = Text(message, role, 12);
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(0, 4, 0, 0);
            text.LineHeight = 19;
            panel.Children.Add(text);
        }
        if (rule.Note != null) Info(rule.Note, "Ink");
        if (rule.Restricted) Info("此项仅供核对，不提供更改目标。", "Thermal");
        else
        {
            if (rule.TaskGroup)
            {
                Info("按任务的启用标志汇总。只要有成员不可读，整组就标为待核对。");
                Info("任务    " + string.Join("、", rule.TaskNames));
            }
            else if (rule.TopicOnly) Info("当前只收录优化主题。加入核对会保存关注项，不代表已读取设置或支持执行。");
            else if (rule.Unverified) Info("待核对字段    " + string.Join("、", rule.Fields), "Thermal");
            else if (rule.PlanOnly) Info("仅记录离线目标，没有可靠的本机读数，不能作为恢复原值。", "Thermal");
            else
            {
                Info("读数仅表示配置条件匹配，不保证当前系统实际生效。未配置不等于关闭。");
                if (rule.Fields.Length > 0) Info("核对字段    " + string.Join("、", rule.Fields.Take(4)));
            }
            if (rule.Scopes.All(scope => Draft.Catalog.Get(rule.Id, scope).Status == RuleStatus.Inapplicable))
                Info("当前系统或组件不满足条件，所有范围均不可选。", "Thermal");
            else foreach (var scope in rule.Scopes)
            {
                var state = Draft.Catalog.Get(rule.Id, scope);
                if (state.Status == RuleStatus.Inapplicable)
                {
                    Info(WindowsCatalog.ScopeName(scope) + " · 条件不符，不能选择目标。", "Thermal");
                    continue;
                }
                if (state.Status == RuleStatus.Mixed)
                    Info("各成员的配置不一致。只能预览整组目标，无法据此恢复每个成员的原值。", "Thermal");
                if (scope == "Default") Info("新用户仅作模板草案，不读取或改写默认配置。");
                var line = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
                var label = Text(rule.TopicOnly || rule.TaskGroup ? "核对清单" : WindowsCatalog.ScopeName(scope), "Quiet");
                label.Width = 76;
                line.Children.Add(label);
                var target = Draft.Catalog.Target(rule.Id, scope);
                bool conflict = Draft.Catalog.Items.Any(t => t.Id == rule.Id && t.Scope == scope && Draft.Catalog.Conflict(t));
                if (conflict) Info("原值已变化，请清除原目标再核对。", "Thermal");
                foreach (var option in new string?[] { null }.Concat(rule.Options(scope, Data.Build)))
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
        if (_view != View.Browse || _expanded == null) return;
        var box = Rows.Children.OfType<Border>().FirstOrDefault(b => b.Child is StackPanel);
        if (box == null) return;
        PageScroll.UpdateLayout();
        var y = box.TranslatePoint(new Point(), PageScroll).Y;
        if (y < 40 || y + box.ActualHeight > PageScroll.ViewportHeight)
            PageScroll.ScrollToVerticalOffset(Math.Max(0, PageScroll.VerticalOffset + y - 68));
    }
}
