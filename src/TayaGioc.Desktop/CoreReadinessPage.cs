using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void CoreReadinessPage(CoreWorkspace data)
    {
        var report = data.Quality.Interference;
        var known = data.Quality.IdleKnown > 0;
        var intro = Column(Heading("分核基线", "同核两条逻辑处理器各需两次双窗合格"));
        AutomationProperties.SetAutomationId(intro, "CoreReadiness");
        var title = !known ? "缺少工作前计时，无法判定" :
            report.Needed == 0 ? "六个核心都有重复测量" : $"还缺 {report.Needed} 次合格测量";
        intro.Children.Add(Line((Text(title, 20, known && report.Needed == 0 ? Mint : Ink, true), 1),
            (Text(known ? $"{report.Ready} / 6 核达标" : "—", 17, Cyan, true), 0)));
        intro.Children.Add(Note("双窗检查工作前和工作中的干扰。同步另查 PM 缓存和 EMI 时差。合格不代表负压稳定。"));
        Section(Card(intro));

        var list = Column(Heading("按 Windows 核心检查", "单击一行查看该核的测量记录"));
        double[] widths = [1, 1.1, 1.1, 1.1, 1.5, 1.2];
        list.Children.Add(CoreRow(widths, ["核心", "两条 LP", "合格次数", "同步次数", "还缺", "状态"], heading: true));
        foreach (var core in report.Cores)
        {
            var ids = core.Logical;
            var ready = known && core.Needed == 0;
            var tint = !known ? Muted : ready ? Mint : Thermal;
            var row = CoreRow(widths, [$"核心 {core.WindowsCore}", string.Join(" / ", ids),
                known ? string.Join(" / ", core.Qualified) : "—",
                data.Trial.SchemaVersion >= 3 ? string.Join(" / ", core.Synchronized) : "—",
                known ? $"{core.Needed} 次" : "—", !known ? "缺前窗" : ready ? "已达标" : "待补测"], tint);
            ((TextBlock)((Grid)row.Child).Children[^1]).Foreground = tint;
            var button = new Button { Content = row, Padding = new Thickness(0), Height = row.Height + 3,
                Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(button, $"InspectCore{ids[0]}");
            button.Click += (_, _) => SelectCorePulse(core.FirstGap ?? Array.FindIndex(report.Work, w => w.Logical == ids[0]), 1);
            list.Children.Add(button);
        }
        list.Children.Add(Note("左右两个次数分别对应同一行的两条 LP。同一核心的两个线程不能互相补足。"));
        Section(Card(list));

        var issues = Column(Heading("干扰与读取延迟", $"共 {report.Work.Length} 段    ·    原因可能重叠"));
        AutomationProperties.SetAutomationId(issues, "CoreIssues");
        void ActionRow(string label, string value, int? index, int view, string id)
        {
            var button = SmallButton("查看记录");
            button.IsEnabled = index.HasValue;
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => { if (index.HasValue) SelectCorePulse(index.Value, view); };
            var line = Line((Text(label, 13), 1.3), (Text(value, 13, Cyan), 1), (button, 0));
            line.Margin = new Thickness(0, 4, 0, 4);
            issues.Children.Add(line);
        }
        var rows = data.Baseline.Pulses;
        int? First(Func<SingleCoreBaseline.Observation, bool> match) =>
            Array.FindIndex(rows, p => match(p)) is int i && i >= 0 ? i : null;
        ActionRow("其余 LP 合计占用超过 50%", $"{report.OtherBusy} 段", First(p => p.Activity.OtherSumPercent > 50), 1, "InspectOther");
        ActionRow("同核另一线程占用超过 10%", $"{report.SiblingBusy} 段", First(p => p.Activity.SiblingPercent > 10), 1, "InspectSibling");
        ActionRow("PM 缓存冲突    低位 / 高位", $"{report.LowConflicts} / {report.HighConflicts} 段",
            report.Work.FirstOrDefault(w => w.LowCache == false || !w.HighCache)?.Index, 2, "InspectCache");
        ActionRow("工作结束至 EMI 读完    P95", $"{CoreNumber(report.TailP95Ms)} ms", report.WorstTail, 1, "InspectTail");
        issues.Children.Add(Note($"尾延迟超过 10 ms 有 {report.LongTails} / {report.Timed} 段。点击延迟行定位最慢的一段。" +
            "这项统计包含全部设备，不替代逐通道计量。"));
        Section(Card(issues));
        if (data.Trial.SchemaVersion < 4) return;
        var leaders = CoreInterference.Leaders(data.Trial, data.Baseline);
        var background = Column(Heading("同一时段的后台进程", $"工作窗未通过 {report.Work.Length - data.Baseline.LowInterferencePulseCount} 段"));
        AutomationProperties.SetAutomationId(background, "CoreLeaders");
        background.Children.Add(Note("按每段 CPU 时间增量最大的进程统计，同名合并。并列和缺测不计，不能据此判断谁抢占了目标核心。"));
        foreach (var (i, leader) in leaders.Take(5).Index())
        {
            var jump = SmallButton("查看示例");
            AutomationProperties.SetAutomationId(jump, $"ProcessExample{i}");
            jump.Click += (_, _) =>
            {
                SelectCorePulse(leader.Example, 1);
                FrameRoot.UpdateLayout();
                var target = Body.Children.OfType<Border>().Single(b => b.Child is FrameworkElement child &&
                    AutomationProperties.GetAutomationId(child) == "WorkDiagnostics");
                Scroll.ScrollToVerticalOffset(target.TranslatePoint(new Point(), Body).Y);
            };
            var name = Text(leader.Name, 14, Cyan, true);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var line = Line((name, 1.3), (Text($"{leader.Count} 段居首", 13), 1), (jump, 0));
            line.Margin = new Thickness(0, 5, 0, 5);
            background.Children.Add(line);
        }
        if (leaders.Length == 0) background.Children.Add(Note("没有可单独列出的进程。"));
        Section(Card(background));
    }
}
