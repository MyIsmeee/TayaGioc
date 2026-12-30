using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private sealed class PowerTimelinePlot : FrameworkElement
    {
        private const int Left = 112, Right = 16, Top = 29;
        private readonly double _pitch;
        private readonly PowerTimeline _source;
        private readonly PowerSpan[][] _tracks;
        private readonly PowerSpan[] _requests;
        private readonly Typeface _face = new(new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private long _left, _width;
        private double? _drag;
        private long _panOrigin;
        private double ChartWidth => Math.Max(1, ActualWidth - Left - Right);
        private double X(long tick) => Left + (tick - _left) * ChartWidth / _width;
        private long TickAt(double x) => _left + (long)(Math.Clamp((x - Left) / ChartWidth, 0, 1) * _width);
        public long CursorTick { get; private set; }
        public int? SelectedRound { get; private set; }
        public long First => _left;
        public long Last => _left + _width;
        public event Action? Changed;

        public PowerTimelinePlot(PowerTimeline timeline, int index, bool compact)
        {
            _source = timeline;
            _requests = timeline.Spans.Where(s => s.Kind == "Request").ToArray();
            _tracks = timeline.Spans.GroupBy(s => s.Track).Select(g => g.OrderBy(s => s.Start).ToArray())
                .OrderBy(g => g[0].Kind switch
                {
                    "Request" => 0, "Sham" or "Cache" or "Update" => 1, "Worker" => 2,
                    "Before" or "Bracket" => 3, "Interval" => 4, "Candidate" => 5,
                    "EMI" when g[0].Track.Contains("封装") => 6, _ => 7
                }).ThenBy(g => g[0].Kind == "EMI" ? g[0].Track.Length : 0)
                  .ThenBy(g => g[0].Kind == "EMI" ? g[0].Track : "", StringComparer.Ordinal).ToArray();
            _left = timeline.Origin;
            _width = timeline.End - _left;
            CursorTick = _requests[index].Start;
            _pitch = compact ? 23 : 28;
            Height = Top + _pitch * _tracks.Length + 4;
            Focusable = true;
            Cursor = Cursors.Cross;
            System.Windows.Automation.AutomationProperties.SetName(this, "实验多源时间轴，左右键切换请求，加减键缩放");
        }

        private void Refresh()
        {
            if (CursorTick < First || CursorTick > Last)
            {
                CursorTick = Math.Clamp(CursorTick, First, Last);
                SelectedRound = null;
            }
            InvalidateVisual();
            Changed?.Invoke();
        }

        private void Move(double offset)
        {
            _left = Math.Clamp((long)Math.Clamp(offset, 0, _source.End - _source.Origin - _width) + _source.Origin,
                _source.Origin, _source.End - _width);
        }

        public void Zoom(double factor, double? anchor = null)
        {
            long total = _source.End - _source.Origin;
            long minimum = Math.Clamp(_source.Frequency / 100, 1, total);
            double ratio = anchor.HasValue ? Math.Clamp((anchor.Value - Left) / ChartWidth, 0, 1) : .5;
            long center = anchor.HasValue ? TickAt(anchor.Value) : CursorTick;
            _width = factor == 0 ? total : (long)Math.Clamp(_width * factor, minimum, total);
            Move(center - _source.Origin - ratio * _width);
            Refresh();
        }

        public void Seek(long tick, int? round = null)
        {
            SelectedRound = round;
            CursorTick = Math.Clamp(tick, _source.Origin, _source.End);
            if (CursorTick < First || CursorTick > Last) Move(CursorTick - _source.Origin - _width / 2d);
            Refresh();
        }

        public void Step(int direction)
        {
            int i = _source.NearestFrame(CursorTick);
            Seek(_requests[Math.Clamp(i + direction, 0, _requests.Length - 1)].Start);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            var point = e.GetPosition(this);
            if (point.X < Left) return;
            if (e.ClickCount == 2) { Zoom(0); return; }
            _panOrigin = _left;
            _drag = point.X;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag is not double begin) return;
            var point = e.GetPosition(this);
            ReleaseMouseCapture();
            if (Math.Abs(begin - point.X) < 3)
            {
                long tick = TickAt(point.X);
                var span = Hit(point);
                Seek(span?.Frame != null && span.Kind is "Candidate" or "Request" ? span.Start : tick, span?.Round);
            }
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { _drag = null; base.OnLostMouseCapture(e); }

        private PowerSpan? Hit(Point p)
        {
            int row = (int)Math.Floor((p.Y - Top) / _pitch);
            if (row < 0 || row >= _tracks.Length || p.X < Left) return null;
            long tick = TickAt(p.X);
            return _tracks[row].FirstOrDefault(s => Math.Abs(X(s.Start) - p.X) <= 2 && X(s.End) - X(s.Start) < 3) ??
                _tracks[row].FirstOrDefault(s => s.Start <= tick && tick < s.End);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_drag is double x && IsMouseCaptured && Math.Abs(x - p.X) >= 3)
            {
                Move(_panOrigin - _source.Origin + (x - p.X) * _width / ChartWidth);
                Refresh();
                return;
            }
            var s = Hit(p);
            ToolTip = s == null ? null : $"{s.Track}    {s.Label}\n" +
                $"主机  {_source.Milliseconds(s.Start - _source.Origin):0.000} – {_source.Milliseconds(s.End - _source.Origin):0.000} ms\n" +
                (s.Reason ?? (s.Value.HasValue ? ExperimentValue(s.Value) + (s.Kind == "Candidate" ? "  候选" : " W") : "已记录"));
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) { base.OnMouseWheel(e); return; }
            Zoom(e.Delta > 0 ? .5 : 2, e.GetPosition(this).X);
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Left: Step(-1); break;
                case Key.Right: Step(1); break;
                case Key.Home: Seek(_requests[0].Start); break;
                case Key.End: Seek(_requests[^1].Start); break;
                case Key.Add: case Key.OemPlus: Zoom(.5); break;
                case Key.Subtract: case Key.OemMinus: Zoom(2); break;
                case Key.Escape: Zoom(0); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }

        private static Brush Tint(PowerSpan s) => s.Kind switch
        {
            "Worker" => Violet, "Cache" => Rose, "Sham" => DiskTint, "Update" => Cyan,
            "Before" => Blue, "After" => Cyan, "Request" => Mint,
            "EMI" => s.Track.Contains("封装") ? Mint : NetworkTint,
            "Candidate" => s.Label == "d[64]" ? Thermal : Violet, _ => Blue
        };

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth <= Left + Right) return;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            void Label(string str, double x, double y, Brush brush, double size = 12, bool center = false)
            {
                var text = new FormattedText(str, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    _face, size, brush, dpi);
                dc.DrawText(text, new Point(x - (center ? text.Width / 2 : 0), y - text.Height / 2));
            }
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var rule = new Pen(Divider, 1);
            for (int i = 0; i < _tracks.Length; i++)
            {
                var row = _tracks[i];
                double y = Top + i * _pitch;
                dc.DrawLine(rule, new Point(0, y), new Point(ActualWidth, y));
                if ((i & 1) == 1) dc.DrawRectangle(InputSurface, null, new Rect(Left, y + 1, ChartWidth, _pitch - 1));
                Label(row[0].Track, 3, y + _pitch * .5, Tint(row[0]));
            }
            double distance = _source.Milliseconds(_width);
            int ticks = Math.Max(2, (int)(ChartWidth / 106));
            for (int i = 0; i <= ticks; i++)
            {
                double x = Left + ChartWidth * i / ticks;
                dc.DrawLine(rule, new Point(x, Top), new Point(x, Height - 4));
                double time = _source.Milliseconds(_left - _source.Origin) + distance * i / ticks;
                Label(distance >= 1000 ? $"{time / 1000:0.000} s" : $"{time:0.00} ms",
                    i == ticks ? x - 25 : x, 13, Muted, 11.5, true);
            }
            dc.PushClip(new RectangleGeometry(new Rect(Left - 2, Top, ChartWidth + 4, Height - Top)));
            for (int i = 0; i < _tracks.Length; i++)
            {
                var row = _tracks[i];
                double y = Top + i * _pitch, bottom = y + _pitch - 4;
                double max = Math.Max(1e-10, row.Max(s => Math.Abs(s.Value ?? 0)));
                foreach (var s in row)
                {
                    if (s.End < First || s.Start > Last) continue;
                    double a = Math.Max(X(s.Start), Left), b = Math.Min(X(s.End), Left + ChartWidth);
                    double w = Math.Max(2, b - a - 1);
                    if (s.Reason != null)
                    {
                        dc.DrawRectangle(Muted, null, new Rect(a, bottom - 3, 2, 3));
                        continue;
                    }
                    var tint = Tint(s);
                    if (s.Kind == "Request")
                    {
                        dc.DrawRectangle(tint, null, new Rect(a, y + 5, w, _pitch - 10));
                        if (ChartWidth / _requests.Length > 21 && a + 22 < Left + ChartWidth) Label(s.Label, a + 4, y + _pitch / 2, Mint, 11);
                    }
                    else if (s.Kind == "Candidate")
                    {
                        double high = Math.Max(2, (_pitch - 9) * (s.Value ?? 0) / max);
                        dc.DrawLine(new Pen(tint, 1.5), new Point(a, bottom), new Point(a, bottom - high));
                        dc.DrawEllipse(tint, null, new Point(a, bottom - high), 2.4, 2.4);
                    }
                    else
                    {
                        double high = s.Value is double value ? Math.Max(2, (_pitch - 8) * value / max) : _pitch - 9;
                        dc.PushOpacity(s.Value.HasValue ? .53 : .83);
                        dc.DrawRoundedRectangle(tint, null, new Rect(a, bottom - high, w, high), 1.5, 1.5);
                        dc.Pop();
                        if (w >= 44 && high > 13)
                            Label(s.Value?.ToString("0.0") ?? s.Label, a + w / 2, bottom - high / 2, Ink, 11, true);
                    }
                }
            }
            double cursor = X(CursorTick);
            dc.DrawLine(new Pen(Ink, 1.6), new Point(cursor, Top), new Point(cursor, Height - 4));
            dc.DrawEllipse(Ink, null, new Point(cursor, Top + 2), 3.3, 3.3);
            dc.Pop();
        }
    }
}
