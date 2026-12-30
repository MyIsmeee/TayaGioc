using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private sealed record PowerLine(string Title, Brush Tint, Func<PowerExperimentFrame, double?> Read);

    // All three views use the original index as the x coordinate, never an inferred PM time.
    private sealed class PowerExperimentPlot : FrameworkElement
    {
        private readonly IReadOnlyList<PowerExperimentFrame> _rows;
        private readonly PowerLine[] _lines;
        public event Action<int>? Seek;
        private readonly bool _bars;
        private int _selected;
        private const double Left = 65;
        private double Step => (ActualWidth - Left - 20) / (_rows.Count - 1);

        internal PowerExperimentPlot(PowerExperiment data, PowerLine[] lines, bool bars)
        {
            _rows = data.Frames;
            _lines = lines;
            _bars = bars;
            Focusable = true;
            Cursor = Cursors.Cross;
            ToolTip = "单击或用左右方向键选帧。横轴为原始索引，帧间距不代表时间。";
            System.Windows.Automation.AutomationProperties.SetName(this, "供电实验帧索引");
        }

        internal void Select(int index)
        {
            _selected = index;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (Step <= 0) return;
            Focus();
            Seek?.Invoke(Math.Clamp((int)Math.Round((e.GetPosition(this).X - Left) / Step), 0, _rows.Count - 1));
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int? next = e.Key switch
            {
                Key.Left => _selected - 1, Key.Right => _selected + 1,
                Key.Home => 0, Key.End => _rows.Count - 1, _ => null
            };
            if (next is int n)
            {
                Seek?.Invoke(Math.Clamp(n, 0, _rows.Count - 1));
                e.Handled = true;
            }
            else base.OnKeyDown(e);
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Step < 1 || ActualHeight < 50) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            double top = 12, bottom = ActualHeight - 26;
            var values = _lines.SelectMany(line => _rows.Select(line.Read)).OfType<double>().ToArray();
            double min = values.DefaultIfEmpty().Min(), max = values.DefaultIfEmpty().Max();
            if (_bars || min < 0)
            {
                max = Math.Max(Math.Abs(min), Math.Abs(max));
                min = -max;
            }
            if (min == max) { min -= 1; max += 1; }
            double Y(double v) => top + (max - v) * (bottom - top) / (max - min);
            double X(int i) => Left + i * Step;
            var grid = new Pen(Divider, 1);
            var face = new Typeface(MonoFace, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            void Label(string text, Brush brush, double x, double y, bool right = false)
            {
                var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    face, 11.5, brush, dpi);
                dc.DrawText(label, new Point(x - label.Width * (right ? 1 : .5), y - label.Height / 2));
            }
            dc.DrawRoundedRectangle(Selected, null, new Rect(X(_selected) - 12, 2, 24, ActualHeight - 2), 5, 5);
            for (int i = 0; i <= 4; i++)
            {
                double value = min + (max - min) * i / 4;
                double y = Y(value);
                dc.DrawLine(value == 0 ? new Pen(Muted, 1) : grid, new Point(Left - 9, y), new Point(X(_rows.Count - 1) + 9, y));
                if (values.Length != 0) Label(value.ToString("G4", CultureInfo.InvariantCulture), Muted, Left - 15, y, true);
            }
            foreach (var row in _rows)
                Label(row.Index.ToString(), row.Index == _selected ? Mint : row.IsException ? Thermal : Muted,
                    X(row.Index), bottom + 16);
            foreach (var line in _lines)
            {
                var pen = new Pen(line.Tint, 1.7);
                Point? previous = null;
                foreach (var row in _rows)
                {
                    if (line.Read(row) is not double value) { previous = null; continue; }
                    var point = new Point(X(row.Index), Y(value));
                    if (_bars)
                    {
                        var fill = value > 0 ? Thermal : value == 0 ? Muted : Blue;
                        double width = Math.Min(22, Step * .52);
                        double height = Math.Max(2, Math.Abs(point.Y - Y(0)));
                        double y = Y(0) - (value > 0 ? height : value == 0 ? 1 : 0);
                        dc.DrawRoundedRectangle(fill, null, new Rect(point.X - width / 2, y, width, height), 2, 2);
                        continue;
                    }
                    if (previous is Point from) dc.DrawLine(pen, from, point);
                    double radius = row.Index == _selected ? 4 : 2.3;
                    dc.DrawEllipse(Surface, pen, point, radius, radius);
                    previous = point;
                }
            }
            if (values.Length == 0) Label("无可比较的有效帧", Muted, ActualWidth / 2, ActualHeight / 2);
        }
    }
}
