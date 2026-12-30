using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class CurvePage : UserControl
{
    private readonly CurveDraft _draft;
    private readonly List<Editor> _rows = [];
    private sealed record Editor(CurveTarget Target, TextBox Input, TextBlock Delta, int? Current);

    internal CurvePage(CurveDraft draft, Func<Task> query, Action monitor)
    {
        InitializeComponent();
        _draft = draft;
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

    private void AddRow(bool header, params FrameworkElement[] items)
    {
        var grid = new Grid { Height = header ? 28 : 37 };
        double[] weights = [1.15, 1.1, 1.35, 1, 1.1, 1.1, 1.05];
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(weights[i], GridUnitType.Star) });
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
            status = $"SMU  {snapshot.SmuQueryEnd:HH:mm:ss}    ·    CO 已读 {valid} / 6 槽    ·    按启用位推导核心对应关系，未核对 BIOS 编号。";
        }
        Source.Text = status;
        Query.Visibility = canQuery ? Visibility.Visible : Visibility.Collapsed;
        Table.Children.Clear();
        _rows.Clear();
        AddRow(true, Label("物理核心", "Quiet"), Label("组 / 索引", "Quiet"), Label("CPPC 最高", "Quiet"),
            Label("槽位 · 推导", "Quiet"), Label("当前 CO", "Quiet", true), Label("候选", "Quiet", true),
            Label("差值", "Quiet", true));
        foreach (var target in _draft.Targets)
        {
            var key = target.Key;
            var core = details?.Map.FirstOrDefault(m => m.Group == key.Group && m.WindowsCore == key.WindowsCore);
            var name = core?.AmdCore is int id ? $"核心 {id}" : $"组 {key.Group} / {key.WindowsCore}";
            var identity = Label(core?.AmdCore != null ? name : "—", "Cyan");
            identity.ToolTip = core == null ? "离线拓扑按 Windows 组和索引标识核心" :
                $"AMD Core ID   {core.AmdCore}    LP   {string.Join(" / ", core.Logical)}    APIC   {string.Join(" / ", core.Apic)}";
            var preferred = CurveDraft.Preferred(key.WindowsCore, caps);
            var score = Label(caps.TryGetValue(key.WindowsCore, out var cap)
                ? cap.Highest + (preferred ? "  优选" : "") : "—", preferred ? "Accent" : "Ink");
            score.ToolTip = "CPPC CAP1 最高等级，并列最高均标为优选。不能据此推断负压余量。";
            var slot = slots.TryGetValue(key.WindowsCore, out int physical) ? physical.ToString() : "—";
            var margin = config?.Margins.Single(m => m.Slot == physical);
            int? current = margin?.Steps;
            var observed = Label(current?.ToString() ?? (margin == null ? "未读" : "缺测"),
                current.HasValue ? "Blue" : "Quiet", true);
            observed.ToolTip = margin == null ? status :
                $"SMU · CCD0 槽 {physical} · PSM Margin    {Describe(margin.Reply, margin.Reason)}";
            var input = new TextBox { Width = 56, HorizontalAlignment = HorizontalAlignment.Right,
                Text = target.Text, ToolTip = "输入 -50 至 0 的整数，↑ ↓ 微调，清空表示不调整。" };
            AutomationProperties.SetName(input, name + " 候选 CO");
            var delta = Label("", "Accent", true);
            _rows.Add(new(target, input, delta, current));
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
            AddRow(false, identity, Label($"{key.Group} / {key.WindowsCore}"), score, Label(slot, "Blue"), observed, input, delta);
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

    private void RefreshPreview()
    {
        bool invalid = All.Text.Length != 0 && CurveTarget.Parse(All.Text) == null;
        Fill.IsEnabled = All.Text.Length > 0 && !invalid;
        All.SetResourceReference(BorderBrushProperty, invalid ? "Thermal" : "ControlLine");
        foreach (var row in _rows)
        {
            var target = row.Target;
            row.Input.SetResourceReference(BorderBrushProperty, target.Invalid ? "Thermal" : "ControlLine");
            var diff = target.Difference(row.Current);
            row.Delta.Text = target.Invalid ? "无效" : target.Steps == null ? "—" :
                diff?.ToString("+0;-0;相同", CultureInfo.InvariantCulture) ?? "待核对";
            row.Delta.SetResourceReference(TextBlock.ForegroundProperty,
                target.Invalid ? "Thermal" : diff is null or 0 ? "Quiet" : "Accent");
        }
        bool error = invalid || _draft.Invalid > 0;
        Summary.SetResourceReference(TextBlock.ForegroundProperty, error ? "Thermal" : "Accent");
        Summary.Text = error ? "请输入 -50 至 0 的整数" :
            $"已填 {_draft.Edited} / {_rows.Count} 核    ·    可比 {_rows.Count(r => r.Target.Difference(r.Current) != null)} 核";
    }

    private void FillAll(object sender, RoutedEventArgs e)
    {
        if (Fill.IsEnabled) Populate(All.Text);
    }

    private void ClearAll(object sender, RoutedEventArgs e) => Populate("");

    internal void VerifyEditing()
    {
        if (Query.IsVisible || Query.Visibility != Visibility.Collapsed || _rows.Count != 6)
            throw new InvalidOperationException("离线页面不应提供查询入口。");
        All.Text = "-15";
        Fill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        _rows[2].Input.Text = "1";
        if (_draft.Invalid != 1 || _rows[2].Delta.Text != "无效") throw new InvalidOperationException();
        Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (_draft.Edited != 0 || _draft.Invalid != 0) throw new InvalidOperationException();
        All.Text = "-12";
        Fill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        _rows[0].Input.Text = "0";
        _rows[3].Input.Text = "-8";
        _rows[5].Input.Text = "";
        VerifyTargets();
    }

    internal void VerifyTargets()
    {
        if (!_rows.Select(r => r.Input.Text).SequenceEqual(["0", "-12", "-12", "-8", "-12", ""]) ||
            _rows.Count(r => r.Delta.Text == "待核对") != 5 || _draft.Edited != 5)
            throw new InvalidOperationException("分核草案或未知基线预览不一致。");
    }

    private void Populate(string value)
    {
        if (!_draft.Fill(value)) return;
        All.Text = value;
        foreach (var row in _rows) row.Input.Text = row.Target.Text;
        RefreshPreview();
    }
}
