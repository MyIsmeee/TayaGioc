using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private string _replayName = "", _baselineName = "", _baselineError = "";
    private ReplayBaseline? _baseline, _selection;
    private CancellationTokenSource? _measuring;

    private void ResetBaseline()
    {
        _measuring?.Cancel();
        _measuring = null;
        _baseline = _selection = null;
        _replayName = _baselineName = _baselineError = "";
    }

    private async Task SwitchReplayView(ReplayView view)
    {
        if (_replay is not { } replay) return;
        _replayView = view;
        if (view is ReplayView.Workload or ReplayView.Series) _playback.Stop();
        if (view == ReplayView.Comparison)
        {
            _playback.Stop();
            if (_selection == null && _measuring == null)
            {
                await MeasureSelection(0, replay.Count - 1);
                return;
            }
        }
        Navigate(4);
    }

    private Task MeasureSelection(int first, int last) =>
        MeasureRange((replay, token) => replay.Measure(first, last, token), null);

    private Task LoadBaseline(string path) => MeasureRange((_, token) =>
    {
        var other = MetricHistory.Replay.Open(path, token);
        return other.Measure(0, other.Count - 1, token);
    }, Path.GetFileName(path));

    // Keep just the immutable summary of file A. No imported frame, cursor,
    // source label or error may outlive the recording it was compared against.
    private async Task MeasureRange(Func<MetricHistory.Replay, CancellationToken, ReplayBaseline> measure, string? name)
    {
        if (_replay is not { } replay || _measuring != null) return;
        _playback.Stop();
        using var request = new CancellationTokenSource();
        _measuring = request;
        _baselineError = "";
        if (_replayView == ReplayView.Comparison) Navigate(4);
        try
        {
            var token = request.Token;
            var result = await Task.Run(() => measure(replay, token), token);
            if (_measuring != request || _replay != replay) return;
            if (name == null) _selection = result;
            else { _baseline = result; _baselineName = name; }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_measuring == request) _baselineError = "区间未更新 · " + ex.Message;
        }
        finally
        {
            if (_measuring == request)
            {
                _measuring = null;
                if (_replayView is ReplayView.Comparison or ReplayView.Workload) Navigate(4);
            }
        }
    }

    private void PinSelection()
    {
        if (_measuring != null || _selection == null) return;
        _baseline = _selection;
        _baselineName = _replayName;
        _baselineError = "";
        Navigate(4);
    }

    private void BaselinePage(MetricHistory.Replay replay, StackPanel tabs)
    {
        bool idle = _measuring == null;
        var reference = _baseline;
        var range = _selection;
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string label, string tip, bool enabled, Action run)
        {
            var button = SmallButton(label);
            button.ToolTip = tip;
            button.IsEnabled = idle && enabled;
            button.Margin = new Thickness(5, 0, 0, 0);
            button.Click += (_, _) => run();
            tools.Children.Add(button);
        }
        Add("固定 B 为 A", "将当前区间固定为基线 A，然后调整 B 的起止帧。", range != null, PinSelection);
        Add("载入 A", "将另一份 CSV 的全段设为基线 A，保留当前游标和 B 区间。", range != null, async () =>
        {
            _playback.Stop();
            UpdateVisibleFields();
            var dialog = new OpenFileDialog { Title = "选择基线 A · 使用整份 CSV", Filter = "传感器记录 (*.csv)|*.csv" };
            if (dialog.ShowDialog(this) == true && _replay == replay) await LoadBaseline(dialog.FileName);
        });
        Add("清除 A", "仅移除基线，保留当前区间。", reference != null, () =>
        {
            _baseline = null;
            _baselineName = _baselineError = "";
            Navigate(4);
        });
        Section(Line((tabs, 1), (tools, 0)));
        Section(ReplayControls(replay));
        if (_baselineError.Length != 0) Section(Note(_baselineError));
        if (range == null)
        {
            if (!idle) Section(Note("正在统计原始帧…"));
            return;
        }

        tools = new StackPanel { Orientation = Orientation.Horizontal };
        Add("设为起点", "用游标设置 B 的第一帧，越过终点时将两端收拢到游标。", true,
            async () => await MeasureSelection(replay.Position, Math.Max(range.Last, replay.Position)));
        Add("设为终点", "用游标设置 B 的最后一帧，越过起点时将两端收拢到游标。", true,
            async () => await MeasureSelection(Math.Min(range.First, replay.Position), replay.Position));
        Add("全段", "恢复 B 为整份文件。", range.First != 0 || range.Last != replay.Count - 1,
            async () => await MeasureSelection(0, replay.Count - 1));
        var header = Text(idle ? $"B   第 {range.First + 1}–{range.Last + 1} 帧    ·    封装功耗  W" : "正在计算区间…", 13, Mint, true);
        var plot = new ReplayPlot(replay, ReplayMetric.PackagePower, Blue, i => PickReplayPosition(replay, i))
        {
            Height = Compact ? 58 : 66, Selection = (range.First, range.Last),
            ToolTip = "单击或拖动定位，方向键逐帧移动。绿色范围是 B，移动游标后点击起点或终点修改。"
        };
        _updates.Add(plot.InvalidateVisual);
        var chart = Card(Column(Line((header, 1), (tools, 0)), plot));
        chart.Padding = new Thickness(13, 6, 13, 4);
        Section(chart);
        Section(BaselineResults(reference, range));
        var hint = Caption("均值按有效时长加权，能耗仅计覆盖区间。请核对平台与工作量。「导出 CSV」保存游标统计窗口。");
        hint.TextWrapping = TextWrapping.Wrap;
        Section(hint);
        hint.Margin = new Thickness(0, 4, 0, 0);
    }

    private Border BaselineResults(ReplayBaseline? a, ReplayBaseline b)
    {
        FrameworkElement Summary(string label, string file, ReplayBaseline? measurement, Brush color)
        {
            if (measurement == null)
                return Column(Text("A    未选择基线", 14, color, true), Note("固定当前 B 或载入另一份 CSV。"));
            var m = measurement;
            var name = Text($"{label}    {file}", 14, color, true);
            name.ToolTip = $"{file}    第 {m.First + 1}–{m.Last + 1} 帧\n{m.Start:O}\n{m.End:O}";
            var duration = (m.End - m.Start).TotalSeconds;
            string energy = m.EnergyJoules is double joules ? $"{joules:0.##} J" : "—";
            var time = Caption(m.Start.Date == m.End.Date && m.Start.Offset == m.End.Offset
                ? $"{m.Start:HH:mm:ss.fff} – {m.End:HH:mm:ss.fff}    ·    {duration:0.###} s"
                : $"第 {m.First + 1}–{m.Last + 1} 帧    ·    {duration:0.###} s");
            time.ToolTip = name.ToolTip;
            var total = Text("估算能耗   " + energy, 14, color, true);
            total.ToolTip = $"封装功耗有效覆盖 {m.PackagePower.CoveredSeconds:0.###} 秒，共 {m.PackagePower.Samples} 个有效样本。";
            var coverage = Caption(m.EnergyJoules == null ? "无连续读数" :
                m.PackagePower.CoveredSeconds < duration ? "部分覆盖" : "完整覆盖");
            coverage.HorizontalAlignment = HorizontalAlignment.Right;
            return Column(name, time, Line((total, 1), (coverage, 0)));
        }

        var heading = Pair(Summary("A", _baselineName, a, Blue), Summary("B", _replayName, b, Mint));
        heading.Margin = new Thickness(0, 0, 0, 4);
        var panel = Column(heading);
        static Grid Cells(string[] fields, bool header, Brush tint)
        {
            var cells = new List<(UIElement, double)>();
            for (int i = 0; i < fields.Length; i++)
            {
                var color = i == 0 ? tint : header || i is 3 or 6 || fields[i] == "—" ? Muted : i switch
                {
                    1 => Blue, 4 => Mint, _ => Ink
                };
                var label = Text(fields[i], header || i is 3 or 6 ? 12 : 13, color, i == 0 || i == 7);
                if (i > 0) label.TextAlignment = TextAlignment.Right;
                cells.Add((label, i == 0 ? 1.65 : i == 7 ? 1.2 : 1));
            }
            return Line(cells.ToArray());
        }
        var head = Cells(["指标", "A 均值", "峰值", "覆盖", "B 均值", "峰值", "覆盖", "均值 B−A"], true, Muted);
        head.Height = 23;
        panel.Children.Add(head);
        void Metric(string title, Brush tint, BaselineMetric? left, BaselineMetric right, int digits)
        {
            string Format(double? n) => n?.ToString("F" + digits) ?? "—";
            static string Coverage(ReplayBaseline? m, BaselineMetric? metric)
            {
                if (m == null || metric == null || m.Start == m.End) return "—";
                var seconds = (m.End - m.Start).TotalSeconds;
                if (metric.CoveredSeconds == seconds) return "100%";
                decimal percent = (decimal)metric.CoveredSeconds * 100 / (decimal)seconds;
                return percent is > 0 and < 1 ? "<1%" : $"{Math.Min(99, decimal.Floor(percent))}%";
            }
            double? difference = right.Average - left?.Average is double diff ? Math.Round(diff, digits) : null;
            string delta = (difference > 0 ? "+" : "") + Format(difference == 0 ? 0 : difference);
            var row = Row(Cells([title, Format(left?.Average), Format(left?.Peak), Coverage(a, left),
                Format(right.Average), Format(right.Peak), Coverage(b, right), delta], false, tint), Compact ? 23 : 26);
            string Valid(BaselineMetric m) => $"{m.Samples} 个有效样本    /    覆盖 {m.CoveredSeconds:0.###} 秒";
            row.ToolTip = (left == null ? "" : $"A    {Valid(left)}\n") + $"B    {Valid(right)}";
            panel.Children.Add(row);
        }
        Metric("负载  %", Cyan, a?.Load, b.Load, 1);
        Metric("温度  °C", Thermal, a?.Temperature, b.Temperature, 1);
        Metric("封装功耗  W", Blue, a?.PackagePower, b.PackagePower, 2);
        Metric("有效频率  MHz", Violet, a?.EffectiveClock, b.EffectiveClock, 0);
        var table = Card(panel);
        table.Padding = new Thickness(13, 6, 13, 4);
        return table;
    }
}
