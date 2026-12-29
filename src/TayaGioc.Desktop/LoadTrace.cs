using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TayaGioc.Desktop;

// A single bounded sample buffer feeds the navigation sparkline and the full chart.
internal sealed class LoadTrace : FrameworkElement
{
    private readonly LoadTrace _source;
    private readonly List<(long Time, double? Value)> _samples = [];
    private readonly SolidColorBrush _color;
    private readonly double? _ceiling;
    private readonly bool _mini;
    private event Action? Changed;
    public int IntervalMs { get; set; } = 1000;
    public int AnimationFps { get; set; } = 30;
    public double? Current => _source._samples.Count == 0 ? null : _source._samples[^1].Value;

    public LoadTrace(SolidColorBrush color, double? ceiling = 100)
    {
        _source = this;
        _color = color;
        _ceiling = ceiling;
        Height = 72;
        Margin = new Thickness(0, 6, 0, 5);
        ClipToBounds = true;
        ToolTip = "最近 60 秒，空白表示缺测。" + (ceiling == 100 ? "纵轴 0–100%。" : "纵轴按样本范围调整。");
    }

    private LoadTrace(LoadTrace source, double height, bool mini) : this(source._color, source._ceiling)
    {
        _source = source;
        Height = height;
        Margin = default;
        _mini = mini;
        Loaded += (_, _) => { source.Changed += InvalidateVisual; InvalidateVisual(); };
        Unloaded += (_, _) => source.Changed -= InvalidateVisual;
    }

    public LoadTrace View(double height, bool mini = true) => new(_source, height, mini);

    internal int SampleCount => _source._samples.Count;

    public void Push(double? value)
    {
        var now = Environment.TickCount64;
        _samples.RemoveAll(p => p.Time < now - 60000);
        _samples.Add((now, value));
        InvalidateVisual();
        Changed?.Invoke();
    }

    public void Reset()
    {
        _samples.Clear();
        InvalidateVisual();
        Changed?.Invoke();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - 6, h = ActualHeight - 8;
        if (w <= 0 || h <= 0) return;
        if (!_mini)
        {
            var guide = new Pen((Brush)FindResource("Stroke"), 1);
            for (int i = 0; i <= 4; i++)
            {
                double y = 4 + Math.Round(i * h / 4) + .5;
                dc.DrawLine(guide, new Point(0, y), new Point(ActualWidth, y));
            }
        }
        var samples = _source._samples;
        if (samples.Count == 0) return;
        long now = _source.AnimationFps == 0 ? samples[^1].Time : Environment.TickCount64;
        double ceiling = _ceiling ?? Math.Max(1, samples.Max(p => p.Value ?? 0) * 1.08);
        var color = _color.Color;
        var fill = new LinearGradientBrush(Color.FromArgb(64, color.R, color.G, color.B),
            Color.FromArgb(3, color.R, color.G, color.B), 90);
        var pen = new Pen(_color, _mini ? 1.45 : 1.9) { LineJoin = PenLineJoin.Round };
        // Transform the retained drawing between real samples. No rendering timer or synthetic frames.
        var translate = new TranslateTransform();
        if (IsVisible && _source.AnimationFps > 0 && SystemParameters.ClientAreaAnimation)
        {
            int duration = _source.IntervalMs;
            var shift = new DoubleAnimation(0, -w * duration / 60000d, TimeSpan.FromMilliseconds(duration));
            Timeline.SetDesiredFrameRate(shift, _source.AnimationFps);
            translate.BeginAnimation(TranslateTransform.XProperty, shift);
        }
        dc.PushTransform(translate);
        var points = new List<Point>();
        long previous = 0;
        foreach (var (time, value) in samples)
        {
            if (value is null || time - previous > _source.IntervalMs * 1.8) DrawSegment();
            if (value is double v) points.Add(new Point(3 + w * (1 - (now - time) / 60000.0),
                4 + h * (1 - Math.Clamp(v / ceiling, 0, 1))));
            previous = time;
        }
        DrawSegment();
        dc.Pop();

        void DrawSegment()
        {
            if (points.Count == 0) return;
            var end = points[^1];
            var path = new StreamGeometry();
            using (var context = path.Open())
            {
                context.BeginFigure(new Point(points[0].X, h + 4), true, false);
                context.LineTo(points[0], false, false);
                context.PolyLineTo(points, true, true);
                context.LineTo(new Point(end.X, h + 4), false, false);
            }
            path.Freeze();
            dc.DrawGeometry(fill, pen, path);
            if (!_mini || points.Count == 1) dc.DrawEllipse(_color, null, end, _mini ? 1.6 : 2.7, _mini ? 1.6 : 2.7);
            points.Clear();
        }
    }
}
