using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private string? _expanded;
    private static readonly Dictionary<string, FieldLocator> MachineTopics =
        MachineEvidence.Fields.ToDictionary(f => f.Rule);

    private string MachineLabel(string id) => _live && _supplement?.Machine.GetValueOrDefault(id) is { } value
        ? MachineEvidence.Label(id, value, _supplement.ProductType) : "离线";

    private string DiagnosticUserLabel => _live && _supplement != null
        ? MachineEvidence.Label("B064", _supplement.DiagnosticUser, _supplement.ProductType) : "离线";

    private string NotificationSystemLabel => _supplement?.NotificationSystem switch
    {
        null => "离线", { Value: 1 } => "隐藏", { Value: 0 } => "显示",
        { Value: null, Reason: "键不存在" or "值不存在" } => "未配置", _ => "待核对"
    };

    private string StateFor(CatalogRule rule, string scope)
    {
        var state = Draft.Catalog.Get(rule.Id, scope);
        if (state.Status == RuleStatus.Template) return rule.Restricted ? "仅说明" : "仅模板";
        return state.Label;
    }

    private static bool Pending(string goal) => goal is not ("保持" or "核对" or "只读" or "不适用");

    private static bool ShowsScope(CatalogRule rule, string scope) => rule.Id switch
    {
        "D004" => true, // User goal, template and read-only system evidence.
        "B064" => scope is "Current" or "System",
        _ when MachineTopics.ContainsKey(rule.Id) || IsServiceTopic(rule.Id) => scope == "System",
        _ => rule.Scopes.Contains(scope)
    };

    private string GoalLabel(CatalogRule rule)
    {
        var targets = rule.Scopes.Where(s => Draft.Catalog.Target(rule.Id, s) != null).ToArray();
        return targets.Length switch
        {
            0 when rule.Scopes.All(s => Draft.Catalog.Get(rule.Id, s).Status == RuleStatus.Inapplicable) => "不适用",
            0 => rule.Restricted ? "只读" : rule.TopicOnly || rule.TaskGroup ? "核对" : "保持",
            1 => (rule.Scopes.Length == 1 ? "" : WindowsCatalog.ScopeName(targets[0]) + " · ") +
                Draft.Catalog.Target(rule.Id, targets[0]), _ => $"{targets.Length} 个范围"
        };
    }

    private void RenderCatalog()
    {
        var scopes = new[] { "Current", "Default", "System" }
            .Where(scope => _page.Rules.Any(r => ShowsScope(r, scope))).ToArray();
        var editors = _page.Rules.Select(rule => (Rule: rule, Choices: QuickChoices(rule))).ToArray();
        bool inline = editors.Any(editor => editor.Choices.Length != 0);
        bool hasMachineTopics = _page.Rules.Any(r => MachineTopics.ContainsKey(r.Id));
        void Line(bool header, FrameworkElement title, Func<string, TextBlock> state, FrameworkElement target)
        {
            List<(FrameworkElement, double)> cells = [(title, hasMachineTopics ? 2.25 : 2.5)];
            foreach (var scope in scopes) cells.Add((state(scope), hasMachineTopics && scope == "System" ? 1.25 : 1));
            cells.Add((target, inline ? -196 : -112));
            Row(header, cells.ToArray());
        }
        Line(true, Text("  设置名称", "Quiet", 12), scope => Text(WindowsCatalog.ScopeName(scope), "Quiet", 12),
            Text(inline ? "预览目标" : "目标", "Quiet", 12));
        foreach (var (rule, choices) in editors)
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
            TextBlock State(string scope)
            {
                if (rule.Id == "D004" && scope == "System")
                {
                    var policy = Text(NotificationSystemLabel, _supplement?.NotificationSystem.Value == null ? "Quiet" : "Blue");
                    policy.ToolTip = "系统字段 · DisableNotificationCenter\n" +
                        (_supplement?.NotificationSystem.Label ?? "离线") + "    ·    仅作核对，不推断策略优先级";
                    return policy;
                }
                if (IsServiceTopic(rule.Id))
                {
                    if (scope != "System") return Text("—", "Quiet");
                    var summary = Text(ServiceTopicLabel(rule.Id), _live ? "Blue" : "Quiet");
                    summary.TextWrapping = TextWrapping.Wrap;
                    summary.ToolTip = rule.Id == "B062" ? "DiagTrack · 启动类型和服务控制管理器报告的状态" : "查看已收录服务的启动与运行状态";
                    return summary;
                }
                if (MachineTopics.TryGetValue(rule.Id, out var field))
                {
                    bool user = rule.Id == "B064" && scope == "Current";
                    if (user) field = FieldInventory.AdditionalPolicies.Single(f => f.Rule == rule.Id);
                    else if (scope != field.Scope) return Text("—", "Quiet");
                    var value = user ? _supplement?.DiagnosticUser : _supplement?.Machine.GetValueOrDefault(rule.Id);
                    var machine = Text(user ? DiagnosticUserLabel : MachineLabel(rule.Id), value?.Value == null ? "Quiet" : "Blue");
                    machine.TextWrapping = TextWrapping.Wrap;
                    machine.ToolTip = field.Name;
                    machine.ToolTipOpening += (_, _) =>
                    {
                        var details = CatalogDetails.Inspect(rule, "Current", Draft, _observations);
                        machine.ToolTip = new TextBlock
                        {
                            Text = $"{field.Label}\n{value?.Label ?? "离线"}    ·    仅核对保存的配置\n" +
                                $"{details.Guidance}\n{details.Activation.Summary}",
                            MaxWidth = 510, TextWrapping = TextWrapping.Wrap
                        };
                    };
                    return machine;
                }
                if (!rule.Scopes.Contains(scope)) return Text("—", "Quiet");
                var state = StateFor(rule, scope);
                var cell = Text(state, state switch
                {
                    "待核对" or "条件不符" or "混合状态" => "Thermal",
                    "未配置" or "仅模板" or "仅说明" or "未接入" or "离线" or "未安装" => "Quiet", _ => "Cyan"
                }, 13);
                cell.TextWrapping = TextWrapping.Wrap;
                cell.ToolTipOpening += (_, _) => cell.ToolTip = new TextBlock
                {
                    Text = CatalogDetails.Inspect(rule, scope, Draft, _observations).Tooltip,
                    MaxWidth = 510, TextWrapping = TextWrapping.Wrap
                };
                cell.ToolTip = state;
                return cell;
            }
            Line(false, title, State, choices.Length == 0 || expanded ? GoalButton(rule) : QuickEditor(rule, choices));
            if (expanded) Rows.Children.Add(RuleDetails(rule));
        }
    }

    private Button GoalButton(CatalogRule rule)
    {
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
        return pick;
    }

    private string[] EditorOptions(CatalogRule rule, string scope)
    {
        var options = rule.Options(scope, Data.Build);
        return options is ["关闭", "开启"] ? ["开启", "关闭"] : options;
    }

    // Keep multi-scope, uncertain and long choices in the expanded editor.
    private string[] QuickChoices(CatalogRule rule)
    {
        if (rule.Scopes is not [var scope] || rule.Restricted || rule.Unverified || rule.PlanOnly) return [];
        var state = Draft.Catalog.Get(rule.Id, scope);
        if (state.Status is RuleStatus.Inapplicable or RuleStatus.Mixed or RuleStatus.Unknown ||
            Draft.Catalog.Conflict(rule.Id, scope)) return [];
        var options = EditorOptions(rule, scope);
        return options.Length is 1 or 2 && options.All(o => o.Length <= 4) ? options : [];
    }

    private FrameworkElement QuickEditor(CatalogRule rule, string[] choices)
    {
        string scope = rule.Scopes[0];
        var editor = new StackPanel { Orientation = Orientation.Horizontal };
        List<Button> options = [];
        bool checklist = rule.TopicOnly || rule.TaskGroup;
        void RefreshChoices()
        {
            var target = Draft.Catalog.Target(rule.Id, scope);
            foreach (var button in options)
            {
                var option = (string?)button.Tag;
                string caption = checklist ? target == null ? "加入核对" : "移除关注" : option ?? "保持";
                button.Content = caption;
                AutomationProperties.SetName(button, $"{rule.Title} · {WindowsCatalog.ScopeName(scope)} · {caption}");
                SelectButton(button, option == target);
            }
        }
        foreach (var option in checklist ? choices : new string?[] { null }.Concat(choices))
        {
            var button = ActionButton("", () =>
            {
                bool remove = checklist && Draft.Catalog.Target(rule.Id, scope) != null;
                Draft.Catalog.Select(rule.Id, scope, remove ? null : option);
                RefreshChoices();
                UpdateSummary();
            });
            button.Tag = option;
            button.Width = checklist ? 104 : 61;
            button.Padding = new Thickness(2, 0, 2, 0);
            button.Margin = new Thickness(0, 0, 4, 0);
            button.IsEnabled = option == null || option != Draft.Catalog.Get(rule.Id, scope).Value;
            button.ToolTip = button.IsEnabled ? "只调整预览目标，点击设置名查看详情" : "与当前值相同";
            ToolTipService.SetShowOnDisabled(button, true);
            options.Add(button);
            editor.Children.Add(button);
        }
        if (rule.Id == "B141")
        {
            var overview = ActionButton("服务一览", OpenServices);
            overview.Width = 80;
            overview.Margin = new Thickness(0, 0, 4, 0);
            editor.Children.Insert(0, overview);
        }
        RefreshChoices();
        return editor;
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
        var machine = MachineTopics.GetValueOrDefault(rule.Id);
        var service = FieldInventory.Services.SingleOrDefault(s => s.Rule == rule.Id);
        var kind = IsServiceTopic(rule.Id) ? "服务状态 · 仅核对" : rule.Id == "B064" ? "两级策略 · 仅核对" :
            machine != null ? "机器配置 · 仅核对" : rule.Id == "B135" ? "会话查询" : rule.Restricted ? "只读说明" : rule.TaskGroup ? "计划任务" :
            rule.TopicOnly ? "核对清单" : rule.Unverified ? "目标待核实" : rule.PlanOnly ? "离线草案" : "配置核对";
        var heading = new DockPanel();
        if (HasFields(rule.Id))
        {
            var inspect = ActionButton(_fields.Reference != null ? "对照字段" : "查看字段", () => InspectRule(rule.Id));
            inspect.Height = 24;
            inspect.ToolTip = "在逐字段核对中查看本项全部成员";
            DockPanel.SetDock(inspect, Dock.Right);
            heading.Children.Add(inspect);
        }
        if ((rule.Id == "B141" || service != null) && _returnTo?.Origin != View.Services)
        {
            var overview = ActionButton("服务一览", OpenServices);
            overview.Height = 24;
            overview.Margin = new Thickness(0, 0, 5, 0);
            DockPanel.SetDock(overview, Dock.Right);
            heading.Children.Add(overview);
        }
        heading.Children.Add(Text($"{rule.Id}    ·    {kind}", "Blue", 12));
        panel.Children.Add(heading);
        void Info(string message, string role = "Quiet")
        {
            var text = Text(message, role, 12);
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(0, 4, 0, 0);
            text.LineHeight = 19;
            panel.Children.Add(text);
        }
        if (service != null)
        {
            if (_services.FirstOrDefault(s => s.Rule == rule.Id) is { } status)
                foreach (var line in status.Describe()) Info(line, "Blue");
            else Info($"服务    {service.Path}    ·    离线未读取", "Blue");
        }
        if (_live && _supplement != null)
            foreach (var line in _supplement.Describe(rule.Id, Draft.Catalog.Get(rule.Id, rule.Scopes[0]))) Info(line, "Blue");
        else if (machine != null)
            Info($"{(rule.Id == "B064" ? "用户与系统" : "系统")}字段    {machine.Name}    ·    离线未读取", "Blue");
        if (rule.Note != null) Info(rule.Note, "Ink");
        var guidance = CatalogDetails.Inspect(rule, rule.Scopes[0], Draft, _observations).Guidance;
        if (!string.IsNullOrEmpty(guidance)) Info(guidance);
        if (_live && _observations != null)
            foreach (var line in _observations.Describe(rule)) Info(line);
        if (_fields.LiveRows.Length > 0 && rule.SupportsMixed &&
            !rule.Scopes.All(s => Draft.Catalog.Get(rule.Id, s).Status == RuleStatus.Inapplicable))
        {
            var members = _fields.LiveRows.Where(row => row.Id == rule.Id).ToArray();
            if (members.Length > 0)
            {
                var missing = members.Where(row => row.Missing || row.Unavailable).ToArray();
                var summary = missing.Length == 0 ? $"共 {members.Length} 个字段" :
                    $"{members.Length} 个字段中有 {missing.Length} 个缺失或不可读";
                var shown = missing.Length > 0 ? missing : members;
                Info($"{summary}    ·    " + string.Join("    ", shown.Take(2).Select(r => $"{r.Field}  {r.Now}")) +
                    (shown.Length > 2 ? " …" : ""), missing.Length == 0 ? "Quiet" : "Thermal");
            }
        }
        if (rule.Id is "D153" or "D154" && _powerSupport is { } support)
        {
            if (support.Error != null) Info(support.Error, "Thermal");
            else
            {
                Info($"{(_live ? "系统报告" : "模拟能力")}    S4 休眠支持  {(support.SupportsS4 == true ? "是" : "否")}    ·    休眠文件  {(support.FilePresent == true ? "存在" : "未发现")}    ·    GetPwrCapabilities", "Blue");
                if (support.SupportsS4 == false || support.FilePresent == false)
                    Info("本次报告未满足休眠条件。开启目标仅供预览。", "Thermal");
            }
        }
        if (rule.Restricted) Info("此项仅供核对，不提供更改目标。", "Thermal");
        else
        {
            if (rule.TaskGroup)
            {
                Info("按任务的启用标志汇总。只要有成员不可读，整组就标为待核对。");
                if (!_live || _observations == null) Info("任务    " + string.Join("、", rule.TaskNames));
            }
            else if (rule.Id == "B135") Info("核对字段    SPI_GETSTICKYKEYS · SKF_STICKYKEYSON");
            else if (machine != null || IsServiceTopic(rule.Id)) Info("加入核对只保存关注标记，不设定系统目标。");
            else if (rule.TopicOnly) Info("当前只收录优化主题。加入核对会保存关注项，不代表已读取设置或支持执行。");
            else if (rule.Unverified)
            {
                if (!_live || _supplement == null) Info("待核对字段    " + string.Join("、", rule.Fields), "Thermal");
            }
            else if (rule.PlanOnly) Info("当前用户目标仅作预览，不能作为恢复原值。", "Thermal");
            else if (rule.Id != "D004")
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
                bool conflict = Draft.Catalog.Conflict(rule.Id, scope);
                foreach (var original in Draft.Catalog.ChangedOriginals(rule.Id, scope))
                {
                    var now = _fields.LiveRows.FirstOrDefault(r => r.FieldId == original.Id);
                    if (now != null) Info($"{now.Field}    选择时 {FieldReview.Format(original)}    →    本次 {now.Now}", "Thermal");
                }
                if (conflict) Info("原值已变化，请清除原目标再核对。", "Thermal");
                if (rule.TopicOnly || rule.TaskGroup)
                {
                    var toggle = ActionButton(target == null ? "加入核对" : "移除关注", () =>
                    {
                        Draft.Catalog.Select(rule.Id, scope, target == null ? rule.Options(scope, Data.Build).Single() : null);
                        Render();
                    });
                    SelectButton(toggle, target != null);
                    line.Children.Add(toggle);
                    panel.Children.Add(line);
                    continue;
                }
                foreach (var option in new string?[] { null }.Concat(EditorOptions(rule, scope)))
                {
                    var choice = ActionButton(option ?? "保持", () =>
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
        {
            double context = Math.Clamp(PageScroll.ViewportHeight - box.ActualHeight - 6, 36, 68);
            PageScroll.ScrollToVerticalOffset(Math.Max(0, PageScroll.VerticalOffset + y - context));
        }
    }
}
