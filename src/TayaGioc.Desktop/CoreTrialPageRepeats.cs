using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;
using Observation = TayaGioc.Core.SingleCoreBaseline.Observation;
using Summary = TayaGioc.Core.SingleCoreBaseline.Summary;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void CoreRepeats(CoreWorkspace data, Observation p)
    {
        var report = data.Baseline;
        var processor = report.Processors[p.Logical];
        var quality = data.Quality.Pulses[_corePulseIndex];
        var panel = Column(Heading($"LP {p.Logical}    /    各轮干扰",
            $"同胞 LP {p.Activity.Sibling}    ·    忙时以单个 LP 为 100%"));
        AutomationProperties.SetAutomationId(panel, "CoreInterference");
        double[] widths = [-42, 1.2, 1.2, 1, 1, 1, 1, 1.15, 1];
        panel.Children.Add(CoreRow(widths, ["轮次", "前窗合计%", "前窗目标%", "线程%", "目标%", "同胞%", "其余Σ%", "有效 MHz", "双窗"], heading: true));
        foreach (var (i, pulse) in report.Pulses.Index())
        {
            if (pulse.Logical != p.Logical) continue;
            var a = pulse.Activity;
            var q = data.Quality.Pulses[i];
            static string Percent(double? value) => CoreNumber(value, "0.0");
            string state = q.Comparable ? "合格" : q.IdleQuiet == null ? "缺前窗" : "排除";
            var row = CoreRow(widths, [$"第 {pulse.Round + 1} 轮", Percent(q.IdleTotalPercent), Percent(q.IdleTargetPercent),
                Percent(a.ThreadPercent), Percent(a.TargetPercent), Percent(a.SiblingPercent), Percent(a.OtherSumPercent),
                CoreNumber(pulse.Clock.EffectiveMHz, "0.0"), state], q.Comparable ? Mint : Muted);
            if (i == _corePulseIndex) row.Background = Selected;
            panel.Children.Add(row);
        }
        var activity = p.Activity;
        var info = Caption($"第 {p.Round + 1} 轮    /    工作 {p.WorkMs:0.000} ms       边界读取 {activity.BeginMs:0.000} / {activity.FinishMs:0.000} ms       " +
            $"整窗 {p.Clock.WindowMs:0.000} ms       EMI {quality.EnergyWindows} / 6");
        info.Margin = new Thickness(0, 6, 0, 3);
        info.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(info);
        string[] reasons = [.. activity.Exclusions.Append(p.Clock.Reason).Concat(quality.Reasons).OfType<string>().Distinct()];
        var verdict = Text(quality.Comparable ? "工作窗低干扰，前窗与有效频率均通过检查。" : string.Join("    ·    ", reasons),
            13, quality.Comparable ? Mint : Thermal);
        verdict.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(verdict, "CoreQualityReason");
        panel.Children.Add(verdict);
        var lpQuality = data.Quality.Processors[p.Logical];
        string comparison = lpQuality.Repeated
            ? $"有效频率中位数 {CoreNumber(lpQuality.EffectiveMHz.Median, "0.00")} MHz    ·    MAD {CoreNumber(lpQuality.EffectiveMHz.MedianAbsoluteDeviation, "0.00")} MHz"
            : data.Quality.IdleKnown == 0 ? "缺少前窗计时，无法判断双窗复现。" : "不足两次，无法判断双窗复现。";
        panel.Children.Add(Note($"LP {p.Logical}    /    双窗合格 {lpQuality.Comparable} / {processor.All.Count}    ·    {comparison}"));
        var timing = quality.Timing;
        string alignment = timing.Aligned ? "主机端点与缓存通过" : string.Join("、", timing.Reasons);
        panel.Children.Add(Note($"对时    /    {alignment}    ·    空闲 / 工作最大时长差 " +
            $"{CoreNumber(timing.WorstIdleMs)} / {CoreNumber(timing.WorstWorkMs)} ms"));
        if (timing.WaitMs.HasValue)
            panel.Children.Add(Note($"等待 {timing.WaitMs:0} ms    ·    跳过 {timing.SkippedWindows} 个候选窗    ·    工作前后 Tctl " +
                $"{CoreNumber(timing.BeforeC)} / {CoreNumber(timing.AfterC)} °C"));
        Section(Card(panel));
        var trace = data.Quality.Interference.Work[_corePulseIndex];
        var diagnostics = Column(Heading("工作期间的干扰", $"第 {p.Round + 1} 轮    /    LP {p.Logical}"));
        AutomationProperties.SetAutomationId(diagnostics, "WorkDiagnostics");
        var busiest = trace.BusiestOther is int id ? $"LP {id}    {CoreNumber(trace.BusiestPercent, "0.0")}%" :
            activity.OtherSumPercent == 0 ? "无忙时" : "无法判断";
        diagnostics.Children.Add(Note($"除目标和同胞外最忙    {busiest}    ·    其余合计 {CoreNumber(activity.OtherSumPercent, "0.0")}%"));
        diagnostics.Children.Add(Note($"工作结束至首读 {CoreNumber(trace.StartDelayMs)} ms    ·    读取跨度 {CoreNumber(trace.ReadMs)} ms    ·    合计 {CoreNumber(trace.TailMs)} ms"));
        diagnostics.Children.Add(Note($"最慢 EMI 调用    设备 {trace.SlowDevice?.ToString() ?? "—"}    {CoreNumber(trace.SlowCallMs)} ms。调用时间包含调度等待。"));
        if (data.Trial.Pulses[_corePulseIndex].Background is { } sources)
        {
            diagnostics.Children.Add(Note("覆盖工作段的进程 CPU 时间增量    /    最多五项，排除采集进程。无法确定运行在哪条 LP。"));
            double[] sizes = [2, 1, 1, 1];
            diagnostics.Children.Add(CoreRow(sizes, ["进程名", "CPU 时间", "采样跨度", "单条 LP 占比"], heading: true));
            foreach (var source in sources)
            {
                double ms = (source.End - source.Start) * 1000d / data.Trial.TickFrequency;
                double cpu = (source.After100ns - source.Before100ns) / 10000d;
                var row = CoreRow(sizes, [source.Name, $"{cpu:0.0} ms", $"{ms:0} ms", $"{100 * cpu / ms:0.0}%"], Cyan);
                ((TextBlock)((Grid)row.Child).Children[0]).TextTrimming = TextTrimming.CharacterEllipsis;
                diagnostics.Children.Add(row);
            }
            if (sources.Length == 0) diagnostics.Children.Add(Note("未记录可用的正增量。"));
        }
        Section(Card(diagnostics));
        Section(CoreRepeatErrors(lpQuality, data.Trial.SchemaVersion));
        Section(CoreStatistics($"LP {p.Logical}    /    重复统计", processor.All, processor.LowInterference));
        Section(CoreCoverage(data, p));
        Section(CoreStatistics("全部 LP    /    中位数等权", report.All, report.LowInterference, true));
        Section(Note(report.Selection));
    }

    private Border CoreRepeatErrors(CoreProcessorQuality lp, int version)
    {
        var panel = Column(Heading($"LP {lp.Logical}    /    双窗复现误差",
            version == 1 ? "缺少前窗计时" : lp.Repeated ? $"双窗合格 {lp.Comparable}    ·    " +
                (version >= 3 ? $"其中同步 {lp.Synchronized}" : "无独立 PM 起点") : $"还需 {lp.Needed} 次双窗合格测量"));
        AutomationProperties.SetAutomationId(panel, "CoreRepeatErrors");
        double[] widths = [1.55, .6, 1, 1, 1.12];
        panel.Children.Add(CoreRow(widths, ["指标", "有效", "中位数", "MAD", "两两绝对差中位"], heading: true));
        void Add(string name, RepeatMetric metric, double? error, double scale = 1)
        {
            panel.Children.Add(CoreRow(widths, [name, $"{metric.Count}", CoreNumber(metric.Median / scale),
                CoreNumber(metric.MedianAbsoluteDeviation / scale), CoreNumber(error / scale)], Cyan));
        }
        Add("有效频率 MHz", lp.EffectiveMHz, lp.RepeatError.EffectiveMHz);
        Add("工作量 百万次", lp.Iterations, lp.RepeatError.Iterations, 1e6);
        Add("吞吐 百万次/s", lp.MillionIterationsPerSecond, lp.RepeatError.MillionIterationsPerSecond);
        Add("核心能量 J", lp.CoreJoules, lp.RepeatError.CoreJoules);
        panel.Children.Add(Note($"工作前 / 后温度两两绝对差中位数    {CoreNumber(lp.RepeatError.BeforeC)} / {CoreNumber(lp.RepeatError.AfterC)} °C。" +
            "各指标分别计数，少于两次不计算误差。核心能量要求全局 EMI 对应通过。"));
        return Card(panel);
    }

    private Border CoreStatistics(string title, Summary all, Summary low, bool global = false)
    {
        var panel = Column(Heading(title, $"全量 {all.Count}    /    低干扰 {low.Count}    ·    计数单位为{(global ? " LP" : "单次测量")}"));
        double[] widths = [1.95, .58, 1, 1, 1, 1, .86, 1.15];
        panel.Children.Add(CoreRow(widths, ["指标", "有效", "中位数", "最小值", "最大值", "MAD", "低扰数", "低扰中位"], heading: true));
        void Metric(string name, Func<Summary, RepeatMetric> field, Brush color, string format = "0.000")
        {
            var a = field(all);
            var b = field(low);
            string F(double? v) => CoreNumber(v, format);
            var row = CoreRow(widths, [name, $"{a.Count}", F(a.Median), F(a.Minimum), F(a.Maximum),
                F(a.MedianAbsoluteDeviation), $"{b.Count}", F(b.Median)], color);
            string tip = $"低干扰    {name}\n最小值 {F(b.Minimum)}    最大值 {F(b.Maximum)}    MAD {F(b.MedianAbsoluteDeviation)}";
            foreach (TextBlock cell in ((Grid)row.Child).Children) cell.ToolTip = tip;
            panel.Children.Add(row);
        }
        Metric("有效频率 MHz", s => s.EffectiveMHz, Cyan, "0.00");
        Metric("吞吐 百万次/s", s => s.MillionIterationsPerSecond, Cyan, "0.00");
        Metric("核心功率 W", s => s.CoreWatts, Blue);
        Metric("核心能量 J", s => s.CoreJoules, Blue);
        Metric("J / 百万次", s => s.CoreJoulesPerMillionIterations, Blue, "0.00000");
        Metric("d[64] 高减低", s => s.Effect64, Violet, "0.0000");
        Metric("高值复现误差", s => s.RepeatError64, Violet, "0.0000");
        panel.Children.Add(Note("低扰列仅筛工作窗。悬停查看子集极值与 MAD。MAD 为中位绝对偏差，单次留空。核心读数要求全局 EMI 对应通过。"));
        if (!global)
        {
            static string Effect(Summary s) => s.EffectExceedsRepeatError64 switch
                { true => "超过", false => "未超过", _ => "配对不足" };
            panel.Children.Add(Note($"d[64] 高减低中位数与高值两两绝对差中位数对照    /    全量 {Effect(all)}    ·    低干扰 {Effect(low)}。复现误差按有效对数计数。"));
        }
        return Card(panel);
    }

    private Border CoreCoverage(CoreWorkspace data, Observation p)
    {
        var report = data.Baseline;
        var quality = data.Quality;
        var panel = Column(Heading("逐 LP 覆盖", $"工作低干扰 {report.LowInterferencePulseCount} / {report.Pulses.Length}    ·    覆盖 {report.LowInterferenceLogicalCount} LP    ·    双窗合格 {quality.Pulses.Count(q => q.Comparable)} / {report.Pulses.Length}"));
        AutomationProperties.SetAutomationId(panel, "CoreCoverage");
        double[] widths = [-48, .8, .9, .85, .85, 1, 1.1, 1.25, 1.25];
        panel.Children.Add(CoreRow(widths, ["LP", "Win 核", "低干扰", "双窗", "同步", "频率有效", "EMI 窗", "全量 MHz", "双窗 MHz"], heading: true));
        foreach (var lp in data.Mapping.Cores.SelectMany(c => c.Logical))
        {
            var q = quality.Processors[lp];
            var stats = report.Processors[lp];
            var row = CoreRow(widths, [$"LP {lp}", $"{stats.WindowsCore}", $"{q.LowInterference} / {stats.All.Count}",
                quality.IdleKnown == 0 ? "—" : $"{q.Comparable} / {stats.All.Count}", data.Trial.SchemaVersion >= 3 ? $"{q.Synchronized} / {stats.All.Count}" : "—",
                $"{q.ValidClocks} / {stats.All.Count}", $"{q.EnergyWindows} / {6 * stats.All.Count}",
                CoreNumber(stats.All.EffectiveMHz.Median, "0.00"), CoreNumber(q.EffectiveMHz.Median, "0.00")],
                q.Repeated ? Mint : Thermal);
            var button = new Button { Content = row, Padding = new Thickness(0), Height = row.Height + 2,
                Background = p.Logical == lp ? Selected : Brushes.Transparent, BorderBrush = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(button, $"查看 LP {lp} 第 {p.Round + 1} 轮和重复统计");
            AutomationProperties.SetAutomationId(button, $"CoreProcessor{lp}");
            int target = Array.FindIndex(report.Pulses, x => x.Round == p.Round && x.Logical == lp);
            if (target < 0)
            {
                target = Array.FindLastIndex(report.Pulses, x => x.Logical == lp);
                button.ToolTip = "该轮未安排，查看该 LP 的最后一轮";
                AutomationProperties.SetName(button, $"查看 LP {lp} 的最后一轮");
            }
            button.Click += (_, _) => SelectCorePulse(target, 1);
            panel.Children.Add(button);
        }
        static string Votes(SingleCoreBaseline.Votes v) => $"{v.Agree} / {v.Disagree} / {v.Abstain}";
        var a = report.AllResponses;
        var b = report.LowInterferenceResponses;
        panel.Children.Add(Note("选择一行查看同一轮，未安排时查看最后一轮。MHz 列为中位数。" + quality.Selection));
        panel.Children.Add(Note($"排序一致 / 反例 / 未投票    ·    全量    EMI {Votes(a.Emi)}    SMU {Votes(a.Smu)}    ·    低干扰    EMI {Votes(b.Emi)}    SMU {Votes(b.Smu)}"));
        return Card(panel);
    }
}
