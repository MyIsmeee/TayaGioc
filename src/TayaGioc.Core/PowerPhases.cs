namespace TayaGioc.Core;

/// <summary>Use the same fixed time scale for a shifted window and a first-order low-pass filter.</summary>
public static class PowerPhases
{
    // Fixed before the phase experiment, from an earlier through-origin fit on 180 request intervals.
    private const double TauMs = 94.35741002250595;
    private sealed record Integral(int Frame, double HistoryMs, double TailWeight, double Shift, double Lowpass);
    public sealed record Prediction(int Group, int Frame, int TargetMs, string Role, double ElapsedMs, double IntervalMs,
        double PreviousGapMs, double? Gap, double Shift, double Lowpass, string? Reason)
    {
        public double? ZeroAE => Gap is double y ? Math.Abs(y) : null;
        public double? ShiftAE => Gap is double y ? Math.Abs(y - Shift) : null;
        public double? LowpassAE => Gap is double y ? Math.Abs(y - Lowpass) : null;
    }

    private sealed record Score(int Count, int Compared, double? ShiftMAE, double? LowpassMAE, double? ZeroMAE,
        double? ShiftMedianAE, double? LowpassMedianAE, double? ZeroMedianAE, int ShiftCloser, int LowpassCloser, int Ties);

    private static Score Compare(IEnumerable<Prediction> predictions)
    {
        var rows = predictions.ToArray();
        int valid = rows.Count(x => x.Gap != null);
        return new(rows.Length, valid, rows.Average(x => x.ShiftAE), rows.Average(x => x.LowpassAE),
            rows.Average(x => x.ZeroAE), RepeatMetric.Measure(rows.Select(x => x.ShiftAE)).Median,
            RepeatMetric.Measure(rows.Select(x => x.LowpassAE)).Median, RepeatMetric.Measure(rows.Select(x => x.ZeroAE)).Median,
            rows.Count(x => x.ShiftAE < x.LowpassAE), rows.Count(x => x.LowpassAE < x.ShiftAE),
            rows.Count(x => x.Gap != null && x.ShiftAE == x.LowpassAE));
    }

    private static Integral Integrate(PowerPhaseFile run, int frame)
    {
        var points = run.Boundaries[frame];
        double Ms(long ticks) => ticks * 1000d / run.Probe.TickFrequency;
        int exponent = (int)(run.Probe.EnergyUnit >> 8) & 31;
        double shift = 0, lowpass = 0;
        long origin = points[^1].Tick;
        for (int j = points.Count - 1; j > 0; j--)
        {
            var a = points[j - 1];
            var b = points[j];
            double watts = Math.ScaleB(b.Raw - a.Raw, -exponent) * 1000 / Ms(b.Tick - a.Tick);
            // Keep actual segment lengths for mean power. Extend only the oldest weight to infinity.
            double u = Ms(origin - b.Tick), v = j == 1 ? double.PositiveInfinity : Ms(origin - a.Tick);
            shift += watts * (Math.Min(v, TauMs) - Math.Min(u, TauMs));
            lowpass += watts * TauMs * (Math.Exp(-u / TauMs) - Math.Exp(-v / TauMs));
        }
        double history = Ms(origin - points[0].Tick);
        return new(frame, history, Math.Exp(-history / TauMs), shift, lowpass);
    }

    private static object Process(PowerPhaseFile run, List<Prediction> predictions)
    {
        var probe = run.Probe;
        var boundaries = Enumerable.Range(0, 10).Select(i => Integrate(run, i)).ToArray();
        double Ms(long ticks) => ticks * 1000d / probe.TickFrequency;
        for (int i = 1; i < boundaries.Length; i++)
        {
            if (i == 5) continue; // A new low reference, not a transition.
            string role = (i % 5) switch { 1 => "rise", 2 => "high", 3 => "fall", _ => "recovery" };
            var pulse = run.Pulses[i / 5];
            long edge = (i % 5 <= 2 ? pulse.StartTicks : pulse.StopTicks).Max();
            var frame = probe.Frames[i];
            var prev = probe.Frames[i - 1].Split!;
            double t = Ms(frame.Split!.PreEndTick - prev.PostStartTick);
            var a = boundaries[i - 1];
            var b = boundaries[i];
            var evidence = frame.Evidence!;
            var missing = evidence.Cells.Where(c => c.Index is 26 or 277 && !c.Value.HasValue)
                .Select(c => $"d[{c.Index}] {c.Reason}").ToArray();
            predictions.Add(new(run.Group, i, pulse.TargetMs, role, Ms(frame.PmStartTick - edge), t,
                Ms(prev.PostStartTick - prev.PreEndTick), -evidence.D26Minus277, (a.Shift - b.Shift) / t,
                (a.Lowpass - b.Lowpass) / t, missing.Length == 0 ? null : string.Join("、", missing)));
        }
        return new { run.Group, ProbeSha256 = probe.Sha256, PhaseSha256 = run.Sha256, Boundaries = boundaries };
    }

