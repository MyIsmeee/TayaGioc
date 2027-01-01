using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage : UserControl
{
    private enum View { Browse, Preview, Restore, Fields, Search, Services }
    private SettingsPage _page = WindowsMenu.Pages[0];
    private View _view;
    private readonly bool _live;
    private PreferenceDraft? _draft;
    private PreferenceDraft Draft => _draft ?? throw new InvalidOperationException();
    private PreferenceSnapshot Data => Draft.Snapshot;
    private PreferenceBackup? _archive;
    private string _selected = "";
    private bool _invalid;
    private readonly Dictionary<string, Button> _titles = [];
    internal Task Ready { get; }

    internal WindowsPage(bool live)
    {
        InitializeComponent();
        _live = live;
        BuildNavigation();
        ProfileName.MaxLength = WindowsProfile.NameLimit;
        ProfileName.TextChanged += (_, _) => { if (_draft != null) UpdateSummary(); };
        Refresh.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        if (live) Ready = ReadAsync();
        else
        {
            _draft = new(PreferenceSample.Create());
            Render();
            Ready = Task.CompletedTask;
        }
    }

    private static Button ActionButton(string caption, Action action)
    {
        var button = new Button { Content = caption };
        button.Click += (_, _) => action();
        return button;
    }

    private static void SelectButton(Button button, bool selected)
    {
        button.SetResourceReference(BackgroundProperty, selected ? "Selected" : "Control");
        button.SetResourceReference(ForegroundProperty, selected ? "Accent" : "Ink");
        button.SetResourceReference(BorderBrushProperty, selected ? "AccentLine" : "ControlLine");
    }

    private static TextBlock Text(string text, string role = "Ink", double size = 13)
    {
        var label = new TextBlock { Text = text, FontSize = size, ToolTip = text };
        label.SetResourceReference(TextBlock.ForegroundProperty, role);
        return label;
    }

    private static Border TableRow(bool header, params (FrameworkElement Item, double Width)[] cells)
    {
        var grid = new Grid { MinHeight = header ? 26 : 42, Tag = header };
        foreach (var (item, width) in cells)
        {
            Grid.SetColumn(item, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new() { Width = width > 0 ? new(width, GridUnitType.Star) : new(-width) });
            grid.Children.Add(item);
        }
        var line = new Border { Child = grid, BorderThickness = new Thickness(0, header ? 0 : 1, 0, 0) };
        line.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        return line;
    }

    private void Row(bool header, params (FrameworkElement Item, double Width)[] cells)
    {
        var line = TableRow(header, cells);
        if (header && _view != View.Browse)
        {
            // Match the list insets and the reserved vertical scrollbar.
            line.Margin = new Thickness(13, 0, 25, 2);
            FixedHeader.Children.Add(line);
        }
        else if (header && _page.Editor == null)
        {
            line.Margin = new Thickness(18, 0, 0, 2);
            line.SetBinding(WidthProperty, new System.Windows.Data.Binding(nameof(ActualWidth)) { Source = Rows });
            line.HorizontalAlignment = HorizontalAlignment.Left;
            FixedHeader.Children.Add(line);
        }
        else Rows.Children.Add(line);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        foreach (var item in Rows.Children.OfType<Border>())
            if (item.Child is Grid { Tag: false } grid) grid.MinHeight = constraint.Width < 760 ? 33 : 42;
        return base.MeasureOverride(constraint);
    }

    private void SelectView(View view, SettingsPage? page = null, string? id = null,
        (View Origin, double Offset)? returnTo = null)
    {
        if (_invalid || _draft == null || _pending != null || _ended) return;
        _returnTo = returnTo;
        _bookmark = null;
        _listOffset = 0;
        ClearSearch();
        AreaPicker.Visibility = Visibility.Collapsed;
        _view = view;
        _page = page ?? _page;
        _expanded = _page.Editor == null ? id : null;
        _selected = id ?? "";
        Render();
        PageScroll.ScrollToTop();
    }

    private void Render()
    {
        _listOffset ??= _view == View.Search ? 0 : ReviewScroll?.VerticalOffset ?? 0;
        Rows.Children.Clear();
        _rowFactories = null;
        Reset.Visibility = Visibility.Visible;
        ReviewInfo.Visibility = Visibility.Collapsed;
        ComparisonFilters.Visibility = Visibility.Collapsed;
        ComparisonFilters.Children.Clear();
        UpdateRecoveryMode();
        FixedHeader.Children.Clear();
        _titles.Clear();
        ListPanel.Visibility = _draft == null ? Visibility.Collapsed : Visibility.Visible;
        Details.Visibility = Visibility.Collapsed;
        ProfileBar.Visibility = _view == View.Preview ? Visibility.Visible : Visibility.Collapsed;
        AdoptProfile.Visibility = MergeProfile.Visibility = Visibility.Collapsed;
        ReviewTitle.TextWrapping = TextWrapping.Wrap;
        ReviewTitle.TextTrimming = TextTrimming.None;
        ReviewTitle.ToolTip = null;
        Difference.Visibility = ShowAll.Visibility = Visibility.Collapsed;
        ReviewHeader.Visibility = _view == View.Browse ? Visibility.Collapsed : Visibility.Visible;
        if (_draft != null)
        {
            if (_view == View.Search) RenderMatches();
            else if (_view == View.Services) RenderServices();
            else if (_view == View.Fields) RenderFieldReview();
            else if (_view == View.Restore) RenderRecovery();
            else if (_view == View.Preview && _comparison != null) RenderComparison(_comparison);
            else if (_view == View.Preview) RenderPreview();
            else if (_page.Editor == PreferenceGroup.Power) RenderPower();
            else if (_page.Editor != null) RenderRules();
            else RenderCatalog();
            if (_titles.Count != 0)
                ShowDetails(_titles.ContainsKey(_selected) ? _selected : _titles.Keys.First());
        }
        BindReviewList();
        BackToReview.Visibility = _view == View.Browse && _returnTo != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        Save.IsEnabled = _draft != null && !_invalid && !_stale && !Draft.HasConflict;
        Open.IsEnabled = _draft != null && !_invalid;
        Refresh.IsEnabled = !_invalid;
        FilterPanel.IsEnabled = BackToReview.IsEnabled = Groups.IsEnabled = _draft != null && !_invalid;
        CompactNav.IsEnabled = AreaPicker.IsEnabled = Groups.IsEnabled;
        Sidebar.IsEnabled = SearchBar.IsEnabled = Groups.IsEnabled && _pending == null && !_ended;
        if (_draft == null)
        {
            Summary.Text = "Windows 偏好";
            Origin.Text = "尚无本次会话的设置读数。";
            return;
        }
        bool modified = ProfileModified;
        bool validName = !string.IsNullOrWhiteSpace(ProfileName.Text);
        SaveProfileAs.IsEnabled = SaveProfile.IsEnabled = Save.IsEnabled && validName;
        CopyProfile.IsEnabled = SaveProfile.IsEnabled;
        ProfileName.ToolTip = $"{ProfileName.Text}    ·    {(_profilePath ?? "仅本次会话")}";
        if (_savedNotice && (Draft.Dirty || Draft.HasConflict || _invalid) ||
            _profileNotice && (modified || Draft.HasConflict || _invalid)) Notice("");
        string? warning = Draft.DependencyConflict;
        if (warning == null && Draft.HasConflict) warning = "原值或计划已变化，请在「我的调整」移除冲突项再保存。";
        if (_view == View.Restore && _archive?.DependencyConflict is { } conflict)
            warning = "备份中的目标存在冲突 · " + conflict;
        PlanWarning.Text = warning ?? "";
        PlanWarning.Visibility = warning == null ? Visibility.Collapsed : Visibility.Visible;
        string stamp = _live ? $"  ·  {Data.Captured:HH:mm:ss}" : "";
        string note = Data.Context switch
        {
            PreferenceContext.Background => "后台读数，未核对交互桌面",
            PreferenceContext.Remote => "远程会话，显示效果可能不同",
            PreferenceContext.Sample => "仅演练，不读取本机",
            _ => "当前用户与本机电源计划"
        };
        Origin.Text = $"{Data.ContextLabel}  ·  Build {Data.Build}{stamp}  ·  {note}  ·  仅预览，不写入系统";
        SectionName.Text = _view switch
        {
            View.Search => "查找设置", View.Preview => "我的调整", View.Restore or View.Fields => "恢复核对",
            View.Services => "服务一览",
            _ => _page.Path
        };
        Summary.Text = _stale ? "上次读数 · 请重读后再保存" : _invalid ? "请修正鼠标参数或点「保持」" :
            $"已选  {Draft.Count} 项" + (Draft.HasConflict ? "    ·    存在冲突" : modified ? "    ·    未保存" : "");
        Summary.SetResourceReference(TextBlock.ForegroundProperty, Draft.HasConflict || _invalid || _stale ? "Thermal" : "Ink");
        UpdateNavigation();
        RefreshFilters();
    }

    private Button ItemTitle(PreferenceRule rule)
    {
        var button = ActionButton(rule.Name, () => ShowDetails(rule.Id));
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Padding = new Thickness(7, 0, 5, 0);
        button.Margin = new Thickness(0, 0, 8, 0);
        button.ToolTip = rule.Impact + "\n点击查看来源、影响和恢复方式";
        _titles.Add(rule.Id, button);
        return button;
    }

    private static string Stored(PreferenceReading reading) => reading.Stored.Length == 0 ? "" :
        string.Join("    ", reading.Stored.Select(f => $"{f.Name}  {f.Describe()}"));

    private void ShowDetails(string id)
    {
        _selected = id;
        foreach (var (key, button) in _titles)
        {
            bool active = key == id;
            button.SetResourceReference(BackgroundProperty, active ? "Selected" : "Surface");
            button.SetResourceReference(BorderBrushProperty, active ? "AccentLine" : "Surface");
            button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Ink");
        }
        var rule = WindowsPreferences.Rule(id);
        var reading = Data.Get(id);
        Details.Visibility = Visibility.Visible;
        Title.Text = $"{rule.Name}    ·    {rule.Scope}";
        Code.Text = id + "    " + rule.Source;
        Impact.Text = rule.Impact + "  " + rule.Activation;
        string evidence = Stored(reading);
        if (evidence.Length != 0) evidence = "用户配置    " + evidence;
        if (reading.Current?.Scheme is Guid guid) evidence = "活动计划 GUID    " + guid;
        if (id == "UI-01") evidence = "仅记录会话动画偏好，不推算注册表位图。";
        if (rule.Group == PreferenceGroup.Input)
        {
            static string State(bool? value) => value switch { true => "开", false => "关", _ => "未知" };
            evidence += $"\n辅助功能    鼠标键 {State(Data.MouseKeys)}    ·    筛选键 {State(Data.FilterKeys)}";
        }
        if (rule.Kind == PreferenceKind.Level)
            evidence += $"\n目标范围    {rule.Min} 至 {rule.Max}，可用方向键逐档调整。";
        if (reading.Reason != null) evidence = reading.Reason + "\n" + evidence;
        if (_returnTo?.Origin == View.Restore && _archive != null)
        {
            var before = _archive.Original.Get(id);
            if (_archive.Targets.SingleOrDefault(t => t.Id == id)?.Target.Scheme is Guid targetGuid)
                evidence += "\n备份目标 GUID    " + targetGuid;
            evidence += "\n备份记录    " + (before.Reason ?? (before.Current?.Scheme?.ToString() ??
                (before.Stored.Length == 0 ? _archive.Original.Describe(rule, before.Current) : Stored(before))));
        }
        Evidence.Text = evidence;
        Recovery.Text = "恢复设计    " + rule.Recovery;
        InspectNative.Visibility = HasFields(id) && !_invalid ? Visibility.Visible : Visibility.Collapsed;
        InspectNative.Content = _fields.Reference != null ? "对照字段" : "查看字段";
    }

    private void RenderRules()
    {
        var rules = _page.Preferences;
        var differences = rules.Where(r => Data.Get(r.Id).ProfileDiffers()).Select(rule =>
        {
            var item = Data.Get(rule.Id);
            return $"* {rule.Name}    会话 {Data.Describe(rule, item.Current)}    ·    用户配置 {Data.Describe(rule, item.ProfileValue())}    ·    两者不同，需在使用中的桌面复核。";
        }).ToArray();
        Difference.Text = string.Join("\n", differences);
        Difference.Visibility = differences.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Row(true, (Text("  设置 · 点击查看影响", "Quiet", 12), 1.8), (Text("会话当前值", "Quiet", 12), 1),
            (Text("目标值", "Quiet", 12), 1), (Text("编辑候选", "Quiet", 12), -223));
        foreach (var rule in rules)
        {
            var current = Data.Get(rule.Id);
            var observed = Text(Data.Describe(rule, current.Current), current.Current == null || current.ProfileDiffers() ? "Thermal" : "Cyan");
            if (current.Reason != null) observed.ToolTip = current.Reason;
            var target = Text("");
            void UpdateTarget()
            {
                var value = Draft.Target(rule.Id);
                bool invalid = _invalid && rule.Kind == PreferenceKind.Mouse;
                target.Text = invalid ? "无效" : value == null ? "保持" : Data.Describe(rule, value);
                target.ToolTip = target.Text;
                target.SetResourceReference(TextBlock.ForegroundProperty, invalid ? "Thermal" : value == null ? "Quiet" : "Accent");
            }
            UpdateTarget();
            FrameworkElement editor;
            if (Draft.Conflict(rule.Id))
            {
                editor = ActionButton("原值变化 · 清除冲突", () => { Draft.Set(rule.Id, null); Render(); });
                editor.SetResourceReference(ForegroundProperty, "Thermal");
            }
            else if (current.Current == null) editor = Text("读数不可用，已锁定", "Thermal");
            else editor = Editor(rule, current.Current, UpdateTarget);
            Row(false, (ItemTitle(rule), 1.8), (observed, 1), (target, 1), (editor, -223));
        }
    }

    private FrameworkElement Editor(PreferenceRule rule, PreferenceValue current, Action updateTarget)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var value = Draft.Target(rule.Id) ?? current;
        void Set(PreferenceValue v)
        {
            Draft.Set(rule.Id, v);
            ShowDetails(rule.Id);
            updateTarget();
            UpdateSummary();
        }
        var reset = ActionButton("保持", () =>
        {
            if (_invalid && rule.Kind != PreferenceKind.Mouse) return;
            Draft.Set(rule.Id, null);
            _invalid = false;
            _selected = rule.Id;
            Render();
        });
        reset.ToolTip = "移除此项目标，保留系统原值";
        reset.Margin = new Thickness(0, 0, 5, 0);
        AutomationProperties.SetName(reset, rule.Name + " 保持");
        row.Children.Add(reset);
        if (rule.Kind == PreferenceKind.Switch)
        {
            SelectButton(reset, Draft.Target(rule.Id) == null);
            foreach (int n in new[] { 1, 0 })
            {
                var choice = new PreferenceValue(n);
                var button = ActionButton(n == 1 ? "开启" : "关闭", () => { Set(choice); Render(); });
                button.Width = 62;
                button.Margin = new Thickness(0, 0, 5, 0);
                SelectButton(button, choice == Draft.Target(rule.Id));
                button.IsEnabled = current != choice;
                button.ToolTip = current == choice ? "与当前值相同" : "只改变预览目标";
                AutomationProperties.SetName(button, rule.Name + " " + button.Content);
                row.Children.Add(button);
            }
        }
        else if (rule.Kind == PreferenceKind.Level)
        {
            var slider = new Slider
            {
                Minimum = rule.Min, Maximum = rule.Max, Value = value.Number!.Value, Width = 157,
                IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 1,
                IsMoveToPointEnabled = true, ToolTip = $"范围 {rule.Min} 至 {rule.Max}，方向键逐级调整",
                Style = (Style)FindResource("PlaybackSlider")
            };
            AutomationProperties.SetName(slider, rule.Name + " 目标");
            slider.ValueChanged += (_, _) => Set(new((int)slider.Value));
            row.Children.Add(slider);
        }
        else
        {
            string[] labels = ["加速级别 0–2", "阈值一 0–32767", "阈值二 0–32767"];
            var fields = new[] { value.Number, value.Threshold1, value.Threshold2 }.Select((n, i) =>
                new TextBox { Width = i == 0 ? 36 : 57, Text = n!.Value.ToString(CultureInfo.InvariantCulture),
                    ToolTip = labels[i], Margin = new Thickness(0, 0, 4, 0) }).ToArray();
            foreach (var (index, box) in fields.Index())
            {
                AutomationProperties.SetName(box, labels[index]);
                box.TextChanged += (_, _) =>
                {
                    static int Parse(TextBox b) => b.Text.Length <= 5 &&
                        int.TryParse(b.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : -1;
                    var proposed = new PreferenceValue(Parse(fields[0]), Parse(fields[1]), Parse(fields[2]));
                    _invalid = !rule.Accepts(proposed, Data.Schemes);
                    if (_invalid)
                    {
                        updateTarget();
                        ShowDetails(rule.Id);
                        UpdateSummary();
                    }
                    else Set(proposed);
                };
                row.Children.Add(box);
            }
        }
        return row;
    }
}
