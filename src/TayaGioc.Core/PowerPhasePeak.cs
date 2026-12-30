namespace TayaGioc.Core;

/// <summary>Test request-bounded peak and mean predictions on early and late pulses.</summary>
public static class PowerPhasePeak
{
    private const double MatchWatts = 2;
    private sealed record Arm(PowerPhaseArm Source, double FirstMs, double SecondMs, double FirstWatts, double SecondWatts);
    public sealed record Pair(int Group, string Phase, int Index, bool ReadFirst, int MiddleFrame, int EndFrame,
        int OmittedFrame, double R1Ms, double R2Ms, double S1Ms, double S2Ms,
        double CcxR1, double CcxR2, double CcxS1, double CcxS2, double? Middle, double? End,
        double? Omitted, string? Reason)
    {
        public bool Matched => Math.Abs(CcxR1 - CcxS1) <= MatchWatts && Math.Abs(CcxR2 - CcxS2) <= MatchWatts;
        public double? Effect => Omitted - End;
        public double? Peak => Middle.HasValue && End.HasValue ? Math.Max(Middle.Value, End.Value) : null;
        public double? Average => (Middle * R1Ms + End * R2Ms) / (R1Ms + R2Ms);
        public double? PeakAE => Omitted - Peak is double error ? Math.Abs(error) : null;
        public double? AverageAE => Omitted - Average is double error ? Math.Abs(error) : null;
    }

    private static Arm Measure(PowerProbeFile probe, PowerPhaseArm arm)
    {
        var left = probe.Frames[arm.Start].Split!;
        var right = probe.Frames[arm.End].Split!;
        double t1 = (arm.Pre.Tick - left.PostStartTick) * 1000d / probe.TickFrequency;
        double t2 = (right.PreEndTick - arm.Post.Tick) * 1000d / probe.TickFrequency;
        // PowerPhaseFile already verified both real and sham halves with the same CCX limits.
        var first = CcxEnergy.BetweenRequests(probe.EnergyUnit, Convert.ToUInt64(left.PostStartRaw, 16), arm.Pre.Raw, t1);
        var second = CcxEnergy.BetweenRequests(probe.EnergyUnit, arm.Post.Raw, Convert.ToUInt64(right.PreEndRaw, 16), t2);
        return new(arm, t1, t2, first.AverageWatts!.Value, second.AverageWatts!.Value);
    }

    private static Pair Compare(PowerPhaseFile run, string phase, int index, Arm r, Arm s)
    {
        List<string> missing = [];
        double? Read(int frame)
        {
            var evidence = run.Probe.Frames[frame].Evidence!;
            if (index == 26)
            {
                var cell = evidence.Cells.Single(c => c.Index == index);
                if (cell.Value == null) missing.Add($"帧 {frame} · d[{index}] {cell.Reason}");
                return cell.Value;
            }
            var power = evidence.Power.Cells.Single(c => c.Index == index);
            if (power.Value == null) missing.Add($"帧 {frame} · d[{index}] {power.Reason}");
            return power.Value;
        }
        int mid = r.Source.Middle!.Value, end = r.Source.End, omitted = s.Source.End;
        double? middleValue = Read(mid), endValue = Read(end), omittedValue = Read(omitted);
        return new(run.Group, phase, index, end < omitted, mid, end, omitted,
            r.FirstMs, r.SecondMs, s.FirstMs, s.SecondMs, r.FirstWatts, r.SecondWatts, s.FirstWatts, s.SecondWatts,
            middleValue, endValue, omittedValue, missing.Count == 0 ? null : string.Join("；", missing));
    }

    private static object Errors(Pair[] rows) => new
    {
        Count = rows.Length, Compared = rows.Count(r => r.Reason == null),
        Effect = RepeatMetric.Measure(rows.Select(r => r.Effect)),
        MeanPeakAE = rows.Average(r => r.PeakAE), MeanAverageAE = rows.Average(r => r.AverageAE),
        PeakAE = RepeatMetric.Measure(rows.Select(r => r.PeakAE)),
        AverageAE = RepeatMetric.Measure(rows.Select(r => r.AverageAE)),
        PeakCloser = rows.Count(r => r.PeakAE < r.AverageAE),
        AverageCloser = rows.Count(r => r.PeakAE > r.AverageAE),
        Ties = rows.Count(r => r.Reason == null && r.PeakAE == r.AverageAE)
    };