    private static object Timing(List<Prediction> predictions)
    {
        var edges = predictions.Where(p => p.Role is "rise" or "fall").ToArray();
        var all = Compare(edges);
        var rise = Compare(edges.Where(p => p.Role == "rise"));
        var fall = Compare(edges.Where(p => p.Role == "fall"));
        var groups = edges.GroupBy(p => p.Group).Select(g => new { Group = g.Key, Score = Compare(g) }).ToArray();
        int shiftWins = groups.Count(g => g.Score.ShiftMAE < g.Score.LowpassMAE);
        int lowpassWins = groups.Count(g => g.Score.LowpassMAE < g.Score.ShiftMAE);
        string? support = null;
        if (all.Compared == 32)
        {
            support = all.LowpassMAE < all.ShiftMAE && all.LowpassMAE < all.ZeroMAE && lowpassWins >= 6 &&
                rise.LowpassMAE < rise.ShiftMAE && fall.LowpassMAE < fall.ShiftMAE ? "lowpass" :
                all.ShiftMAE < all.LowpassMAE && all.ShiftMAE < all.ZeroMAE && shiftWins >= 6 &&
                rise.ShiftMAE < rise.LowpassMAE && fall.ShiftMAE < fall.LowpassMAE ? "shift" : "undetermined";
        }
        return new
        {
            TauMs, Edges = all, Rise = rise, Fall = fall, ShiftGroupWins = shiftWins, LowpassGroupWins = lowpassWins,
            RelativeSupport = support, ByGroup = groups,
            ByPhase = edges.GroupBy(p => p.TargetMs).OrderBy(g => g.Key).Select(g => new
            {
                TargetMs = g.Key, Edges = Compare(g), Rise = Compare(g.Where(p => p.Role == "rise")),
                Fall = Compare(g.Where(p => p.Role == "fall"))
            }).ToArray(),
            High = Compare(predictions.Where(p => p.Role == "high")),
            Recovery = Compare(predictions.Where(p => p.Role == "recovery")),
            Predictions = predictions
        };
    }

    public sealed record Review(IReadOnlyList<Prediction> Predictions, IReadOnlyList<PowerPhasePeak.Pair> Pairs,
        object Report, PowerMarkers? Markers);

    // Bind to the exact probe already on screen, even if its path now holds different bytes.
    public static Review Attach(PowerProbeFile probe, string phasePath) => (Review)PowerReference.Validate(() =>
        AnalyzeRuns([PowerPhaseFile.Open(probe, phasePath)]));

    internal static Review Attach(PowerPhaseFile run) => AnalyzeRuns([run]);

    public static object Analyze(IReadOnlyList<string> paths) => PowerReference.Validate(() =>
    {
        if (paths.Count is < 2 or > 16 || paths.Count % 2 != 0)
            throw new InvalidDataException("请按采集顺序提供 1–8 对 v2 原始报告和固定相位记录。");
        List<PowerPhaseFile> runs = [];
        for (int i = 0; i < paths.Count; i += 2)
        {
            var run = PowerPhaseFile.Open(PowerProbeFile.Open(paths[i]), paths[i + 1]);
            if (runs.Count > 0)
            {
                var prior = runs[^1];
                var last = prior.Probe.Frames[^1];
                var first = run.Boundaries[0][0];
                if (run.Group <= prior.Group || run.ExperimentId != prior.ExperimentId || run.Workload != prior.Workload ||
                    !run.Probe.Follows(prior.Probe) || first.Tick <= last.AfterTick || first.Raw < Convert.ToUInt64(last.AfterRaw, 16))
                    throw new InvalidDataException("实验编号、平台、组序或跨组时钟与计数不符。");
            }
            runs.Add(run);
        }
        return AnalyzeRuns(runs).Report;
    });

    private static Review AnalyzeRuns(IReadOnlyList<PowerPhaseFile> runs)
    {
        List<Prediction> predictions = [];
        List<PowerPhasePeak.Pair> pairs = [];
        var files = runs.Select(run => Process(run, predictions)).ToArray();
        var report = new
        {
            ReportType = "TayaGioc.PowerPhases", SchemaVersion = 1, runs[0].ExperimentId, runs[0].Workload,
            Scope = "组内固定 1200 ms 网格，前十帧含两段低、升、高、降、恢复。用真实计数差复算边界积分，最早段均值延伸至远端。" +
                "以相邻两次积分之差除以实际请求间隔，预测 d[277] − d[26]。未补上次请求内的缺口。",
            Interpretation = "只用升降沿比较平均绝对误差。32 个边沿齐全时须优于另一模型和零差，两个方向均优于另一模型且至少赢得六组。" +
                "相邻区间共用边界。相对支持不能证明固件实现、计量域或单位。",
            Runs = files, Timing = Timing(predictions), Peak = PowerPhasePeak.Analyze(runs, pairs),
            Intervals = PowerRequestIntervals.Analyze(runs.Select(run => run.Probe).ToArray())
        };
        PowerMarkers? markers = null;
        if (runs.Count == 1)
        {
            var run = runs[0];
            var spans = new List<PowerSpan>();
            foreach (var arm in run.Arms.Where(a => a.Middle == null))
                spans.Add(new("Sham", "中途空等", arm.Begin, arm.Finish, arm.Kind));
            foreach (var pulse in run.Pulses)
                for (int i = 0; i < 2; i++)
                    spans.Add(new("Worker", $"负载线程 {i + 1}", pulse.StartTicks[i], pulse.StopTicks[i],
                        pulse.Kind == "P" ? $"{pulse.TargetMs} ms" : pulse.Kind));
            markers = new(run.Probe.Sha256, run.Sha256, spans.AsReadOnly());
        }
        return new(predictions.AsReadOnly(), pairs.AsReadOnly(), report, markers);
    }
}
