namespace TayaGioc.Core;

/// <summary>Signed host offsets at the end of each device call, relative to the PM update end.</summary>
public sealed record CoreOffsets(int Core, double? AnchorMs, double? LowMs, double? HighMs)
{
    public double? IdleSpanErrorMs => LowMs - AnchorMs;
    public double? WorkSpanErrorMs => HighMs - LowMs;
}

public sealed record CoreWindowSync(double? WaitMs, int? SkippedWindows, double? BeforeC, double? AfterC,
    double? IdlePmMs, double WorkPmMs, CoreOffsets[] Channels, string[] Reasons)
{
    public bool Aligned => Reasons.Length == 0;
    public double? WorstIdleMs => MaxAbsolute(Channels.Select(c => c.IdleSpanErrorMs));
    public double? WorstWorkMs => MaxAbsolute(Channels.Select(c => c.WorkSpanErrorMs));

    private static double? MaxAbsolute(IEnumerable<double?> values) =>
        values.All(v => v.HasValue) ? values.Max(v => Math.Abs(v!.Value)) : null;

    internal static CoreWindowSync Measure(CoreTrial trial, int index, SingleCoreBaseline.Report report)
    {
        var p = trial.Pulses[index];
        var observation = report.Pulses[index];
        var prep = p.Preparation;
        // An older file only has a previous high. Show that interval without certifying a common start.
        var anchor = prep?.Anchor ?? (index == 0 ? null : trial.Pulses[index - 1].High);
        double Ms(long ticks) => ticks * 1000d / trial.TickFrequency;
        List<string> reasons = [];
        if (prep == null) reasons.Add("无独立 PM 起点");
        if (observation.LowPriorMatchesPrevious == false) reasons.Add("低位缓存冲突");
        if (!observation.HighPriorMatchesPrevious) reasons.Add("高位缓存冲突");
        var offsets = Enumerable.Range(0, 6).Select(core =>
        {
            var sources = report.EmiSources.Where(s => s.Core == core).ToArray();
            double? Offset(CoreCopy? copy, EmiFrame frame)
            {
                if (copy == null || sources.Length != 1) return null;
                var s = sources[0];
                var r = frame.Readings.SingleOrDefault(x => x.Device == s.Device && x.Channel == s.Channel &&
                    x.Version == s.Version && x.Revision == s.Revision && x.Oem == s.Oem && x.Model == s.Model &&
                    x.Name == s.Name && x.Reason == null);
                return r == null ? null : Ms(r.EndQpc - copy.End);
            }
            return new CoreOffsets(core, Offset(anchor, p.Idle), Offset(p.Low, p.Before), Offset(p.High, p.After));
        }).ToArray();
        if (offsets.Any(c => (prep != null && c.AnchorMs == null) || c.LowMs == null || c.HighMs == null))
            reasons.Add("EMI 端点缺测或来源不唯一");
        if (offsets.Any(c => (prep != null && c.AnchorMs > 10) || c.LowMs > 10 || c.HighMs > 10))
            reasons.Add("PM 与 EMI 端点错位超过 10 ms");
        return new(prep == null ? null : Ms(prep.Anchor.Start - prep.WaitStart), prep?.SkippedWindows,
            prep?.Before.Celsius, prep?.After.Celsius, anchor == null ? null : Ms(p.Low.End - anchor.End),
            Ms(p.High.End - p.Low.End), offsets, reasons.ToArray());
    }
}

public sealed record CoreRepeatError(double? EffectiveMHz, double? MillionIterationsPerSecond,
    double? Iterations, double? CoreJoules, double? BeforeC, double? AfterC)
{
    internal static CoreRepeatError Measure(SingleCoreBaseline.Observation[] rows, CoreWindowSync[] sync)
    {
        static double? Error(IEnumerable<double?> readings)
        {
            var values = readings.OfType<double>().ToArray();
            return RepeatMetric.Measure(values.SelectMany((x, i) =>
                values.Skip(i + 1).Select(y => (double?)Math.Abs(x - y)))).Median;
        }
        return new(Error(rows.Select(p => p.Clock.EffectiveMHz)), Error(rows.Select(p => (double?)p.MillionIterationsPerSecond)),
            Error(rows.Select(p => (double?)p.Iterations)), Error(rows.Select(p => p.Energy.Joules)),
            Error(sync.Select(s => s.BeforeC)), Error(sync.Select(s => s.AfterC)));
    }
}
