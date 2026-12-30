using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class CurvePage : UserControl
{
    private readonly CurveDraft _draft;
    private readonly CurveSession _session;
    private readonly List<Editor> _rows = [];
    private sealed record Editor(CurveTarget Target, TextBox Input, TextBlock Delta, int? Current, TextBlock Reference);

    internal CurvePage(CurveDraft draft, Func<Task> query, Action monitor)
    {
        InitializeComponent();
        _draft = draft;
        _session = new CurveSession(draft);
        PlanName.Text = _session.Name;
        PlanName.TextChanged += (_, _) =>
        {
            _session.Name = PlanName.Text;
            RefreshPreview();
        };
        Query.Click += async (_, _) => await query();
        Monitor.Click += (_, _) => monitor();
        All.TextChanged += (_, _) => RefreshPreview();
        All.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Fill.IsEnabled) FillAll(this, e);
        };
    }

    private static TextBlock Label(string text, string role = "Ink", bool right = false)
    {
        var label = new TextBlock { Text = text, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left };
        label.SetResourceReference(TextBlock.ForegroundProperty, role);
        return label;
    }

    private void FitRows(double width)
    {
        var narrow = width < 760;
        for (int i = 0; i < Table.Children.Count; i++)
            ((Border)Table.Children[i]).Height = i == 0 ? (narrow ? 24 : 28) : (narrow ? 31 : 38);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        FitRows(constraint.Width);
        return base.MeasureOverride(constraint);
    }

    private void AddRow(bool header, params FrameworkElement[] items)
    {
        var grid = new Grid();
        double[] weights = [1.12, 1.06, 1.29, 1.02, .96, .9, 1.12, 1.03];
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var column = new ColumnDefinition { Width = new GridLength(weights[i], GridUnitType.Star) };
            if (i == 5) _referenceColumns.Add(column);
            grid.ColumnDefinitions.Add(column);
            Grid.SetColumn(item, i);
            if (header && item is TextBlock title) title.FontSize = 12;
            grid.Children.Add(item);
        }
        var border = new Border { Child = grid, BorderThickness = new Thickness(0, header ? 0 : 1, 0, 0) };
        border.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        Table.Children.Add(border);
    }

    internal void ShowReadings(CpuDetails? details, Dictionary<int, CppcCapabilities> caps,
        Dictionary<int, int> slots, PlatformSnapshot? snapshot, string status, bool canQuery)
    {
        var config = snapshot?.Configuration;
        if (config != null && (details == null || slots.Count != 6 ||
            !SmuConfiguration.Supports(_draft.Processor, details, snapshot!.SmuVersion, snapshot.TableVersion, snapshot.Layout) ||
            !config.Matches(snapshot.Layout!)))
        {
            config = null;
            status = "SMU 配置与本次拓扑不匹配，已隐藏读数。";
        }
        Limits.Visibility = config == null ? Visibility.Collapsed : Visibility.Visible;
        LimitTable.Children.Clear();
        if (config != null)
        {
            ShowLimits(config, snapshot!.Layout!.PowerCandidates);
            int valid = config.Margins.Count(m => m.Steps.HasValue);
            string missing = valid < 6 ? "悬停缺测项查看原因。" : "";
            status = $"SMU  {snapshot.SmuQueryEnd:HH:mm:ss}    ·    CO 已读 {valid} / 6 槽    ·    按启用位推导核心对应关系，未核对 BIOS 编号。{missing}";
        }
        Source.Text = status;
        Query.Visibility = canQuery ? Visibility.Visible : Visibility.Collapsed;
        Table.Children.Clear();
        _rows.Clear();
        _referenceColumns.Clear();
        AddRow(true, Label("物理核心", "Quiet"), Label("组 / 索引", "Quiet"), Label("CPPC 最高", "Quiet"),
            Label("槽位 · 推导", "Quiet"), Label("当前 CO", "Quiet", true), Label("对照", "Violet", true), Label("候选", "Quiet", true),
            Label("差值", "Quiet", true));
        foreach (var target in _draft.Targets)
        {
            var key = target.Key;
            var core = details?.Map.FirstOrDefault(m => m.Group == key.Group && m.WindowsCore == key.WindowsCore);
            var name = core?.AmdCore is int id ? $"核心 {id}" : $"组 {key.Group} / {key.WindowsCore}";
            var identity = Label(core?.AmdCore != null ? name : $"第 {_rows.Count + 1} 核", "Cyan");
            identity.ToolTip = core == null ? "离线拓扑按 Windows 组和索引标识核心" :
                $"AMD Core ID   {core.AmdCore}    LP   {string.Join(" / ", core.Logical)}    APIC   {string.Join(" / ", core.Apic)}";
            var preferred = CurveDraft.Preferred(key.WindowsCore, caps);
            var score = Label(caps.TryGetValue(key.WindowsCore, out var cap)
                ? cap.Highest + (preferred ? "  优选" : "") : "—", preferred ? "Accent" : "Ink");
            score.ToolTip = "CPPC CAP1 最高等级，并列最高均标为优选。不能据此推断负压余量。";
            var slot = slots.TryGetValue(key.WindowsCore, out int physical) ? physical.ToString() : "—";
            var margin = slot == "—" ? null : config?.Margins.SingleOrDefault(m => m.Slot == physical);
            int? current = margin?.Steps;
            var observed = Label(current?.ToString() ?? (margin == null ? "未读" : "缺测"),
                current.HasValue ? "Blue" : "Quiet", true);
            observed.ToolTip = margin == null ? status :
                $"SMU · CCD0 槽 {physical} · PSM Margin    {Describe(margin.Reply, margin.Reason)}";
            var input = new TextBox { Width = 56, HorizontalAlignment = HorizontalAlignment.Right,
                Text = target.Text, ToolTip = "输入 -50 至 0 的整数，↑ ↓ 微调，清空表示不调整。" };
            AutomationProperties.SetName(input, name + " 候选 CO");
            var delta = Label("", "Accent", true);
            var reference = Label("", "Violet", true);
            _rows.Add(new(target, input, delta, current, reference));
            input.TextChanged += (_, _) =>
            {
                target.Text = input.Text;
                RefreshPreview();
            };
            input.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down) || target.Invalid) return;
                input.Text = Math.Clamp((target.Steps ?? 0) + (e.Key == Key.Up ? 1 : -1), -50, 0)
                    .ToString(CultureInfo.InvariantCulture);
                input.SelectAll();
                e.Handled = true;
            };
            AddRow(false, identity, Label($"{key.Group} / {key.WindowsCore}"), score, Label(slot, "Blue"), observed,
                reference, input, delta);
        }
        RefreshPreview();
    }

    private static string Describe(SmuReply reply, string? error) =>
        reply.Error ?? (reply.Raw.HasValue ? $"0x{reply.Raw:X8}  {error}" : "缺测");

    private void ShowLimits(SmuConfiguration data, SmuPower? power)
    {
        static string Unit(double? value, string unit) => value.HasValue ? $"{value:0.###} {unit}" : "—";
        Extra.Text = $"倍率  {Unit(data.ScalarValue, "×")}       加速上限  {Unit(data.BoostMHz, "MHz")}";
        Extra.ToolTip = "PBO Scalar   " + Describe(data.Scalar, data.ScalarValue == null ? "无有效倍率" : null) +
            "\nBoost Limit   " + Describe(data.Boost, data.BoostMHz == null ? "无有效频率" : null);
        var factory = new[] { data.FusedPpt, data.FusedTdc, data.FusedEdc };
        int[] indices = [2, 8, 63];
        string[] names = ["PPT", "TDC", "EDC"];
        void Line(string title, Func<int, TextBlock> makeCell)
        {
            var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Height = 26 };
            row.Children.Add(Label(title, "Quiet"));
            for (int i = 0; i < 3; i++) row.Children.Add(makeCell(i));
            LimitTable.Children.Add(row);
        }
        Line("来源", i => Label(names[i], "Quiet", true));
        Line("出厂 · SMU", i =>
        {
            var value = SmuConfiguration.FusedLimit(factory[i]);
            var cell = Label(Unit(value, i == 0 ? "W" : "A"), "Blue", true);
            cell.ToolTip = Describe(factory[i], value == null ? "超出解码范围" : null);
            return cell;
        });
        Line("当前候选 · PM", i =>
        {
            var reading = power?.IsComplete() == true ? power.Cells.Single(c => c.Index == indices[i]) : null;
            var cell = Label(Unit(reading?.Value, i == 0 ? "W" : "A"), "Ink", true);
            cell.ToolTip = reading == null ? "缺少完整 PM 表候选" :
                $"d[{reading.Index}]   0x{reading.RawBits:X8}   {reading.Reason ?? reading.Mapping}";
            return cell;
        });
    }

    private readonly List<ColumnDefinition> _referenceColumns = [];

    private void RefreshPreview()
    {
        var comparison = _session.Comparison;
        bool comparing = comparison != null;
        ComparisonBar.Visibility = comparing ? Visibility.Visible : Visibility.Collapsed;
        Compared.Text = $"对照方案    {_session.ComparedName}    ·    {_session.Changed} 核不同";
        Compared.ToolTip = Compared.Text;
        foreach (var column in _referenceColumns)
            column.Width = comparing ? new GridLength(.9, GridUnitType.Star) : new GridLength(0);
        Hint.Text = "仅编辑方案，不写硬件。候选范围 -50 至 0 步，留空表示不调整。差值为候选减" +
            (comparing ? "对照方案。" : "当前 CO。");
        Modified.Text = _session.Modified ? "未保存" : "";
        bool validName = CurvePlan.ValidName(_session.Name);
        PlanName.SetResourceReference(BorderBrushProperty, validName ? "ControlLine" : "Thermal");
        bool invalid = All.Text.Length != 0 && CurveTarget.Parse(All.Text) == null;
        SavePlan.IsEnabled = MakeCopy.IsEnabled = validName && _draft.Invalid == 0 && !invalid;
        Fill.IsEnabled = All.Text.Length > 0 && !invalid;
        All.SetResourceReference(BorderBrushProperty, invalid ? "Thermal" : "ControlLine");
        foreach (var row in _rows)
        {
            var target = row.Target;
            row.Input.SetResourceReference(BorderBrushProperty, target.Invalid ? "Thermal" : "ControlLine");
            int? baseline = comparison == null ? row.Current : comparison[target.Key];
            row.Reference.Text = comparing ? baseline?.ToString() ?? "留空" : "";
            var diff = target.Difference(baseline);
            row.Delta.Text = target.Invalid ? "无效" :
                comparing && target.Steps.HasValue != baseline.HasValue ? (baseline.HasValue ? "移除" : "新增") :
                target.Steps == null ? "—" :
                diff?.ToString("+0;-0;相同", CultureInfo.InvariantCulture) ?? "待核对";
            row.Delta.SetResourceReference(TextBlock.ForegroundProperty,
                target.Invalid ? "Thermal" : (comparing ? target.Steps != baseline : diff is not (null or 0)) ? "Accent" : "Quiet");
        }
        bool error = !validName || invalid || _draft.Invalid > 0;
        Summary.SetResourceReference(TextBlock.ForegroundProperty, error ? "Thermal" : "Accent");
        Summary.Text = !validName ? "请检查方案名称" : error ? "请输入 -50 至 0 的整数" :
            comparing ? $"已填 {_draft.Edited} / {_rows.Count} 核    ·    与方案比较" :
            $"已填 {_draft.Edited} / {_rows.Count} 核    ·    可比 {_rows.Count(r => r.Target.Difference(r.Current) != null)} 核";
    }

    private void FillAll(object sender, RoutedEventArgs e)
    {
        if (Fill.IsEnabled) Populate(All.Text);
    }

    private void ClearAll(object sender, RoutedEventArgs e) => Populate("");

    private void Populate(string value)
    {
        if (!_draft.Fill(value)) return;
        All.Text = value;
        foreach (var row in _rows) row.Input.Text = row.Target.Text;
        RefreshPreview();
    }
}
