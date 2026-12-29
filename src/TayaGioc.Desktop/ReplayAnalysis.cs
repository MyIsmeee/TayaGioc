using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    internal void JumpReplayPeak(bool temperature)
    {
        if (_replay is not { } replay) return;
        int? position = temperature ? replay.TemperaturePeakPosition : replay.LoadPeakPosition;
        if (position is int index) PickReplayPosition(replay, index);
    }

    private void PickReplayPosition(MetricHistory.Replay replay, int position)
    {
        if (_replay != replay || (!_playback.IsEnabled && replay.Position == position)) return;
        _playback.Stop();
        SeekReplay(position);
    }

    private FrameworkElement ReplayAnalysis(MetricHistory.Replay replay)
    {
        FrameworkElement Key(string caption, Brush color)
        {
            var chip = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(2), Background = color };
            return Line((chip, 0), (new Border(), -7), (Caption(caption), 1));
        }

        ReplayPlot Plot(ReplayMetric metric, Brush color, bool large)
        {
            var plot = new ReplayPlot(replay, metric, color, large ? i => PickReplayPosition(replay, i) : null);
            _updates.Add(plot.InvalidateVisual);
            return plot;
        }

        FrameworkElement Tile(ReplayMetric metric, string label, string unit, Brush color, int decimals)
        {
            var key = Key(label, color);
            key.Margin = new Thickness(14, 10, 10, 0);
            var value = Live(() => replay.ValueAt(replay.Position, metric)?.ToString("F" + decimals), 23, Ink, true);
            var suffix = Caption(unit);
            suffix.Margin = new Thickness(6, 7, 0, 0);
            var number = Line((value, 0), (suffix, 1));
            number.Margin = new Thickness(14, 0, 5, 1);
            var panel = Column(key, number, Plot(metric, color, false));
            return new Border
            {
                Child = panel, BorderBrush = Divider,
                BorderThickness = new Thickness(metric == ReplayMetric.Load ? 0 : 1, 0, 0, 0)
            };
        }

        var tiles = Card(Line(
            (Tile(ReplayMetric.Load, "CPU 总负载", "%", Cyan, 1), 1),
            (Tile(ReplayMetric.Temperature, "处理器温度", "°C", Thermal, 1), 1),
            (Tile(ReplayMetric.PackagePower, "封装功耗", "W", Blue, 2), 1),
            (Tile(ReplayMetric.EffectiveClock, "平均有效频率", "MHz", Violet, 0), 1)));
        tiles.Padding = new Thickness(0, 0, 0, 2);
        tiles.Margin = new Thickness(0, 0, 0, 12);
        tiles.ToolTip = "四项读数来自 CSV 的同一帧。横线表示该帧缺少有效读数。";

        Button PeakButton(bool temperature, Brush color)
        {
            int? peak = temperature ? replay.TemperaturePeakPosition : replay.LoadPeakPosition;
            var button = new Button
            {
                Content = temperature ? "温度峰值" : "负载峰值",
                IsEnabled = peak.HasValue, Height = 29, FontSize = 12, Padding = new Thickness(9, 0, 9, 0),
                Foreground = color, Background = Backdrop,
                ToolTip = peak is int index ? $"跳到首次峰值    {replay.TimeAt(index):yyyy-MM-dd HH:mm:ss.fff zzz}    第 {index + 1} 帧"
                    : "该记录没有有效读数"
            };
            button.Click += (_, _) => JumpReplayPeak(temperature);
            _updates.Add(() => button.BorderBrush = replay.Position == peak ? color : Divider);
            return button;
        }

        FrameworkElement Lane(ReplayMetric metric, string name, string unit, Brush color)
        {
            int? peak = replay.Trace(metric).PeakPosition;
            string value = peak is int index ? Units(replay.ValueAt(index, metric), unit, 1) : "—";
            var header = Line((Key($"{name}  ·  {unit}", color), 1), (Text($"峰值  {value}", 12, color), 0));
            header.Margin = new Thickness(0, 9, 0, 2);
            return Column(header, Plot(metric, color, true));
        }

        var time = Live(() => replay.TimeAt(replay.Position).ToString("HH:mm:ss.fff"), 15, Ink, true);
        time.FontFamily = MonoFace;
        _updates.Add(() => time.ToolTip = replay.TimeAt(replay.Position).ToString("O"));
        var toolbar = Line((time, 1), (PeakButton(false, Cyan), 0), (new Border(), -7), (PeakButton(true, Thermal), 0));
        var analysis = Card(Column(toolbar, Lane(ReplayMetric.Load, "总负载", "%", Cyan),
            Lane(ReplayMetric.Temperature, "处理器温度", "°C", Thermal)));
        analysis.Padding = new Thickness(15, 12, 15, 12);
        var panels = Line((analysis, 2.16), (new Border(), -12), (ReplayCoreLoads(replay), 1));
        var hint = Caption($"单击或拖动曲线定位，方向键逐帧查看。缺测或间隔超过 {replay.GapThreshold.TotalSeconds:0.##} 秒时断线。");
        hint.Margin = new Thickness(1, 8, 0, 0);
        return Column(tiles, panels, hint);
    }

    private Border ReplayCoreLoads(MetricHistory.Replay replay)
    {
        var panel = Column();
        var header = Line((Text("分核负载", 15, Ink, true), 1), (Caption("PDH"), 0));
        header.Height = 30;
        header.Margin = new Thickness(0, 0, 0, 7);
        panel.Children.Add(header);
        var card = Card(panel);
        card.Padding = new Thickness(14, 12, 14, 12);
        if (replay.CoreCount == 0)
        {
            panel.Children.Add(Note("文件中没有 Windows 分核负载列。"));
            return card;
        }

        // Keep a bounded set of rows even for multi-group recordings.
        const int pageSize = 8;
        int offset = 0, count = Math.Min(pageSize, replay.CoreCount);
        List<Action> updateRows = [];
        for (int i = 0; i < count; i++)
        {
            int rowIndex = i;
            var id = Text("—", 12, Muted);
            var number = Text("—", 13, Ink);
            number.HorizontalAlignment = HorizontalAlignment.Right;
            var scale = new ScaleTransform(0, 1);
            var track = new Border
            {
                Height = 6, CornerRadius = new CornerRadius(3), Background = Divider,
                Child = new Border { Background = Mint, CornerRadius = new CornerRadius(3), RenderTransform = scale }
            };
            var row = Row(Line((id, -59), (track, 1), (number, -57)), Math.Min(40, 240 / count));
            panel.Children.Add(row);
            updateRows.Add(() =>
            {
                int index = rowIndex + offset;
                row.Visibility = index < replay.CoreCount ? Visibility.Visible : Visibility.Hidden;
                if (index >= replay.CoreCount) return;
                var (group, core) = replay.CoreId(index);
                double? reading = replay.CoreLoad(index);
                id.Text = $"G{group} / C{core}";
                number.Text = Percent(reading);
                scale.ScaleX = (reading ?? 0) / 100;
                row.ToolTip = $"Windows 处理器组 {group}  ·  核心索引 {core}" + (reading == null ? "  ·  本帧缺测" : "");
            });
        }
        void RefreshRows() { foreach (var row in updateRows) row(); }
        _updates.Add(RefreshRows);
        if (replay.CoreCount <= pageSize)
        {
            var note = Caption("组 / Windows 核心索引");
            note.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(note);
        }
        else
        {
            var previous = new Button { Content = "上一页", Height = 25, Padding = new Thickness(5, 0, 5, 0), FontSize = 12 };
            var next = new Button { Content = "下一页", Height = 25, Padding = previous.Padding, FontSize = 12 };
            var page = Caption("—");
            updateRows.Add(() =>
            {
                previous.IsEnabled = offset > 0;
                next.IsEnabled = offset + pageSize < replay.CoreCount;
                page.Text = $"{offset / pageSize + 1} / {(replay.CoreCount + pageSize - 1) / pageSize}";
            });
            previous.Click += (_, _) => { offset -= pageSize; RefreshRows(); };
            next.Click += (_, _) => { offset += pageSize; RefreshRows(); };
            panel.Children.Add(Line((page, 1), (previous, 0), (new Border(), -4), (next, 0)));
        }
        return card;
    }
}
