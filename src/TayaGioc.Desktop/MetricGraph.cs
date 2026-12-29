using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void ShowGraph(string key)
    {
        if (_history == null) return;
        if (_graphs.TryGetValue(key, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var graph = new MetricGraph(this, _history, key) { Owner = this };
        _graphs.Add(key, graph);
        graph.Closed += (_, _) => _graphs.Remove(key);
        graph.Show();
    }

    internal FrameworkElement PreviewGraph(string key) => new MetricGraph(this, _history!, key).PanelRoot;

    // The graph has no polling loop. It follows the same history as the table, including seeks and resets.
    private sealed class MetricGraph : Window
    {
        private readonly Action _refresh;
        public FrameworkElement PanelRoot { get; }

        public MetricGraph(MainWindow host, MetricHistory history, string key)
        {
            Title = "TayaGioc   /   " + history.Statistics().Single(s => s.Key == key).Name;
            Width = 730;
            Height = 420;
            MinWidth = 520;
            MinHeight = 320;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = host.Background;
            FontFamily = host.FontFamily;
            UseLayoutRounding = true;
            var plot = new TimePlot();
            var title = Text("—", 19, Ink, true);
            var origin = Text("—", 13, Muted);
            var current = Text("—", 25, Mint, true);
            var limits = Text("—", 13, Blue);
            var detail = Text("—", 12, Muted);
            limits.HorizontalAlignment = detail.HorizontalAlignment = HorizontalAlignment.Right;
            var cover = new DockPanel { Margin = new Thickness(23, 18, 23, 18) };
            void Docked(FrameworkElement part, Dock dock, Thickness margin)
            {
                DockPanel.SetDock(part, dock);
                part.Margin = margin;
                cover.Children.Add(part);
            }
            Docked(Line((title, 1), (origin, 0)), Dock.Top, new Thickness(0, 0, 0, 9));
            Docked(Line((current, 0), (limits, 1)), Dock.Top, new Thickness(0, 0, 0, 12));
            Docked(detail, Dock.Bottom, new Thickness(0, 10, 0, 0));
            cover.Children.Add(host.Card(plot));
            Content = PanelRoot = new Border { Background = Background, Child = cover };
            _refresh = () =>
            {
                var s = history.Statistics().Single(x => x.Key == key);
                string Value(double? v) => Units(v, s.Unit, s.Decimals);
                title.Text = s.Name;
                current.Text = Value(s.Current);
                origin.Text = $"{(host.IsLive ? s.Info.Source : "CSV  /  " + s.Info.Source)}    ·    统计窗口 {history.WindowSeconds} 秒";
                limits.Text = $"最小 {Value(s.Minimum)}      最大 {Value(s.Maximum)}      平均 {Value(s.Average)}";
                limits.ToolTip = limits.Text;
                detail.Text = $"{s.Samples} 个有效样本    ·    " + (s.Current == null ? host.MissingReason(s) : s.Info.Detail);
                plot.Update(history.Series(key), s, history.WindowSeconds, host.IsLive ? host._intervalMs / 1000.0 : 0);
            };
            RefreshPlot();
        }
        public void RefreshPlot() => _refresh();
    }

    private sealed class TimePlot : FrameworkElement
    {
        private readonly Pen _grid = new(Divider, 1), _curve = new(Mint, 2);
        private MetricPoint[] _points = [];
        private double _low, _high, _gap, _span;
        private int _precision;
        private string _unit = "";
        private double? _cursor;

        public TimePlot()
        {
            Cursor = Cursors.Cross;
            MouseMove += (_, e) => { _cursor = e.GetPosition(this).X; InvalidateVisual(); };
            MouseLeave += (_, _) => { _cursor = null; InvalidateVisual(); };
        }

        public void Update(MetricPoint[] points, MetricStatistic metric, int span, double interval)
        {
            _points = points;
            _precision = metric.Decimals;
            _unit = metric.Unit;
            _span = points.Length < 2 ? span : Math.Clamp((points[^1].Time - points[0].Time).TotalSeconds, 1, span);
            if (interval == 0 && points.Length > 1)
            {
                var gaps = points.Zip(points.Skip(1), (a, b) => (b.Time - a.Time).TotalSeconds).Order().ToArray();
                interval = Math.Clamp(gaps[gaps.Length / 2], 1, 3);
            }
            _gap = interval * 1.8;
            _low = metric.Minimum ?? 0;
            _high = metric.Maximum ?? 1;
            double margin = Math.Max(Math.Pow(10, -_precision) * 2, (_high - _low) * .1);
            _low = Math.Max(_unit == "°C" ? -273.15 : 0, _low - margin);
            _high += margin;
            if (_unit == "%") _high = Math.Min(100, _high);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double left = 73, w = ActualWidth - left - 30, h = ActualHeight - 49;
            if (w < 60 || h < 30) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            void Label(string content, double x, double y, Brush color, double anchor = 0)
            {
                var text = new FormattedText(content, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 12, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(text, new Point(Math.Clamp(x - text.Width * anchor, 0, Math.Max(0, ActualWidth - text.Width)), y));
            }
            if (_points.Length == 0 || _points.All(p => !p.Value.HasValue))
            {
                Label("当前窗口没有有效样本", ActualWidth / 2, h / 2, Muted, .5);
                return;
            }
            var latest = _points[^1].Time;
            Point Position(MetricPoint p) => new(left + w * (1 - (latest - p.Time).TotalSeconds / _span),
                21 + h * (_high - p.Value.GetValueOrDefault()) / (_high - _low));
            for (int i = 0; i <= 4; i++)
            {
                double y = 21 + h * i / 4;
                dc.DrawLine(_grid, new Point(left, y), new Point(left + w, y));
                double value = _high - (_high - _low) * i / 4;
                Label(value.ToString(Math.Abs(value) > 999999 ? "G4" : "F" + _precision), left - 10, y - 8, Muted, 1);
                var offset = TimeSpan.FromSeconds(_span * i / 4d);
                var time = latest.Ticks < offset.Ticks ? "—" : (latest.DateTime - offset).ToString("HH:mm:ss");
                Label(time, left + w * (1 - i / 4d), 28 + h, Muted, .5);
            }
            Label(_unit, 0, 0, Blue);
            Point? previous = null;
            DateTimeOffset previousTime = default;
            MetricPoint? nearest = null;
            foreach (var point in _points)
            {
                var pos = Position(point);
                if (_cursor is double cursor && (nearest == null ||
                    Math.Abs(pos.X - cursor) < Math.Abs(Position(nearest.Value).X - cursor))) nearest = point;
                if (point.Value == null) { previous = null; continue; }
                if (previous is Point last && (point.Time - previousTime).TotalSeconds <= _gap)
                    dc.DrawLine(_curve, last, pos);
                else dc.DrawEllipse(Mint, null, pos, 2, 2);
                previous = pos;
                previousTime = point.Time;
            }
            if (previous is Point end) dc.DrawEllipse(Mint, null, end, 3.5, 3.5);
            if (nearest is MetricPoint focus)
            {
                var pos = Position(focus);
                dc.DrawLine(new Pen(Blue, 1), new Point(pos.X, 20), new Point(pos.X, 21 + h));
                if (focus.Value.HasValue) dc.DrawEllipse(Blue, null, pos, 4, 4);
                Label($"{focus.Time:HH:mm:ss.fff}    {Units(focus.Value, _unit, _precision)}", Math.Max(130, pos.X), 0, Ink, .5);
            }
        }
    }
}
