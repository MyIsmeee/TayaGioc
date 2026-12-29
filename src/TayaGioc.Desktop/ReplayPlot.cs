using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    // A static drawing for the whole file and a cheap moving cursor. Resizing
    // redraws only the bounded set of points prepared during import.
    private sealed class ReplayPlot : FrameworkElement
    {
        private readonly MetricHistory.Replay _data;
        private readonly ReplayMetric _metric;
        private readonly Brush _tint;
        private readonly Action<int>? _seek;
        private readonly double _low, _high;
        private DrawingGroup? _chart;
        public (int First, int Last)? Selection { get; init; }
        private bool Large => _seek != null;
        private double Left => Large ? 37 : 4;
        private double Top => Large ? 9 : 4;
        private double PlotWidth => ActualWidth - Left - (Large ? 8 : 4);
        private double PlotHeight => ActualHeight - Top - (Large ? _metric == ReplayMetric.Temperature ? 24 : 9 : 3);
        private double X(double fraction) => Left + PlotWidth * fraction;
        private double Y(double value) => Top + PlotHeight * ((_high - value) / (_high - _low));

        public ReplayPlot(MetricHistory.Replay replay, ReplayMetric metric, Brush tint, Action<int>? seek = null)
        {
            _data = replay;
            _metric = metric;
            _tint = tint;
            _seek = seek;
            Height = Large ? metric == ReplayMetric.Temperature ? 118 : 103 : 33;
            if (Large)
            {
                Cursor = Cursors.Cross;
                Focusable = true;
                System.Windows.Automation.AutomationProperties.SetName(this, metric switch
                {
                    ReplayMetric.Load => "处理器负载时间轴",
                    ReplayMetric.PackagePower => "封装功耗时间轴",
                    _ => "处理器温度时间轴"
                });
            }
            _low = 0;
            _high = 100;
            var trace = replay.Trace(metric);
            if (metric == ReplayMetric.Load || trace.PeakPosition is not int peak) return;
            double min = trace.Minimum!.Value, max = replay.ValueAt(peak, metric)!.Value;
            double margin = Math.Max(1, (max - min) * .1);
            _low = Math.Floor(min - margin);
            if (metric != ReplayMetric.Temperature) _low = Math.Max(0, _low);
            _high = Math.Ceiling(max + margin);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            _chart = null;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (PlotWidth < 1 || PlotHeight < 1) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (_chart == null)
            {
                _chart = new DrawingGroup();
                using var background = _chart.Open();
                DrawHistory(background);
            }
            dc.DrawDrawing(_chart);
            if (Selection is { } selection)
            {
                double left = X(_data.FractionAt(selection.First));
                double right = X(_data.FractionAt(selection.Last));
                dc.PushOpacity(.12);
                dc.DrawRectangle(Mint, null, new Rect(left, Top, right - left, PlotHeight));
                dc.Pop();
                var edge = new Pen(Mint, 1.5);
                dc.DrawLine(edge, new(left, Top), new(left, Top + PlotHeight));
                dc.DrawLine(edge, new(right, Top), new(right, Top + PlotHeight));
            }
            double x = X(_data.FractionAt(_data.Position));
            var guide = new Pen(Muted, 1) { DashStyle = DashStyles.Dash };
            dc.DrawLine(guide, new(x, Top - 3), new(x, Top + PlotHeight + 2));
            if (_data.ValueAt(_data.Position, _metric) is double value)
            {
                double radius = Large ? 4.8 : 3.1;
                dc.DrawEllipse(_tint, new Pen(Surface, 1.6), new(x, Y(value)), radius, radius);
            }
            if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, new Pen(_tint, 1), new Rect(RenderSize), 4, 4);
        }

        private void DrawHistory(DrawingContext dc)
        {
            void Label(string caption, double x, double y, double anchor)
            {
                var text = new FormattedText(caption, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI, Microsoft YaHei UI"), 11.5, Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(text, new(Math.Clamp(x - anchor * text.Width, 0, Math.Max(0, ActualWidth - text.Width)), y));
            }
            var points = _data.Trace(_metric).Points;
            if (Large)
            {
                var grid = new Pen(Divider, 1);
                for (int i = 0; i <= 2; i++)
                {
                    double value = _high - (_high - _low) * i / 2;
                    double y = Y(value);
                    dc.DrawLine(grid, new(Left, y), new(X(1), y));
                    if (points.Count > 0)
                        Label(value.ToString(Math.Abs(value) >= 1e4 ? "G2" : "0.#"), Left - 7, y - 8, 1);
                }
                if (_metric == ReplayMetric.Temperature)
                {
                    var span = _data.End - _data.Start;
                    bool longSpan = span.TotalDays >= 1;
                    int divisions = PlotWidth >= (longSpan ? 550 : 390) ? 4 : 2;
                    if (span == TimeSpan.Zero) divisions = 0;
                    // Axis labels refer to the first timestamp's offset. The
                    // selected sample retains its exact original offset.
                    for (int i = 0; i <= divisions; i++)
                    {
                        double f = divisions == 0 ? .5 : (double)i / divisions;
                        long ticks = divisions == 0 ? 0 : span.Ticks / divisions * i;
                        var start = _data.Start.DateTime;
                        if (ticks > DateTime.MaxValue.Ticks - start.Ticks) continue;
                        var instant = start.AddTicks(ticks);
                        string format = longSpan ? "MM-dd HH:mm" : span.TotalSeconds < 10 ? "HH:mm:ss.fff" : "HH:mm:ss";
                        Label(instant.ToString(format), X(f), Top + PlotHeight + 6, .5);
                    }
                }
            }
            if (points.Count == 0)
            {
                if (Large) Label("文件中没有有效读数", X(.5), Top + PlotHeight * .25 - 8, .5);
                return;
            }

            var line = new StreamGeometry();
            var area = new StreamGeometry();
            var isolated = new StreamGeometry();
            using (var stroke = line.Open())
            using (var fill = area.Open())
            using (var dots = isolated.Open())
            {
                for (int i = 0; i < points.Count; i++)
                {
                    var point = points[i];
                    var p = new Point(X(point.Fraction), Y(point.Value));
                    bool end = i == points.Count - 1 || !points[i + 1].Connect;
                    if (!point.Connect && end)
                    {
                        dots.BeginFigure(new(p.X - .2, p.Y), false, false);
                        dots.LineTo(new(p.X + .2, p.Y), true, false);
                        continue;
                    }
                    if (!point.Connect)
                    {
                        stroke.BeginFigure(p, false, false);
                        fill.BeginFigure(new(p.X, Top + PlotHeight), true, true);
                    }
                    else stroke.LineTo(p, true, false);
                    fill.LineTo(p, true, false);
                    if (end) fill.LineTo(new(p.X, Top + PlotHeight), true, false);
                }
            }
            line.Freeze();
            area.Freeze();
            isolated.Freeze();
            if (_tint is SolidColorBrush ink)
            {
                var transparent = Color.FromArgb(0, ink.Color.R, ink.Color.G, ink.Color.B);
                dc.PushOpacity(.23);
                dc.DrawGeometry(new LinearGradientBrush(ink.Color, transparent, 90), null, area);
                dc.Pop();
            }
            dc.DrawGeometry(null, new Pen(_tint, Large ? 1.9 : 1.4) { LineJoin = PenLineJoin.Round }, line);
            dc.DrawGeometry(null, new Pen(_tint, Large ? 3.4 : 2.2)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, isolated);
        }

        private void Pick(MouseEventArgs e)
        {
            if (_seek == null || PlotWidth <= 0) return;
            _seek(_data.NearestPosition((e.GetPosition(this).X - Left) / PlotWidth));
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Large) return;
            Focus();
            CaptureMouse();
            Pick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Pick(e);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            Pick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_seek == null) return;
            int? position = e.Key switch
            {
                Key.Left => Math.Max(0, _data.Position - 1),
                Key.Right => Math.Min(_data.Count - 1, _data.Position + 1),
                Key.Home => 0,
                Key.End => _data.Count - 1,
                _ => null
            };
            if (position is not int index) return;
            _seek(index);
            e.Handled = true;
        }
    }
}
