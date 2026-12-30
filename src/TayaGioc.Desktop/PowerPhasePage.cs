using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void PhasePage(PowerPhases.Review phase)
    {
        var edges = phase.Predictions.Where(p => p.Role is "rise" or "fall").ToArray();
        var peak = phase.Pairs.Where(p => p.Index == 64).ToArray();
        var top = Column(Heading($"组 {edges[0].Group}    /    d[277] − d[26]", "1200 ms 网格    ·    固定 τ 94.3574 ms"));
        FrameworkElement MetricLabel(string title, double? number, Brush brush) =>
            Column(Caption(title), Text(ExperimentValue(number), 20, brush, true));
        var band = Line((MetricLabel("升降沿 MAE  ·  零差", edges.Average(p => p.ZeroAE), Muted), 1),
            (MetricLabel("纯延迟", edges.Average(p => p.ShiftAE), Violet), 1),
            (MetricLabel("一阶低通", edges.Average(p => p.LowpassAE), Cyan), 1),
            (Column(Caption("有效升降沿"), Text($"{edges.Count(p => p.Gap != null)} / 4", 20, Mint, true)), 1));
        band.Margin = new Thickness(0, 0, 0, 11);
        top.Children.Add(band);

        Grid Cells(string[] labels, bool header, int highlight = -1)
        {
            var row = Line([.. labels.Select((value, i) =>
            {
                var text = Text(value, header ? 12 : 13, header ? Muted : i == highlight ? Mint : Ink, i == highlight);
                text.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
                text.ToolTip = value;
                return ((UIElement)text, i == 0 ? 1.12 : 1d);
            })]);
            row.Margin = new Thickness(8, 0, 8, 0);
            row.Height = Compact ? 25 : 29;
            return row;
        }
        Button Jump(int frame, ExperimentView view, string[] labels, string tip, double? a, double? b)
        {
            var row = Cells(labels, false, a < b ? labels.Length - 2 : b < a ? labels.Length - 1 : -1);
            var button = new Button { Content = row, ToolTip = tip, Height = row.Height + 2,
                Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = frame == _experimentIndex ? Selected : Brushes.Transparent, BorderBrush = Brushes.Transparent };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) =>
            {
                _experimentIndex = frame;
                SelectExperimentView(view);
            };
            return button;
        }
        static string V(double? x) => ExperimentValue(x);
        top.Children.Add(Cells(["帧 / 阶段", "计划 ms", "实际 ms", "差值", "纯延迟", "低通", "延迟误差", "低通误差"], true));
        foreach (var p in phase.Predictions)
        {
            string role = p.Role switch { "rise" => "上升", "fall" => "下降", "high" => "高位", _ => "恢复" };
            int planned = p.TargetMs + (p.Role is "high" or "recovery" ? 1200 : 0);
            top.Children.Add(Jump(p.Frame, ExperimentView.Difference, [$"#{p.Frame}  {role}", planned.ToString(), $"{p.ElapsedMs:0.00}",
                V(p.Gap), V(p.Shift), V(p.Lowpass), V(p.ShiftAE), V(p.LowpassAE)],
                p.Reason ?? $"定位到帧 #{p.Frame}    /    计数间隔 {p.IntervalMs:0.000} ms", p.ShiftAE, p.LowpassAE));
        }
        top.Children.Add(Note("实际时长从两线程均完成切换算至请求开始。高位和恢复仅作辅助核对。绿色标出较小的绝对误差。单击行查看原始帧。"));
        Section(Card(top));

        var bottom = Column(Heading("中途请求    /    d[64] 峰值候选",
            "早晚双差   " + V(peak[0].Effect - peak[1].Effect)));
        bottom.Children.Add(Cells(["脉冲位置", "中读", "终点 R", "终点 S", "S − R", "峰值误差", "均值误差"], true));
        foreach (var p in peak)
        {
            string label = p.Phase == "E" ? "早峰" : "晚峰";
            bottom.Children.Add(Jump(p.OmittedFrame, ExperimentView.Power, [$"{label}  #{p.OmittedFrame}", V(p.Middle), V(p.End), V(p.Omitted),
                V(p.Effect), V(p.PeakAE), V(p.AverageAE)], p.Reason ??
                $"中读 #{p.MiddleFrame}，实读终点 #{p.EndFrame}，定位到省读终点 #{p.OmittedFrame}", p.PeakAE, p.AverageAE));
        }
        bottom.Children.Add(Note($"R 中途请求 PM，S 只读计数。两半 CCX 均功率各相差不超过 2 W 的配对有 {peak.Count(p => p.Matched)} / 2。单组不能确认滤波或读清机制。"));
        Section(Card(bottom));
    }

    internal async Task VerifyPhaseAsync(string probe, string phase, Action<string, bool> render)
    {
        await LoadExperimentAsync(probe, phase);
        if (_edc != null)
        {
            await VerifyEdcAsync(probe, render);
            return;
        }
        if (_phase is not { Predictions.Count: 8, Pairs.Count: 6 } review ||
            _experiment == null || !NoLiveData || !ExportAnalysis.IsEnabled || _experimentView != ExperimentView.Phase)
            throw new InvalidDataException("未能关联原始 v2 报告与相位文件。");
        render("phase", false);
        PreviewAppearance("light", true);
        AppearanceBar.Visibility = Visibility.Collapsed;
        render("phase-compact", true);
        // A probe cannot be used as its own sidecar. Keep the validated session on import failure.
        await LoadExperimentAsync(null, probe);
        if (_phase != review || Notice.Visibility != Visibility.Visible) throw new InvalidDataException("Invalid phase import.");
        Warn("");
        void ClickFirst(int section)
        {
            var stack = (StackPanel)((Border)Body.Children[section]).Child;
            stack.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        ClickFirst(0);
        if (_experimentIndex != review.Predictions[0].Frame || _experimentView != ExperimentView.Difference)
            throw new InvalidDataException("相位预测未能定位到对应差值。");
        render("phase-frame", false);
        SelectExperimentView(ExperimentView.Phase);
        ClickFirst(1);
        if (_experimentIndex != review.Pairs.First(p => p.Index == 64).OmittedFrame || _experimentView != ExperimentView.Power)
            throw new InvalidDataException("峰值配对未能定位到省读终点。");
        render("phase-peak", true);
        VerifyTimeline(render);
        LoadSample();
        if (_phase != null || !NoLiveData) throw new InvalidDataException("Phase state survived a source change.");
    }
}
