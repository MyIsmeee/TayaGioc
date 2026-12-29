using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private sealed class SensorDetails : Border
    {
        private readonly MainWindow _host;
        private readonly MetricHistory _history;
        private readonly TextBlock _title = Text("—", 15, Ink, true);
        private readonly TextBlock _current = Text("—", 23, Mint, true);
        private readonly TextBlock _origin = Caption("—"), _count = Caption("—");
        private readonly TextBlock _start = Caption("—"), _end = Caption("—");
        private readonly TextBlock _detail = Text("—", 13, Ink);
        private readonly TextBlock _reason = Text("—", 12, Thermal);
        private readonly TextBlock _empty = Caption("当前窗口没有有效读数");
        private readonly SensorTrend _plot = new();
        private readonly Grid _content;
        private readonly ScrollViewer _explanation;
        private string _key = "";

        public SensorDetails(MainWindow host, MetricHistory history, Action close)
        {
            _host = host;
            _history = history;
            Style = (Style)host.FindResource("Panel");
            var graph = SmallButton("曲线");
            graph.Click += (_, _) => host.ShowGraph(_key);
            var collapse = SmallButton("收起");
            collapse.Click += (_, _) => close();
            collapse.ToolTip = "关闭详情 (Esc)";
            var header = Line((_title, 1), (graph, 0), (new Border(), -6), (collapse, 0));
            header.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(header, Dock.Top);

            _count.HorizontalAlignment = _end.HorizontalAlignment = HorizontalAlignment.Right;
            var value = Line((_current, 1), (_count, 0));
            var times = Line((_start, 1), (_end, 1));
            DockPanel.SetDock(value, Dock.Top);
            DockPanel.SetDock(times, Dock.Bottom);
            _empty.HorizontalAlignment = HorizontalAlignment.Center;
            var trend = new DockPanel { Children = { value, times, new Grid { Children = { _plot, _empty } } } };

            _detail.TextWrapping = _reason.TextWrapping = TextWrapping.Wrap;
            _detail.LineHeight = 20;
            _detail.Margin = new Thickness(0, 6, 0, 0);
            _reason.Margin = new Thickness(0, 5, 0, 0);
            _explanation = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = Column(_origin, _detail, _reason)
            };
            _content = new Grid { Children = { trend, _explanation } };
            _content.RowDefinitions.Add(new RowDefinition());
            _content.RowDefinitions.Add(new RowDefinition());
            _content.ColumnDefinitions.Add(new ColumnDefinition());
            _content.ColumnDefinitions.Add(new ColumnDefinition());
            Child = new DockPanel { Children = { header, _content } };
        }

        public void ArrangePanel(bool side)
        {
            Margin = new Thickness(0, side ? 0 : 9, 0, 0);
            Padding = new Thickness(14, side ? 14 : 8, 14, side ? 14 : 8);
            Height = side ? double.NaN : 156;
            _current.FontSize = side ? 25 : 19;
            _content.RowDefinitions[1].Height = side ? new GridLength(0.62, GridUnitType.Star) : new GridLength(0);
            _content.ColumnDefinitions[1].Width = side ? new GridLength(0) : new GridLength(1.05, GridUnitType.Star);
            _explanation.Margin = side ? new Thickness(0, 16, 0, 0) : new Thickness(20, 4, 0, 0);
            Grid.SetRow(_explanation, side ? 1 : 0);
            Grid.SetColumn(_explanation, side ? 0 : 1);
        }

        public void Update(MetricStatistic metric)
        {
            if (_key != metric.Key)
            {
                _key = metric.Key;
                _title.Text = metric.Name;
                _title.ToolTip = metric.Name;
                _current.Foreground = MetricTint(_key);
            _origin.FontFamily = MonoFace;
                _origin.Text = $"{(_host.IsLive ? "" : "CSV · ")}{metric.Info.Source}    /    {_key}";
                _origin.ToolTip = _origin.Text;
                _detail.Text = Measurement(metric);
                _explanation.ScrollToTop();
            }
            _current.Text = Units(metric.Current, metric.Unit, metric.Decimals);
            _current.ToolTip = _current.Text;
            _count.Text = $"有效 {metric.Samples} / {_history.Count}";
            _empty.Visibility = metric.Samples == 0 ? Visibility.Visible : Visibility.Collapsed;
            _reason.Visibility = metric.Current == null ? Visibility.Visible : Visibility.Collapsed;
            if (metric.Current == null) _reason.Text = _host.MissingReason(metric);
            var points = _history.Series(_key);
            _start.Text = points.Length > 0 ? points[0].Time.ToString("HH:mm:ss") : "—";
            _end.Text = points.Length > 0 ? points[^1].Time.ToString("HH:mm:ss") : "—";
            _plot.Update(metric, points, _host.IsLive ? _host._intervalMs / 1000d : 0);
        }

        private static string Measurement(MetricStatistic metric) => metric.Key switch
        {
            "CpuTempC" => "优先使用处理器报告的 Tctl/Tdie，缺失时读取 Tdie。各 CCD 温度单独统计。",
            "Ccd1TempC" => "第一个核心芯片的 Tdie 温度。多 CCD 处理器的其他芯片单独计量。",
            "EffectiveMHz" => "所有核心的平均有效频率。休眠和空闲时间会使它低于瞬时核心频率。",
            "PackageWatts" => "处理器封装整体的功耗，包含核心以外的单元。仅凭该读数无法判断是否触发 PPT 限制。",
            "GpuTempC" => "GPU 核心温度。显存与芯片热点需要各自的传感器。",
            "GpuPercent" => "驱动采样期间至少有一个 GPU 内核执行的时间占比。",
            "MemoryActivityPercent" => "驱动采样期间显存发生读写的时间占比。显存使用率另按已占用容量统计。",
            "EnforcedPowerLimitW" => "驱动报告的实际生效功率上限。与显卡当前功耗分开统计。",
            "VramMHz" => "驱动报告的显存时钟。有效数据速率和带宽需要独立核实。",
            "PcieTxKBps" or "PcieRxKBps" => "显卡视角的 PCIe 瞬时吞吐量。发送指显卡发出，接收指显卡收到。",
            _ => metric.Info.Detail
        };
    }

    // Elapsed time, not ordinal sample number, determines the horizontal position.
    private sealed class SensorTrend : FrameworkElement
    {
        private readonly Pen _guide = new(Divider, 1);
        private MetricPoint[] _points = [];
        private Pen _line = new(Mint, 2);
        private double _minimum, _maximum, _gap;

        public void Update(MetricStatistic metric, MetricPoint[] points, double interval)
        {
            _points = points;
            _minimum = metric.Minimum ?? 0;
            _maximum = metric.Maximum ?? 0;
            var tint = MetricTint(metric.Key);
            if (_line.Brush != tint) _line = new Pen(tint, 2);
            if (interval == 0 && points.Length > 1)
            {
                var gaps = points.Zip(points.Skip(1), (a, b) => (b.Time - a.Time).TotalSeconds).Order().ToArray();
                interval = Math.Clamp(gaps[gaps.Length / 2], 1, 3);
            }
            _gap = interval * 1.8;
            ToolTip = metric.Samples == 0 ? "当前窗口没有有效读数。" :
                $"最小 {Units(metric.Minimum, metric.Unit, metric.Decimals)}    最大 {Units(metric.Maximum, metric.Unit, metric.Decimals)}\n" +
                "纵轴按有效样本范围缩放，断点表示缺测或采样中断。";
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width = ActualWidth - 10, height = ActualHeight - 20;
            if (width <= 0 || height <= 0) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            for (int i = 0; i <= 4; i++)
            {
                double y = 10 + height * i / 4;
                dc.DrawLine(_guide, new Point(0, y), new Point(ActualWidth, y));
            }
            if (_points.Length == 0) return;
            var latest = _points[^1].Time;
            double seconds = Math.Max(0.001, (latest - _points[0].Time).TotalSeconds);
            Point? previous = null;
            DateTimeOffset last = default;
            foreach (var point in _points)
            {
                if (point.Value is not double value) { previous = null; continue; }
                double x = 5 + width * (1 - (latest - point.Time).TotalSeconds / seconds);
                double y = 10 + height * (_maximum == _minimum ? .5 : (_maximum - value) / (_maximum - _minimum));
                var position = new Point(x, y);
                if (previous is Point prior && (point.Time - last).TotalSeconds <= _gap)
                    dc.DrawLine(_line, prior, position);
                else dc.DrawEllipse(_line.Brush, null, position, 2, 2);
                previous = position;
                last = point.Time;
            }
            if (previous is Point end) dc.DrawEllipse(_line.Brush, null, end, 3.5, 3.5);
        }
    }
}
