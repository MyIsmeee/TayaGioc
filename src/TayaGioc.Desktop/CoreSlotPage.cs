using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private bool _slotScaled;
    private int _slotPartition;
    private (int Window, int Core)? _slotFocus;

    private void CoreSlotPage(CoreWorkspace data)
    {
        if (data.Slots is not { } report)
        {
            Section(Card(Column(Heading("六槽对照不可用"), Note(data.SlotReason ?? "缺少槽位读数。"),
                CoreJump("返回矩阵", "CoreBack", 0))));
            return;
        }
        CoreSlotSummary[] sets = [report.All, report.Training, report.Check, report.Low!, report.High!];
        string[] labels = ["全部", "前两轮", "第三轮", "空闲窗", "工作窗"];
        var choices = new WrapPanel();
        foreach (var (i, name) in labels.Index())
        {
            var button = SmallButton(name, i == _slotPartition);
            button.Margin = new Thickness(0, 0, 5, 0);
            AutomationProperties.SetAutomationId(button, $"CoreSet{i}");
            button.Click += (_, _) => { _slotPartition = i; Navigate(0); };
            choices.Children.Add(button);
        }
        var scale = SmallButton("× 0.98304", _slotScaled);
        AutomationProperties.SetAutomationId(scale, "CoreScale");
        scale.ToolTip = "切换原值与 15 µJ 假设，仅缩放 PM 候选值";
        scale.Click += (_, _) => { _slotScaled = !_slotScaled; Navigate(0); };
        var selected = sets[_slotPartition];
        var fit = _slotScaled ? selected.Scaled : selected.Direct;
        var panel = Column(Line((choices, 1), (scale, 0)));
        var title = Heading(_slotScaled ? "平均绝对差    /    缩放候选" : "平均绝对差    /    原值",
            $"有效窗 {selected.Used} / {selected.Total}    ·    720 种排列");
        title.Margin = new Thickness(0, 14, 0, 5);
        panel.Children.Add(title);
        AutomationProperties.SetAutomationId(panel, "CoreSlotMatrix");
        if (fit == null) panel.Children.Add(Note("本分区没有六项完整且通过时标、缓存检查的窗口。"));
        else
        {
            double[] widths = [-58, 1, 1, 1, 1, 1, 1, -74];
            panel.Children.Add(CoreRow(widths, ["EMI", "d[302]", "d[303]", "d[304]", "d[305]", "d[306]", "d[307]", "单核最小"], heading: true));
            foreach (var channel in fit.ByCore)
            {
                var order = fit.BestSlots.Length == 6 ? fit.BestSlots[channel.Core] : (int?)null;
                var row = CoreRow(widths, [$"E{channel.Core}", .. channel.MaeBySlot.Select(x => CoreNumber(x, "0.0000")),
                    channel.BestSlot is int best ? $"S{best}" : "并列"], Blue);
                if (order.HasValue)
                {
                    var cell = (TextBlock)((Grid)row.Child).Children[order.Value];
                    cell.Background = Selected;
                    cell.Foreground = Mint;
                    cell.FontWeight = FontWeights.SemiBold;
                }
                panel.Children.Add(row);
            }
            string winner = fit.Ties == 1 ? string.Join("  ", fit.BestSlots) : $"并列 {fit.Ties} 种";
            panel.Children.Add(Note($"全局最优槽序    {winner}       误差 {CoreNumber(fit.BestMae, "0.00000")}    ·    次名 {CoreNumber(fit.RunnerUpMae, "0.00000")}"));
            panel.Children.Add(Note("高亮为全局唯一最优排列。最右列允许各通道独立选择。S1–S6 顺次对应 d[302]–d[307]。"));
        }
        Section(Card(panel));
        string State(bool? passed) => passed switch { true => "复现", false => "未复现", _ => "未定" };
        var results = Column(Heading("前两轮选序    /    第三轮复核", "固定顺序 E0–E5 对 S1–S6"));
        double[] metrics = [1.4, 1.3, 1.3, 1.3, 1.1];
        results.Children.Add(CoreRow(metrics, ["候选", "前两轮最优", "第三轮沿用", "第三轮最优", "唯一最优"], heading: true));
        void Add(string name, CoreSlotFit? train, CoreSlotFit? check)
        {
            results.Children.Add(CoreRow(metrics, [name, CoreNumber(train?.BestMae, "0.00000"),
                CoreNumber(check?.TrainingMae, "0.00000"), CoreNumber(check?.BestMae, "0.00000"),
                State(check?.TrainingWins)], Violet));
        }
        Add("原值", report.Training.Direct, report.Check.Direct);
        Add("× 0.98304", report.Training.Scaled, report.Check.Scaled);
        results.Children.Add(Note($"{labels[_slotPartition]}    /    固定顺序缩放后误差减小 {selected.Improved} 项，增大 {selected.Worsened} 项，持平 {selected.Unchanged} 项。"));
        if (selected.WorstRegression is { } example)
        {
            var w = report.Windows[example.Window];
            var jump = SmallButton($"最大反例    LP {w.Logical}    第 {w.Round + 1} 轮    E{example.Core}    {(w.Phase == "Low" ? "空闲" : "工作")}窗    →    查看原码");
            AutomationProperties.SetAutomationId(jump, "CoreWorst");
            jump.HorizontalAlignment = HorizontalAlignment.Left;
            jump.Margin = new Thickness(0, 8, 0, 5);
            jump.Click += (_, _) =>
            {
                SelectCorePulse(example.Window / 2, 2, (example.Window, example.Core));
                FrameRoot.UpdateLayout();
                var target = Body.Children.OfType<Border>().Single(b => b.Tag is int n && n == example.Window);
                Scroll.ScrollToVerticalOffset(target.TranslatePoint(new Point(), Body).Y);
            };
            results.Children.Add(jump);
        }
        Section(Card(results));
        Section(Note(report.Scope));
    }
}