    private static object Summary(Pair[] rows)
    {
        // Never subtract effects from different groups, even after matching only one phase.
        var interactions = rows.GroupBy(r => r.Group).Select(g =>
        {
            double? early = g.SingleOrDefault(r => r.Phase == "E")?.Effect;
            double? late = g.SingleOrDefault(r => r.Phase == "L")?.Effect;
            return new { Group = g.Key, Early = early, Late = late, Difference = early - late };
        }).ToArray();
        return new
        {
            Count = rows.Length, Compared = rows.Count(r => r.Reason == null),
            MeanPeakAE = rows.Average(r => r.PeakAE), MeanAverageAE = rows.Average(r => r.AverageAE),
            Total = Errors(rows), Early = Errors(rows.Where(r => r.Phase == "E").ToArray()),
            Late = Errors(rows.Where(r => r.Phase == "L").ToArray()),
            Interactions = interactions, Interaction = RepeatMetric.Measure(interactions.Select(r => r.Difference)),
            Positive = interactions.Count(r => r.Difference > 0), Negative = interactions.Count(r => r.Difference < 0),
            Ties = interactions.Count(r => r.Difference == 0)
        };
    }

    internal static object Analyze(IReadOnlyList<PowerPhaseFile> runs, List<Pair> pairs)
    {
        foreach (var run in runs)
        foreach (var phase in new[] { "E", "L" })
        {
            var read = Measure(run.Probe, run.Arms.Single(a => a.Kind == phase + "R"));
            var skip = Measure(run.Probe, run.Arms.Single(a => a.Kind == phase + "S"));
            foreach (int index in new[] { 64, 9, 26 }) pairs.Add(Compare(run, phase, index, read, skip));
        }
        object Field(int index)
        {
            var rows = pairs.Where(p => p.Index == index).ToArray();
            return new { All = Summary(rows), Matched = Summary(rows.Where(r => r.Matched).ToArray()) };
        }
        bool? Support(Pair[] rows)
        {
            if (rows.Length != 8 * 6 || rows.Any(p => p.Reason != null)) return null;
            var differences = rows.Where(r => r.Index == 64).GroupBy(r => r.Group).Select(g =>
                g.Single(r => r.Phase == "E").Effect - g.Single(r => r.Phase == "L").Effect).ToArray();
            double? Advantage(int index) => rows.Where(r => r.Index == index).Average(r => r.AverageAE - r.PeakAE);
            return differences.Count(d => d > 0) >= 6 && RepeatMetric.Measure(differences).Median > 0 &&
                Advantage(64) > 0 && Advantage(9) < 0 && Advantage(26) < 0;
        }
        return new
        {
            Scope = "E、L 各在前、后半程短时受载。R 有中途请求，S 只记计数。终点差取 S − R，同组交互取早差减晚差。" +
                "用 R 中点和终点的最大值、按两个实际计数间隔加权的均值预测 S 终点。有效零值保留，缺项只影响相关计算。",
            Interpretation = "八组齐全且无缺测时，至少六组 d[64] 交互为正且中位为正、峰值预测平均绝对误差更低，" +
                "d[9] 和 d[26] 均为均值预测误差更低，才相对支持按请求分段取峰。半程 CCX 差均不超过 2 W 的子集另列。" +
                "不同脉冲的瞬时峰值无法复现，不能确认 EDC、读取清零或保持时长。",
            MatchWatts, Pairs = pairs, D64 = Field(64), D9 = Field(9), D26 = Field(26),
            SupportsRequestPeak = Support([.. pairs]),
            MatchedSupportsRequestPeak = Support(pairs.Where(r => r.Matched).ToArray())
        };
    }
}
