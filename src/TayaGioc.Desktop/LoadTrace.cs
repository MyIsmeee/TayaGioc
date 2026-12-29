using System.Windows;
using System.Windows.Media;

namespace TayaGioc.Desktop;

// A sixty-second view with actual elapsed time on X and fixed 0..100% on Y.
internal sealed class LoadTrace : FrameworkElement
{
    private readonly List<(long Time, double? Value)> _samples = [];
    private readonly Pen _line;
    private readonly Pen _guide = new(new SolidColorBrush(Color.FromRgb(43, 55, 69)), 1);
    private readonly Brush _fill;

    public LoadTrace(string color)
    {
        var tint = (Color)ColorConverter.ConvertFromString(color);
        _line = new Pen(new SolidColorBrush(tint), 2) { LineJoin = PenLineJoin.Round };
        _fill = new LinearGradientBrush(Color.FromArgb(75, tint.R, tint.G, tint.B),
            Color.FromArgb(5, tint.R, tint.G, tint.B), 90);
        Height = 70;
        Margin = new Thickness(0, 8, 0, 5);
        ToolTip = "过去 60 秒 · 刻度 0–100% · 空白表示缺少采样";
    }

    public int IntervalMs { get; set; } = 1000;

    public void Push(double? value)
    {
        var now = Environment.TickCount64;
        _samples.RemoveAll(p => p.Time < now - 60000);
        _samples.Add((now, value));
        InvalidateVisual();
    }

    public void Reset()
    {
        _samples.Clear();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth - 6;
        var h = ActualHeight - 8;
        if (w <= 0 || h <= 0) return;
        for (int i = 0; i <= 4; i++)
        {
            double y = 4 + Math.Round(i * h / 4) + 0.5;
            dc.DrawLine(_guide, new Point(0, y), new Point(ActualWidth, y));
        }
        if (_samples.Count == 0) return;
        long now = _samples[^1].Time;
        var points = new List<Point>();
        long previous = 0;
        foreach (var (time, value) in _samples)
        {
            if (value is null || time - previous > IntervalMs * 1.8) DrawSegment();
            if (value is double v) points.Add(new Point(3 + w * (1 - (now-time) / 60000.0),
                4 + h * (1 - Math.Clamp(v, 0, 100) / 100)));
            previous = time;
        }
        DrawSegment();

        void DrawSegment()
        {
            if (points.Count == 0) return;
            var end = points[^1];
            var path = new StreamGeometry();
            using (var context = path.Open())
            {
                context.BeginFigure(new Point(points[0].X, h+4), true, false);
                context.LineTo(points[0], false, false);
                context.PolyLineTo(points, true, true);
                context.LineTo(new Point(end.X, h+4), false, false);
            }
            dc.DrawGeometry(_fill, _line, path);
            dc.DrawEllipse(_line.Brush, null, end, 3, 3);
            points.Clear();
        }
    }
}
