namespace TayaGioc.Core;

public sealed record CorePulseQuality(int Index, int Logical, int Round, double? IdleTotalPercent,
    double? IdleTargetPercent, double? IdleSiblingPercent, bool? IdleQuiet, bool Comparable,
    int EnergyWindows, int IdleEnergyWindows, string[] Reasons, CoreWindowSync Timing)
{
    public bool Synchronized => Comparable && Timing.Aligned;
}

public sealed record CoreProcessorQuality(int Logical, int LowInterference, int Comparable, int ValidClocks,
    int EnergyWindows, RepeatMetric EffectiveMHz, RepeatMetric MillionIterationsPerSecond,
    RepeatMetric Iterations, RepeatMetric CoreJoules, CoreRepeatError RepeatError, int Synchronized)
{
    public bool Repeated => Comparable >= 2;
    public int Needed => Math.Max(0, 2 - Comparable);
}

public sealed record CoreQualityReport(CorePulseQuality[] Pulses, CoreProcessorQuality[] Processors,
    CoreInterference Interference)
{
    public int IdleKnown => Pulses.Count(p => p.IdleQuiet.HasValue);
    public int IdleQuiet => Pulses.Count(p => p.IdleQuiet == true);
    public int Comparable => Pulses.Count(p => p.Comparable);
    public int RepeatedProcessors => Processors.Count(p => p.Repeated);
    public int Synchronized => Pulses.Count(p => p.Synchronized);
    public int RepeatedSynchronized => Processors.Count(p => p.Synchronized >= 2);
    public string Selection => "前窗要求每条 LP 计时覆盖 95%–105%，12 条 LP 忙时合计≤50%，目标和同胞各≤10%。" +
        "双窗合格还需要工作窗低干扰且有效频率可用。EMI 窗口完整性另计。未采集前窗时保留未知。";
    public string Scope => "同一 LP 至少两次双窗合格才有重复样本。复现误差为该子集内各指标有效值两两绝对差的中位数。" +
        "同步子集另需独立 PM 起点、两次缓存一致、六通道三端的 EMI 与 PM 结束时差均不超过 10 ms。" +
        "主机时标不能确认固件同步，设备能量独立判缺。筛查不改变全量投票，不能推断稳定性或频率余量。";
}

public static class CoreQuality
{
    private static (double? Total, double? Target, double? Sibling, bool? Quiet) Idle(
        CorePulse pulse, int partner, long hz, List<string> reasons)
    {
        double? sum = null, target = null, sibling = null;
        bool? quiet = null;
        if (pulse.IdleWindow is { } idle)
        {
            double ms = (idle.End - idle.Start) * 1000d / hz;
            sum = 0;
            foreach (var (lp, a) in idle.Before.Index())
            {
                var b = idle.After[lp];
                double? busy = SingleCoreBaseline.Busy(a, b, ms, out string? error);
                if (error != null) reasons.Add($"前窗 LP {lp} {error}");
                if (lp == pulse.Logical) target = busy;
                if (lp == partner) sibling = busy;
                sum += busy;
            }
            if (sum > 50) reasons.Add("前窗合计忙时超过 50%");
            if (target > 10) reasons.Add("前窗目标 LP 忙时超过 10%");
            if (sibling > 10) reasons.Add("前窗同胞忙时超过 10%");
            if (sum.HasValue) quiet = reasons.Count == 0;
        }
        else reasons.Add("缺少前窗逐 LP 时间记录");
        return (sum, target, sibling, quiet);
    }

    // Use exactly the same selection for scheduling and retrospective analysis.
    public static bool Qualifies(CorePulse pulse, int sibling, long hz)
    {
        double ms = (pulse.Stop - pulse.Start) * 1000d / hz;
        return Idle(pulse, sibling, hz, []).Quiet == true &&
            SingleCoreBaseline.Occupancy(pulse, sibling, hz, ms).LowInterference &&
            SingleCoreBaseline.Frequency(pulse, hz).EffectiveMHz.HasValue;
    }

    public static CoreQualityReport Analyze(CoreTrial trial) => Analyze(trial, out _);

    public static CoreQualityReport Analyze(CoreTrial trial, out SingleCoreBaseline.Report baseline)
    {
        var report = baseline = SingleCoreBaseline.Analyze(trial);
        var pulses = report.Pulses.Select((p, i) =>
        {
            List<string> reasons = [];
            var (sum, target, sibling, quiet) = Idle(trial.Pulses[i], p.Activity.Sibling, trial.TickFrequency, reasons);
            reasons.AddRange(p.Activity.Exclusions);
            if (p.Clock.Reason != null) reasons.Add(p.Clock.Reason);
            return new CorePulseQuality(i, p.Logical, p.Round, sum, target, sibling, quiet, reasons.Count == 0,
                p.Channels.Count(c => c.Work.Joules.HasValue), p.Channels.Count(c => c.Idle.Joules.HasValue),
                reasons.ToArray(), CoreWindowSync.Measure(trial, i, report));
        }).ToArray();
        return new(pulses, report.Processors.Select(p =>
        {
            var matches = pulses.Where(q => q.Logical == p.Logical && q.Comparable).ToArray();
            var rows = matches.Select(q => report.Pulses[q.Index]).ToArray();
            return new CoreProcessorQuality(p.Logical, p.LowInterference.Count, rows.Length,
                p.All.EffectiveMHz.Count, p.Channels.Sum(c => c.All.Joules.Count),
                RepeatMetric.Measure(rows.Select(q => q.Clock.EffectiveMHz)),
                RepeatMetric.Measure(rows.Select(q => (double?)q.MillionIterationsPerSecond)),
                RepeatMetric.Measure(rows.Select(q => (double?)q.Iterations)),
                RepeatMetric.Measure(rows.Select(q => q.Energy.Joules)),
                CoreRepeatError.Measure(rows, matches.Select(q => q.Timing).ToArray()), matches.Count(q => q.Synchronized));
        }).ToArray(), CoreInterference.Measure(trial, report, pulses));
    }
}
