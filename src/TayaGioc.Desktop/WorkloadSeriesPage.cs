using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void WorkloadSeriesPage(MetricHistory.Replay replay, StackPanel tabs)
    {
        Section(tabs);
        int count = _series.Runs.Count;
        bool room = count < WorkloadSeries.MaxRuns;
        Button Command(string label, string tip, bool enabled, Action run)
        {
            var button = SmallButton(label);
            button.ToolTip = tip;
            button.IsEnabled = enabled && !SeriesBusy;
            ToolTipService.SetShowOnDisabled(button, true);
            button.Click += (_, _) => run();
            return button;
        }
        var current = Command("当前 CSV", $"选择与当前 {replay.Count} 帧记录对应的负载结果 JSON，可多选，再选择一份同期配置快照。",
            room, async () => await PickSeriesAsync(false));
        var other = Command("其他 CSV", "从另一份 CSV 加入一批结果和对应快照，保留当前回放。",
            room, async () => await PickSeriesAsync(true));
        Button Add(string side, WorkloadRun? run, bool reference) =>
            Command("加入 " + side, $"请先在「负载结果」中为 {side} 关联快照，再加入本组。",
                room && !WorkloadBusy && run?.Configuration != null, async () => await AddWorkloadToSeriesAsync(reference));
        var clear = Command("清空", "移除本组全部测量，保留原始文件及负载结果 A、B。", count > 0, ClearSeries);
        var export = Command("导出摘要", "将本组测量摘要保存为 JSON。", count > 0, async () => await SaveSeriesAsync());
        var status = Caption(SeriesBusy ? "处理中…" : (_verifying ? "模拟负载    " : "") + $"{count} / {WorkloadSeries.MaxRuns} 次");
        status.TextAlignment = TextAlignment.Right;
        status.Margin = new Thickness(0, 0, 12, 0);
        Section(Line((current, 0), (new Border(), -6), (other, 0), (new Border(), -16),
            (Add("A", _workloadA, true), 0), (new Border(), -6), (Add("B", _workloadB, false), 0),
            (status, 1), (clear, 0), (new Border(), -6), (export, 0)));
        if (_seriesError.Length > 0)
        {
            var error = Text(_seriesError, 13, Thermal);
            error.TextWrapping = TextWrapping.Wrap;
            Section(error);
        }
        if (count == 0)
        {
            static Grid Step(string title, string detail)
            {
                var row = Line((Text(title, 13, Mint, true), -100), (Note(detail), 1));
                row.Margin = new Thickness(0, 4, 0, 4);
                return row;
            }
            Section(Card(Column(Heading("查看多次运行的耗时、吞吐率与单位能耗", "外部结果  ·  离线统计"),
                Step("准备结果", "在「负载结果」导出模板。为每次运行填写实际时段、负载条件和完成量，每次保存一份 JSON。"),
                Step("批量导入", "单击「当前 CSV」，选择该记录对应的一份或多份结果，再选择同期配置快照。其他记录用「其他 CSV」分批加入。"),
                Step("加入单次", "已在「负载结果」关联快照的运行，可直接用「加入 A」或「加入 B」加入本组。"),
                Step("核对条件", "同组各次运行的配置、平台标识、负载、版本、工况、完成量及单位须一致，时段不能重叠。"))));
            return;
        }
        var first = _series.Runs[0].Result;
        Section(SeriesSummary(first));
        Section(SeriesDetails(first.Unit));
    }

    private static TextBlock SparsePowerNote()
    {
        var note = Text("时段内有效功耗不足 2 个采样时刻的记录依赖边界插值，短任务的能耗误差可能较大。", 12, Thermal);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 4, 0, 0);
        return note;
    }

    private static TextBlock SeriesValue(double? value, Brush tint)
    {
        if (value is not double number) return WorkloadCell("—", Muted);
        string format = number is > 0 and < .001 or >= 1e6 ? "G4" : "0.###";
        return WorkloadCell(number.ToString(format), tint, number.ToString("R"));
    }

    private Border SeriesSummary(WorkloadResult first)
    {
        var title = Text($"{first.Workload}    ·    {first.Version}", 15, Ink, true);
        var amount = WorkloadCell($"每次完成    {first.Completed:G29} {first.Unit}", Mint);
        title.TextWrapping = amount.TextWrapping = TextWrapping.Wrap;
        var conditions = Caption($"平台    {first.Platform}      ·      工况    {first.Scenario}");
        conditions.TextWrapping = TextWrapping.Wrap;
        conditions.Margin = new Thickness(0, 3, 0, 5);
        var panel = Column(Line((title, 1.6), (amount, 1)), conditions);
        static Grid Cells(TextBlock label, TextBlock count, TextBlock median, TextBlock min, TextBlock max, TextBlock mad) =>
            Line((label, 1.45), (count, -66), (median, 1), (min, 1), (max, 1), (mad, 1));
        var header = Cells(Caption("指标"), WorkloadCell("有效次数", Muted), WorkloadCell("中位数", Mint),
            WorkloadCell("最小值", Muted), WorkloadCell("最大值", Muted), WorkloadCell("MAD", Muted));
        header.Height = 25;
        panel.Children.Add(header);
        void Metric(string label, RepeatMetric metric)
        {
            var name = Text(label, 13, Ink, true);
            name.TextWrapping = TextWrapping.Wrap;
            var cells = Cells(name, WorkloadCell(metric.Count.ToString(), Muted), SeriesValue(metric.Median, Mint),
                SeriesValue(metric.Minimum, Ink), SeriesValue(metric.Maximum, Ink), SeriesValue(metric.MedianAbsoluteDeviation, Blue));
            panel.Children.Add(new Border { Child = cells, MinHeight = Compact ? 23 : 27,
                BorderBrush = Divider, BorderThickness = new Thickness(0, 1, 0, 0) });
        }
        Metric("耗时  s", _series.Duration);
        Metric($"吞吐率  {first.Unit}/s", _series.Throughput);
        Metric($"单位能耗  J/{first.Unit}", _series.JoulesPerUnit);
        var help = Caption("MAD 对各次读数与中位数的绝对差取中位数，单次留空。功耗完整覆盖才计算单位能耗。");
        help.TextWrapping = TextWrapping.Wrap;
        help.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(help);
        if (_series.Runs.Any(r => r.SparsePower)) panel.Children.Add(SparsePowerNote());
        var card = Card(panel);
        card.Padding = new Thickness(14, 9, 14, 9);
        return card;
    }

    private Border SeriesDetails(string unit)
    {
        static Grid Cells(TextBlock time, TextBlock duration, TextBlock rate, TextBlock coverage, TextBlock energy, UIElement action) =>
            Line((time, -170), (duration, 1), (rate, 1.1), (coverage, 1.25), (energy, 1.15), (new Border(), -12), (action, -50));
        var header = Cells(Caption("开始时间  UTC  ·  悬停看来源"), WorkloadCell("耗时  s", Muted), WorkloadCell($"吞吐率  {unit}/s", Muted),
            WorkloadCell("封装功耗覆盖", Muted), WorkloadCell($"单位能耗  J/{unit}", Muted), new Border());
        header.Height = 28;
        var panel = Column(header);
        for (int i = 0; i < _series.Runs.Count; i++)
        {
            int index = i;
            var run = _series.Runs[i];
            var result = run.Result;
            var time = Text($"{result.Start.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff}", 12, Ink);
            time.FontFamily = MonoFace;
            time.ToolTip = new TextBlock { Style = null, TextWrapping = TextWrapping.Wrap, MaxWidth = 400,
                Text = $"开始    {result.Start:O}\n结束    {result.End:O}\nCSV SHA-256\n{result.CsvSha256}" +
                    $"\n快照 SHA-256\n{run.SnapshotSha256 ?? "—"}" };
            string state = run.EnergyJoules == null ? "无连续值" : run.JoulesPerUnit == null ? "部分" : "完整";
            var coverage = WorkloadCell($"{state} · {run.PowerSampleTimes} 点",
                run.JoulesPerUnit == null || run.SparsePower ? Thermal : Muted,
                $"覆盖 {run.CoveredSeconds:R} s，共 {run.Seconds:R} s。时段内有 {run.PowerSampleTimes} 个不同的有效功耗采样时刻。");
            var remove = SmallButton("移除");
            remove.IsEnabled = !SeriesBusy;
            remove.Height = 24;
            remove.Padding = new Thickness(4, 0, 4, 0);
            remove.ToolTip = $"从本组移除第 {i + 1} 次测量，保留原始文件。";
            remove.Click += (_, _) => RemoveSeriesRun(index);
            panel.Children.Add(Row(Cells(time, SeriesValue(run.Seconds, Ink), SeriesValue(run.Throughput, Ink),
                coverage, SeriesValue(run.JoulesPerUnit, Ink), remove), Compact ? 29 : 33));
        }
        var card = Card(panel);
        card.Padding = new Thickness(14, 5, 14, 6);
        return card;
    }
}
