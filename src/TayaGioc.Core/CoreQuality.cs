namespace TayaGioc.Core;

public sealed record CorePulseQuality(int Index, int Logical, int Round, double? IdleTotalPercent,
    double? IdleTargetPercent, double? IdleSiblingPercent, bool? IdleQuiet, bool Comparable,
    int EnergyWindows, int IdleEnergyWindows, string[] Reasons);

public sealed record CoreProcessorQuality(int Logical, int LowInterference, int Comparable, int ValidClocks,
    int EnergyWindows, RepeatMetric EffectiveMHz, RepeatMetric MillionIterationsPerSecond)
{
    public bool Repeated => Comparable >= 2;
}

public sealed record CoreQualityReport(CorePulseQuality[] Pulses, CoreProcessorQuality[] Processors)
{
    public int IdleKnown => Pulses.Count(p => p.IdleQuiet.HasValue);
    public int IdleQuiet => Pulses.Count(p => p.IdleQuiet == true);
    public int Comparable => Pulses.Count(p => p.Comparable);
    public int RepeatedProcessors => Processors.Count(p => p.Repeated);
    public string Selection => "前窗要求每条 LP 计时覆盖 95%–105%，12 条 LP 忙时合计≤50%，目标和同胞各≤10%。" +
        "双窗合格还需要工作窗低干扰且有效频率可用。EMI 窗口完整性另计。未采集前窗时保留未知。";
    public string Scope => "同一 LP 至少两次合格才有重复样本。筛查不改变全量投票，不能推断稳定性或频率余量。";
}

public static class CoreQuality
{
    public static CoreQualityReport Analyze(CoreTrial trial) => Analyze(trial, out _);

    public static CoreQualityReport Analyze(CoreTrial trial, out SingleCoreBaseline.Report baseline)
    {
        var report = baseline = SingleCoreBaseline.Analyze(trial);
        var pulses = report.Pulses.Select((p, i) =>
        {
            List<string> reasons = [];
            double? sum = null, target = null, sibling = null;
            bool? quiet = null;
            if (trial.Pulses[i].IdleWindow is { } idle)
            {
                double ms = (idle.End - idle.Start) * 1000d / trial.TickFrequency;
                sum = 0;
                foreach (var (lp, a) in idle.Before.Index())
                {
                    var b = idle.After[lp];
                    double? busy = SingleCoreBaseline.Busy(a, b, ms, out string? error);
                    if (error != null) reasons.Add($"前窗 LP {lp} {error}");
                    if (lp == p.Logical) target = busy;
                    if (lp == p.Activity.Sibling) sibling = busy;
                    sum += busy;
                }
                if (sum > 50) reasons.Add("前窗合计忙时超过 50%");
                if (target > 10) reasons.Add("前窗目标 LP 忙时超过 10%");
                if (sibling > 10) reasons.Add("前窗同胞忙时超过 10%");
                if (sum.HasValue) quiet = reasons.Count == 0;
            }
            else reasons.Add("缺少前窗逐 LP 时间记录");
            reasons.AddRange(p.Activity.Exclusions);
            if (p.Clock.Reason != null) reasons.Add(p.Clock.Reason);
            return new CorePulseQuality(i, p.Logical, p.Round, sum, target, sibling, quiet, reasons.Count == 0,
                p.Channels.Count(c => c.Work.Joules.HasValue), p.Channels.Count(c => c.Idle.Joules.HasValue),
                reasons.ToArray());
        }).ToArray();
        return new(pulses, report.Processors.Select(p =>
        {
            var rows = pulses.Where(q => q.Logical == p.Logical && q.Comparable)
                .Select(q => report.Pulses[q.Index]).ToArray();
            return new CoreProcessorQuality(p.Logical, p.LowInterference.Count, rows.Length,
                p.All.EffectiveMHz.Count, p.Channels.Sum(c => c.All.Joules.Count),
                RepeatMetric.Measure(rows.Select(q => q.Clock.EffectiveMHz)),
                RepeatMetric.Measure(rows.Select(q => (double?)q.MillionIterationsPerSecond)));
        }).ToArray());
    }
}
