using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private static string ExperimentValue(double? value) => value is double v
        ? v.ToString(Math.Abs(v) is > 0 and < .0001 or >= 10000 ? "G5" : "0.0000", CultureInfo.InvariantCulture)
        : "—";

    private static string Verdict(PowerExperimentFrame f) =>
        f.IsExcluded ? "排除" : f.OppositeSigns ? "反号" : f.ZeroCloser ? "零差更近" : f.Tie ? "平局" : "估计更近";

    private void DrawExperiment(PowerExperiment data)
    {
        Scroll.ScrollToTop();
        Body.Children.Clear();
        _updates.Clear();
        PageTitle.Text = "供电实验";
        foreach (Button tab in ExperimentTabs.Children)
        {
            bool active = ExperimentTabs.Children.IndexOf(tab) == (int)_experimentView;
            tab.BorderBrush = active ? Mint : Brushes.Transparent;
            tab.Foreground = active ? Ink : Muted;
            tab.FontWeight = active ? FontWeights.Medium : FontWeights.Normal;
        }

        bool phase = _experimentView == ExperimentView.Phase;
        if (phase && _edc != null)
        {
            ExportAnalysis.Content = "导出 EDC";
            ExportAnalysis.ToolTip = "保存本组原码对照、请求分界与重复脉冲分析";
            EdcPage(_edc);
            return;
        }
        if (_experimentView == ExperimentView.Timeline && _timeline != null)
        {
            ExportAnalysis.Content = "导出时间轴";
            if (ExportAnalysis.IsEnabled) ExportAnalysis.ToolTip = "保存全部轨道、时标、EMI 原始计数和差分";
            TimelinePage(_timeline);
            return;
        }
        ExportAnalysis.Content = phase ? "导出相位" : "导出分析";
        if (ExportAnalysis.IsEnabled)
            ExportAnalysis.ToolTip = phase ? "保存本组模型对照与峰值配对" : "保存原始报告的完整分帧分析";
        if (phase && _phase != null)
        {
            PhasePage(_phase);
            return;
        }
        bool power = _experimentView == ExperimentView.Power;
        bool exceptions = _experimentView == ExperimentView.Exceptions;
        PowerLine[] lines = _experimentView switch
        {
            ExperimentView.Power =>
            [
                new("d[3]", Cyan, f => f.D3), new("d[26]", Blue, f => f.D26),
                new("d[277]", Violet, f => f.D277), new("d[64]  ·  EDC 候选", DiskTint, f => f.D64)
            ],
            ExperimentView.Difference =>
            [
                new("P  ·  d[3] − d[26]", Cyan, f => f.D3Minus26), new("d[277] − d[26]", Violet, f => f.D277Minus26),
                new("E49  ·  d[49] × I", Blue, f => f.Estimate49), new("E48  ·  d[48] × I", DiskTint, f => f.Estimate48)
            ],
            _ => [new("超额绝对误差", Thermal, f => f.ExcessAbsoluteError)]
        };
        var chart = new PowerExperimentPlot(data, lines, exceptions) { Height = Compact ? 134 : 184 };
        var selected = Text("—", 14, Mint, true);
        selected.FontFamily = MonoFace;
        var values = new Border();
        var details = new Border();
        var buttons = new List<(PowerExperimentFrame Frame, Button Button)>();
        chart.Seek += Seek;
        var next = SmallButton("下一反例");
        next.IsEnabled = data.Exceptions > 0;
        next.Click += (_, _) =>
        {
            var frame = data.Frames.FirstOrDefault(f => f.Index > _experimentIndex && f.IsException)
                ?? data.Frames.First(f => f.IsException);
            Seek(frame.Index);
        };
        string title = power ? "PM 候选值   /   不同量纲仅看趋势" : exceptions ? "超额绝对误差   |P − E49| − |P|" : "候选差值与估计";
        var heading = Line((Text(title, 16, Ink, true), 1), (selected, 0), (new Border(), -18), (next, 0));
        values.Margin = new Thickness(0, 7, 0, 3);
        var graph = Card(Column(heading, values, chart));
        Section(graph);
        Section(Card(details));
        var rows = Column(Heading(exceptions ? "反例与排除帧" : "逐帧对照",
            $"共同 {data.CommonFrames}    /    反例 {data.Exceptions}    /    反号 {data.OppositeSigns}    /    平局 {data.Ties}    /    排除 {data.Excluded}"));
        string[] fields = power ? ["d[3]", "d[26]", "d[277]", "d[64]", "CCX 整段 W", "请求间 W"] :
            exceptions ? ["P", "E49", "P − E49", "超额误差", "误差扰动界"] : ["P", "d[277] − d[26]", "I", "E49", "E48", "P − E49"];
        Grid TableRow(string index, string[] cells, string result, Brush brush, bool isHeader)
        {
            List<(UIElement, double)> children = [(Text(index, 12, brush), -34)];
            foreach (var cell in cells)
            {
                var text = Text(cell, isHeader ? 12 : 13, isHeader ? Muted : Ink);
                text.TextAlignment = TextAlignment.Right;
                text.ToolTip = cell;
                children.Add((text, 1));
            }
            var state = Text(result, 12, brush, !isHeader);
            state.TextAlignment = TextAlignment.Right;
            children.Add((state, -70));
            var row = Line([.. children]);
            row.Margin = new Thickness(7, 0, 7, 0);
            return row;
        }
        var header = TableRow("索引", fields, "E49 判定", Muted, true);
        header.Margin = new Thickness(8, 0, 8, 6);
        rows.Children.Add(header);
        foreach (var f in data.Frames.Where(f => !exceptions || f.IsException || f.IsExcluded))
        {
            double?[] cells = power ? [f.D3, f.D26, f.D277, f.D64, f.BracketWatts, f.IntervalWatts] :
                exceptions ? [f.D3Minus26, f.Estimate49, f.D3Residual49, f.ExcessAbsoluteError, f.ExcessErrorRoundingBound] :
                [f.D3Minus26, f.D277Minus26, f.D9Minus50, f.Estimate49, f.Estimate48, f.D3Residual49];
            var button = new Button
            {
                Content = TableRow($"#{f.Index}", cells.Select(ExperimentValue).ToArray(), Verdict(f),
                    f.IsException ? Thermal : Muted, false),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0),
                Height = Compact ? 28 : 32, ToolTip = $"定位到原始帧 #{f.Index}   ·   {f.PmStart:HH:mm:ss.fff}"
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"帧 {f.Index}，{Verdict(f)}");
            button.Click += (_, _) => { Seek(f.Index); Scroll.ScrollToTop(); chart.Focus(); };
            buttons.Add((f, button));
            rows.Children.Add(button);
        }
        if (buttons.Count == 0) rows.Children.Add(Note("本次没有反例或排除帧。"));
        Section(Card(rows));
        Section(Note("判定使用七项均为正的共同帧。P = d[3] − d[26]，I = d[9] − d[50]，E49 = d[49] × I。反例指 P 与 E49 反号或零差更近。橙色索引标出反例，缺测断开。横轴按索引等距排列。"));
        Seek(_experimentIndex);

        void Seek(int index)
        {
            _experimentIndex = index;
            var f = data.Frames[index];
            selected.Text = $"#{index:00}   {f.PmStart:HH:mm:ss.fff}";
            chart.Select(index);
            foreach (var (frame, button) in buttons)
            {
                button.Background = frame.Index == index ? Selected : Brushes.Transparent;
                button.BorderBrush = frame.Index == index ? Mint : Brushes.Transparent;
            }
            values.Child = exceptions ? Line(
                (Text($"正值  ·  零差更近   {data.ZeroCloser}", 13, Thermal, true), 1),
                (Text($"负值  ·  估计更近   {data.CommonFrames - data.ZeroCloser - data.Ties}", 13, Blue, true), 1),
                (Text($"平局   {data.Ties}       排除   {data.Excluded}", 13, Muted), 1)) :
                Line([.. lines.Select(s => ((UIElement)Column(Text("●  " + s.Title, 12, s.Tint),
                    Text(ExperimentValue(s.Read(f)), 20, Ink, true)), 1d))]);
            var detail = FrameDetail(f, power, exceptions);
            if (data.Probe.ExtraWords.Count != 0)
            {
                var raw = data.Probe.ExtraWords[index];
                string Word(int i)
                {
                    var word = raw.Decode(i);
                    return $"d[{i}]   {word.Reason ?? ExperimentValue(word.Value)}   /   0x{word.RawBits:X8}";
                }
                detail.Children.Add(Note($"扩展候选    {Word(220)}      {Word(278)}"));
            }
            details.Child = detail;
        }
    }

    private static StackPanel FrameDetail(PowerExperimentFrame f, bool power, bool exceptions)
    {
        var badge = Text(Verdict(f), 13, f.IsException ? Thermal : f.IsExcluded ? Muted : Mint, true);
        var heading = Line((Text($"帧 #{f.Index}    /    " + (power ? "L3 CCX 能量参考" :
            exceptions ? "与零差假设对照" : "差值减估计"), 15, Ink, true), 1),
            (Caption($"PM 请求   {f.RequestMs:0.000} ms      /      E49"), 0), (new Border(), -8), (badge, 0));
        var evidence = f.Source.Evidence!;
        var raw = evidence.Power.Cells.Where(c => c.Index is 3 or 9 or 48 or 49 or 50 or 64)
            .Select(c => (c.Index, c.RawBits, c.Value, c.Reason))
            .Concat(evidence.Cells.Where(c => c.Index is 26 or 277).Select(c => (c.Index, c.RawBits, c.Value, c.Reason)));
        heading.ToolTip = string.Join("\n", raw.OrderBy(c => c.Index).Select(c =>
            $"d[{c.Index}]    0x{c.RawBits:X8}    {c.Reason ?? c.Value?.ToString("R", CultureInfo.InvariantCulture)}"));
        (string Name, double? Value)[] fields = power ?
            [("前窗 W", f.BeforeWatts), ("后窗 W", f.AfterWatts), ("整段 W", f.BracketWatts),
             ("请求间 ms", f.IntervalMs), ("请求间 W", f.IntervalWatts)] : exceptions ?
            [("P", f.D3Minus26), ("E49", f.Estimate49), ("P − E49", f.D3Residual49),
             ("超额误差", f.ExcessAbsoluteError), ("误差扰动界", f.ExcessErrorRoundingBound)] :
            [("I  ·  d[9] − d[50]", f.D9Minus50), ("P − E49", f.D3Residual49), ("P − E48", f.D3Residual48),
             ("Δ277 − E49", f.D277Residual49), ("Δ277 − E48", f.D277Residual48)];
        var band = Line([.. fields.Select(field => ((UIElement)Column(Caption(field.Name),
            Text(ExperimentValue(field.Value), 15, Ink, true)), 1d))]);
        band.Margin = new Thickness(0, 10, 0, 6);
        var notes = new List<string>(f.ExcludedReasons);
        if (power && f.IntervalReason != null) notes.Add(f.IntervalReason);
        if (power && f.D64Reason != null) notes.Add("d[64] " + f.D64Reason);
        if (notes.Count == 0)
            notes.Add(power ? "分窗排除请求间隙。整段与请求间区间有重叠，不可累加。" :
                exceptions ? $"超额误差绝对值{(f.ComparisonExceedsBound ? "超过" : "未超过")}单次输入舍入界。反例只针对 E49，不能判定硬件故障。" :
                "Δ277 = d[277] − d[26]。两组估计均未拟合系数，残差保留正负号。");
        return Column(heading, band, Note(string.Join("    ·    ", notes)));
    }
}
