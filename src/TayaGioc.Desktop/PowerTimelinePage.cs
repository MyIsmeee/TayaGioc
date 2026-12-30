using System.IO;
using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void TimelinePage(PowerTimeline timeline)
    {
        var plot = new PowerTimelinePlot(timeline, _experimentIndex, Compact);
        var stamp = Text("—", 14, Mint, true);
        var position = Caption("—");
        var stats = new Border();
        var toolbar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        void Add(string title, Action act)
        {
            var b = SmallButton(title);
            b.Margin = new Thickness(5, 0, 0, 0);
            b.Click += (_, _) => { act(); plot.Focus(); };
            toolbar.Children.Add(b);
        }
        Add("全程", () => plot.Zoom(0));
        Add("放大", () => plot.Zoom(.5));
        Add("缩小", () => plot.Zoom(2));
        Add("上一帧", () => plot.Step(-1));
        Add("下一帧", () => plot.Step(1));
        var locate = SmallButton("查看候选");
        locate.Margin = new Thickness(5, 0, 0, 0);
        locate.Click += (_, _) => SelectExperimentView(ExperimentView.Power);
        toolbar.Children.Add(locate);
        var head = Line((Column(stamp, position), 1), (toolbar, 0));
        var guide = Note("单击定位，拖动画面平移，Ctrl + 滚轮缩放。横轴按主机时标排列，各轨道独立缩放，短事件有最小显示宽度。");
        Section(Card(Column(head, plot, guide)));
        Section(Card(stats));

        void Details()
        {
            int index = timeline.NearestFrame(plot.CursorTick);
            _experimentIndex = index;
            var pm = _experiment!.Frames[index].Source;
            double Ms(long ticks) => timeline.Milliseconds(ticks);
            long cursor = plot.CursorTick;
            stamp.Text = $"游标   {Ms(cursor - timeline.Origin) / 1000:0.000000} s     ·     最近 PM  #{index}";
            position.Text = $"距请求  {Ms(cursor - pm.PmStartTick):+0.000;-0.000;0} ms    /    可见  {Ms(plot.Last - plot.First) / 1000:0.000} s";
            var rows = new StackPanel();
            long covered = timeline.Coverage(plot.First, plot.Last, "Before", "After", "Interval", "Bracket");
            long load = timeline.Coverage(plot.First, plot.Last, "Worker");
            rows.Children.Add(Heading("可见区间", $"CCX 去重覆盖   {Ms(covered) / 1000:0.000} s" +
                (load > 0 ? $"      负载并集   {Ms(load) / 1000:0.000} s" : "")));
            if (timeline.EmiFrames.Count > 0)
            {
                var hit = timeline.Spans.FirstOrDefault(s => s.Kind == "EMI" && s.Start <= cursor && cursor < s.End);
                int round = plot.SelectedRound ?? hit?.Round ?? -1;
                if (round < 0) rows.Children.Add(Note("游标处无 EMI 区间。单击轨道上的色块或标记查看该轮计数。"));
                else
                {
                    var frame = timeline.EmiFrames[round];
                    double offset = Ms(frame.Readings.Max(r => r.EndQpc) - cursor);
                    rows.Children.Add(Text($"选中 EMI 区间    ·    第 {frame.Sequence} 轮    ·    轮末距游标 {offset:+0.000;-0.000;0} ms", 13, Mint));
                    rows.Children.Add(EnergyTable(timeline.EmiIntervals[round], timeline.Frequency));
                }
                foreach (var failure in timeline.EmiFrames.SelectMany(f => f.Readings)
                    .Where(r => r.EndQpc == 0).Select(r => r.Reason).OfType<string>().Distinct())
                    rows.Children.Add(Note(failure));
                rows.Children.Add(Note(timeline.EmiFrames.Select(f => f.Reason).FirstOrDefault(s => s != null)
                    ?? "EMI 横向范围取两次主机读取结束时刻，均功率按设备自身时间差计算。最近 PM 仅用于定位。"));
            }
            else rows.Children.Add(Note("该报告未记录 Windows EMI。时间轴保留可用的 PM 和 CCX 时段。"));
            if (timeline.EmiFailure != null) rows.Children.Add(Note(timeline.EmiFailure));
            stats.Child = rows;
        }
        plot.Changed += Details;
        Details();
    }

    internal void VerifyTimeline(Action<string, bool> render)
    {
        if (_timeline == null || _experiment == null || !NoLiveData)
            throw new InvalidDataException("未能载入离线实验时间轴。");
        PreviewAppearance("dark", false);
        SelectExperimentView(ExperimentView.Timeline);
        var plot = ((StackPanel)((Border)Body.Children[0]).Child).Children.OfType<PowerTimelinePlot>().Single();
        plot.Seek(_experiment.Frames[8].Source.PmStartTick);
        if (_experimentIndex != 8) throw new InvalidDataException("时间轴与候选帧选择不同步。");
        render("timeline", false);
        PreviewAppearance("light", true);
        AppearanceBar.Visibility = Visibility.Collapsed;
        plot = ((StackPanel)((Border)Body.Children[0]).Child).Children.OfType<PowerTimelinePlot>().Single();
        plot.Zoom(.125);
        plot.Step(1);
        if (_experimentIndex != 9 || plot.First < _timeline.Origin || plot.Last > _timeline.End ||
            plot.Last - plot.First >= _timeline.End - _timeline.Origin)
            throw new InvalidDataException("时间轴缩放或键盘定位越界。");
        render("timeline-zoom", true);
    }
}
