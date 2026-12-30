using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void EdcPage(EdcAnalysis.Review review)
    {
        var run = review.Run;
        var rows = _experiment!.Frames;
        var lag = run.LagMs;
        bool early = lag > 1600;
        var changed = run.Slots.Where(s => s.PriorMatchesPrevious == false).Select(s => s.Slot).ToArray();
        var head = Column(Heading($"组 {run.Group}    /    重复脉冲与中途请求",
            $"{(early ? "早峰" : "晚峰")}    ·    停止至终点 {lag} ms"));
        var methods = new Dictionary<string, string> { ["S"] = "空等", ["C"] = "读取缓存", ["R"] = "请求新表", ["D"] = "重复请求" };
        Grid Cells(string[] fields, bool header = false)
        {
            var row = Line([.. fields.Select((text, i) =>
            {
                var cell = Text(text, header ? 12 : 13, header ? Muted : i == 0 ? Mint : Ink, !header && i == 0);
                cell.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
                if (header) cell.ToolTip = text;
                return ((UIElement)cell, i == 0 ? 1.3 : 1.0);
            })]);
            row.Height = Compact ? 25 : 29;
            row.Margin = new Thickness(7, 0, 7, 0);
            return row;
        }
        Button Jump(string[] fields, int frame, string tip)
        {
            var row = Cells(fields);
            var button = new Button { Content = row, Height = row.Height + 2, Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = tip,
                Background = _experimentIndex == frame ? Selected : Brushes.Transparent, BorderBrush = Brushes.Transparent };
            button.Click += (_, _) =>
            {
                _experimentIndex = frame;
                SelectExperimentView(ExperimentView.Power);
            };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            return button;
        }

        head.Children.Add(Cells(["中点动作", "起点 d[64]", "中点 d[64]", "终点 d[64]", "实际间隔 ms", "终点帧"], true));
        Dictionary<string, double> loaded = [];
        for (int i = 0; i < 4; i++)
        {
            var start = run.Slots[3 + 4 * i];
            var mid = run.Slots[4 + 4 * i];
            var end = run.Slots[5 + 4 * i];
            int frame = end.Frame!.Value;
            double elapsed = (end.Q - run.Pulses[i].StopTicks.Max()) * 1000d / run.Probe.TickFrequency;
            if (mid.Frame is int m) loaded[mid.Kind] = rows[early ? m : frame].D64!.Value;
            string middle = mid.Frame is int index ? ExperimentValue(rows[index].D64) : "无新帧";
            head.Children.Add(Jump([$"{mid.Kind}   {methods[mid.Kind]}", ExperimentValue(rows[start.Frame!.Value].D64),
                middle, ExperimentValue(rows[frame].D64), $"{elapsed:0.000}", $"#{frame}"], frame,
                $"查看 {mid.Kind} 终点 #{frame}，中点" + (mid.Frame is int f ? $" #{f}" : "不请求新表")));
        }
        head.Children.Add(Note($"R、D 有载半程的 d[64] 相差 {Math.Abs(loaded["R"] - loaded["D"]):0.0000}。" +
            (changed.Length == 0 ? "16 份可比副本均一致。" :
                $"槽 {string.Join("、", changed)} 的旧副本变化，不能用于确认性判断。") +
            "单组不能判定硬件读清或保持时间。"));
        Section(Card(head));

        var body = Column(Heading("未定名候选与 CCX 区间", "单击行查看原始帧    ·    CCX 单位 W"));
        body.Children.Add(Cells(["索引", "d[220]", "d[278]", "d[26]", "CCX", "请求间 ms"], true));
        foreach (var f in rows)
        {
            var extra = run.Probe.ExtraWords[f.Index];
            string Word(int i) => ExperimentValue(extra.Decode(i).Value);
            body.Children.Add(Jump([$"#{f.Index}", Word(220), Word(278), ExperimentValue(f.D26),
                ExperimentValue(f.IntervalWatts), ExperimentValue(f.IntervalMs)], f.Index,
                $"帧 #{f.Index}   d[220] 0x{extra.D220:X8} {extra.Decode(220).Reason}    d[278] 0x{extra.D278:X8} {extra.Decode(278).Reason}"));
        }
        Section(Card(body));
        Section(Note("请求间隔取上次实读后至本次实读前的能量计数时标，空等与仅看缓存都不切开此窗口。"));
    }

    private async Task VerifyEdcAsync(string probe, Action<string, bool> render)
    {
        var review = _edc ?? throw new InvalidDataException("未关联 EDC 记录。");
        if (_timeline?.Spans.Count(s => s.Kind == "Update") != 16 ||
            _timeline.Spans.Count(s => s.Kind == "Cache") != 1 || _timeline.Spans.Count(s => s.Kind == "Sham") != 1 ||
            !NoLiveData) throw new InvalidDataException("EDC 轨道数量错误。");
        render("edc", false);
        await LoadExperimentAsync(null, probe);
        if (_edc != review || Notice.Visibility != Visibility.Visible) throw new InvalidDataException("EDC 错配未保留旧会话。");
        Warn("");
        PreviewAppearance("light", true);
        AppearanceBar.Visibility = Visibility.Collapsed;
        render("edc-compact", true);
        var arm = (StackPanel)((Border)Body.Children[0]).Child;
        arm.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (_experimentIndex != review.Run.Slots[5].Frame || _experimentView != ExperimentView.Power)
            throw new InvalidDataException("EDC 终点定位异常。");
        render("edc-endpoint", false);
        VerifyTimeline(render);
        LoadSample();
        if (_edc != null || _timeline != null || !NoLiveData) throw new InvalidDataException("EDC 会话未结束。");
    }
}
