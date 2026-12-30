namespace TayaGioc.Core;

/// <summary>Offline comparison of adjacent requests. Reuse recorded counters, never interpolate between frames.</summary>
public static class PowerRequestIntervals
{
    private sealed record Interval(int Run, int Frame, double ElapsedMs, double? CcxWatts, double? D3, double? D26,
        double? D277, double? BoundaryRate, string? Reason)
    {
        public double? Gap => D277 - D26;
        public double? Residual100Ms => Gap - 100 * BoundaryRate;
    }

    internal static (double ElapsedMs, CcxEnergy Energy) Measure(PowerProbeFile probe, int frame)
    {
        var prev = probe.Frames[frame - 1].Split!;
        var next = probe.Frames[frame].Split!;
        double duration = (next.PreEndTick - prev.PostStartTick) * 1000d / probe.TickFrequency;
        return (duration, CcxEnergy.BetweenRequests(probe.EnergyUnit,
            Convert.ToUInt64(prev.PostStartRaw, 16), Convert.ToUInt64(next.PreEndRaw, 16), duration));
    }

    public static object Analyze(IReadOnlyList<PowerProbeFile> probes)
    {
        List<Interval> rows = [];
        foreach (var (run, probe) in probes.Index())
        {
            for (int i = 1; i < probe.Frames.Count; i++)
            {
                var left = probe.Frames[i - 1];
                var right = probe.Frames[i];
                if (left.Split == null || right.Split == null || right.Index != left.Index + 1) continue;
                var (ms, energy) = Measure(probe, i);
                var e = right.Evidence!;
                double? d3 = e.Power.Cells.Single(c => c.Index == 3).Value;
                double? d26 = e.Cells.Single(c => c.Index == 26).Value;
                double? d277 = e.Cells.Single(c => c.Index == 277).Value;
                double? rate = energy.Reason != null ? null :
                    (left.Split.BeforeRequest.AverageWatts - right.Split.BeforeRequest.AverageWatts) / ms;
                string? reason = energy.Reason ?? (d3 > 0 && d26 > 0 && d277 > 0 && rate.HasValue
                    ? null : "功率候选为零或缺少配对值");
                rows.Add(new(run, right.Index, ms, energy.AverageWatts, d3, d26, d277, rate, reason));
            }
        }
        var common = rows.Where(r => r.Reason == null).ToArray();
        var watts = common.Select(r => r.CcxWatts!.Value).ToArray();
        var rates = common.Select(r => r.BoundaryRate!.Value).ToArray();
        var gaps = common.Select(r => r.Gap!.Value).ToArray();
        object Compare(Func<Interval, double?> pick)
        {
            var x = common.Select(r => pick(r)!.Value).ToArray();
            return new
            {
                PearsonR = PowerRelations.Pearson(x, watts),
                AbsoluteDifference = RepeatMetric.Measure(x.Select((v, i) => (double?)Math.Abs(v - watts[i])))
            };
        }
        // No free intercept. Varying edge proxies are required to report a scale.
        double? slope = rates.Length >= 3 && rates.Any(v => v != rates[0]) ?
            rates.Select((v, i) => v * gaps[i]).Sum() / rates.Sum(v => v * v) : null;
        return new
        {
            Scope = "仅核对同文件相邻实读。用前一请求后的内侧计数到当前请求前的内侧计数复算 CCX 均功率，" +
                "100–5000 ms，包含与单帧分窗重复的时段，不可累加。v1 不推算。三项均正且能量有效才汇总。",
            Model = "以相邻两帧前窗均功率之差（前减后）除以计数间隔毫秒，作为边界变化率。" +
                "用它解释 d[277]−d[26]，报告过原点拟合系数及固定 100 ms 对照。仅为探索性时间尺度，不能区分平移、滤波或确认固件延迟。",
            Rows = rows, Count = common.Length,
            ElapsedMs = RepeatMetric.Measure(common.Select(r => (double?)r.ElapsedMs)),
            D3 = Compare(r => r.D3), D26 = Compare(r => r.D26), D277 = Compare(r => r.D277),
            SlopeMs = slope, GapPearsonR = PowerRelations.Pearson(rates, gaps),
            AbsoluteGap = RepeatMetric.Measure(gaps.Select(x => (double?)Math.Abs(x))),
            AbsoluteResidual100Ms = RepeatMetric.Measure(common.Select(r => (double?)Math.Abs(r.Residual100Ms!.Value))),
            Closer100Ms = common.Count(r => Math.Abs(r.Residual100Ms!.Value) < Math.Abs(r.Gap!.Value))
        };
    }
}
