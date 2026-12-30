namespace TayaGioc.Core;

/// <summary>Offline contrasts between two real intermediate requests, a DRAM read and a sham.</summary>
internal static class EdcPeak
{
    private const double MatchWatts = 2;
    private static readonly int[] Indices = [64, 26, 9, 50, 277];
    private static readonly (int Early, int Late)[] Contrasts = [(0, 3), (5, 6), (2, 1), (7, 4)];

    private sealed record Arm(int Group, string Kind, int LagMs, int Start, int? Middle, int End,
        double T1, double T2, double W1, double W2, double PulseMs, double PulseW, double ElapsedMs);

    private sealed record Pair(int Group, int LagMs, string Phase, int Index, string Src, string Dst,
        double Diff1, double Diff2, double Mid, double End, double Observed, double Average)
    {
        public bool Matched => Math.Abs(Diff1) <= MatchWatts && Math.Abs(Diff2) <= MatchWatts;
        public double Effect => Observed - End;
        public double Peak => Math.Max(Mid, End);
        public double PeakAE => Math.Abs(Observed - Peak);
        public double AverageAE => Math.Abs(Observed - Average);
        public double EndAE => Math.Abs(Effect);
    }

    private sealed record Observation(int Group, int LagMs, string Phase, int Index, double RepeatError,
        double Separation, double CacheEffect, double RequestContrast, double S, double C)
    {
        public bool Reproduced => Separation > RepeatError;
        public double Retained => (S + C) / 2;
    }

    private static Arm Measure(EdcFile run, int position)
    {
        var pulse = run.Pulses[position];
        int i = 3 + position * 4;
        var start = run.Slots[i];
        var mid = run.Slots[i + 1];
        var end = run.Slots[i + 2];
        double Ms(long ticks) => ticks * 1000d / run.Probe.TickFrequency;
        double Watts(ulong a, ulong b, double ms) =>
            CcxEnergy.BetweenRequests(run.Probe.EnergyUnit, a, b, ms).AverageWatts
            ?? throw new InvalidDataException("EDC 载荷区间无有效 CCX 均功率。");
        double t1 = Ms(mid.Pre - start.Post), t2 = Ms(end.Pre - mid.Post);
        double width = Ms(pulse.FallTick - pulse.RiseTick);
        return new(run.Group, pulse.Kind, run.LagMs, start.Frame!.Value, mid.Frame, end.Frame!.Value,
            t1, t2, Watts(start.C, mid.B, t1), Watts(mid.C, end.B, t2), width,
            Watts(pulse.RiseRaw, pulse.FallRaw, width), Ms(end.Q - pulse.StopTicks.Max()));
    }

    private static Observation Compare(EdcFile run, Dictionary<string, Arm> arms, int index, List<Pair> pairs)
    {
        double Read(int frame)
        {
            var evidence = run.Probe.Frames[frame].Evidence!;
            return (index is 26 or 277 ? evidence.Cells.Single(c => c.Index == index).Value
                : evidence.Power.Cells.Single(c => c.Index == index).Value)
                ?? throw new InvalidDataException($"帧 {frame} 的 d[{index}] 缺测。");
        }
        double End(string kind) => Read(arms[kind].End);
        double Mid(string kind) => Read(arms[kind].Middle!.Value);
        bool early = run.LagMs > 1600;
        string phase = early ? "E" : "L";
        foreach (string src in new[] { "R", "D" })
        {
            var r = arms[src];
            double mid = Mid(src), end = End(src);
            double average = (r.T1 * mid + r.T2 * end) / (r.T1 + r.T2);
            foreach (string dst in new[] { "S", "C" })
            {
                var s = arms[dst];
                pairs.Add(new(run.Group, run.LagMs, phase, index, src, dst, r.W1 - s.W1, r.W2 - s.W2,
                    mid, end, End(dst), average));
            }
        }
        double repeat = Math.Abs(early ? Mid("R") - Mid("D") : End("R") - End("D"));
        double separation = ((Mid("R") - End("R")) + (Mid("D") - End("D"))) * (early ? 0.5 : -0.5);
        return new(run.Group, run.LagMs, phase, index, repeat, separation, End("C") - End("S"),
            (End("S") + End("C") - End("R") - End("D")) / 2,
            End("S") - Read(arms["S"].Start), End("C") - Read(arms["C"].Start));
    }

    private sealed record Summary(int N, double? Mean, double? Median, double? Lo, double? Hi,
        int Positive, int Negative, int Ties);
    private static Summary Summarize(IEnumerable<double> values)
    {
        var a = values.ToArray();
        var metric = RepeatMetric.Measure(a.Select(x => (double?)x));
        return new(a.Length, a.Length == 0 ? null : a.Average(), metric.Median, metric.Minimum, metric.Maximum,
            a.Count(x => x > 0), a.Count(x => x < 0), a.Count(x => x == 0));
    }

    private sealed record Error(double Peak, double Average, double End);
    private sealed record Errors(int N, int Groups, Dictionary<int, Error> ByGroup, Error? Mae,
        Dictionary<string, Summary> Pairs, Summary Wins, Summary PairWins)
    {
        internal bool Better => Mae != null && Mae.Peak < Mae.Average && Mae.Peak < Mae.End;
    }

    private static Errors Score(IEnumerable<Pair> input)
    {
        // Average within each group first. A single surviving match still carries one group weight.
        var rows = input.ToArray();
        var by = rows.GroupBy(x => x.Group).ToDictionary(g => g.Key,
            g => new Error(g.Average(x => x.PeakAE), g.Average(x => x.AverageAE), g.Average(x => x.EndAE)));
        var mae = by.Count == 0 ? null : new Error(by.Values.Average(x => x.Peak),
            by.Values.Average(x => x.Average), by.Values.Average(x => x.End));
        Dictionary<string, Summary> errors = new()
        {
            ["Peak"] = Summarize(rows.Select(x => x.PeakAE)),
            ["Average"] = Summarize(rows.Select(x => x.AverageAE)),
            ["End"] = Summarize(rows.Select(x => x.EndAE))
        };
        return new(rows.Length, by.Count, by, mae, errors, Summarize(by.Values.Select(x => x.Average - x.Peak)),
            Summarize(rows.Select(x => x.AverageAE - x.PeakAE)));
    }

    private sealed record Level(double S, double C, double Retained);
    private sealed record Contrast(int Early, int Late, double Difference);
    private sealed record Diagnostic(Errors All, Errors Matched, Errors Unmatched,
        Dictionary<string, Errors> ByPhase, Dictionary<string, Errors> ByAction, Dictionary<string, Errors> BySource,
        int Repeated, Summary RepeatError, Summary Cache, Summary CacheAE, Dictionary<string, Summary> Contrast,
        Contrast[] Interactions, Summary Interaction, Dictionary<int, Level> Decay);

    private static Diagnostic Diagnose(Pair[] rows, Observation[] observations)
    {
        var by = observations.ToDictionary(x => x.Group);
        var contrasts = Contrasts.Where(p => by.ContainsKey(p.Early) && by.ContainsKey(p.Late))
            .Select(p => new Contrast(p.Early, p.Late,
                by[p.Early].RequestContrast - by[p.Late].RequestContrast)).ToArray();
        var decay = observations.GroupBy(x => x.LagMs).OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => new Level(Summarize(g.Select(x => x.S)).Median!.Value,
                Summarize(g.Select(x => x.C)).Median!.Value, Summarize(g.Select(x => x.Retained)).Median!.Value));
        string[] phases = ["E", "L"];
        return new(Score(rows), Score(rows.Where(r => r.Matched)), Score(rows.Where(r => !r.Matched)),
            phases.ToDictionary(k => k, k => Score(rows.Where(r => r.Phase == k))),
            new[] { "S", "C" }.ToDictionary(k => k, k => Score(rows.Where(r => r.Dst == k))),
            new[] { "R", "D" }.ToDictionary(k => k, k => Score(rows.Where(r => r.Src == k))),
            observations.Count(x => x.Reproduced), Summarize(observations.Select(x => x.RepeatError)),
            Summarize(observations.Select(x => x.CacheEffect)), Summarize(observations.Select(x => Math.Abs(x.CacheEffect))),
            phases.ToDictionary(k => k, k => Summarize(observations.Where(x => x.Phase == k).Select(x => x.RequestContrast))),
            contrasts, Summarize(contrasts.Select(x => x.Difference)), decay);
    }

    internal static object Analyze(IReadOnlyList<EdcFile> runs, bool boundaryOk, bool qualityOk)
    {
        List<Arm> arms = [];
        List<Pair> pairs = [];
        List<Observation> groups = [];
        foreach (var run in runs)
        {
            var by = Enumerable.Range(0, 4).Select(i => Measure(run, i)).ToDictionary(a => a.Kind);
            arms.AddRange(by.Values);
            foreach (int index in Indices) groups.Add(Compare(run, by, index, pairs));
        }
        var byIndex = Indices.ToDictionary(i => i, i => Diagnose(pairs.Where(x => x.Index == i).ToArray(),
            groups.Where(x => x.Index == i).ToArray()));
        var z = byIndex[64];
        var matched = new[] { "E", "L" }.ToDictionary(k => k, k => pairs
            .Where(x => x.Index == 64 && x.Matched && x.Phase == k).Select(x => x.Group).Distinct().Count());
        bool complete = runs.Count == 8;
        double repeat = z.RepeatError.Median!.Value;
        var checks = !complete ? null : new
        {
            Quality = qualityOk, Boundaries = boundaryOk,
            Repetition = z.Repeated >= 6 && repeat <= 5,
            Cache = z.CacheAE.Median <= Math.Max(1, repeat) && Math.Max(z.Cache.Positive, z.Cache.Negative) <= 6,
            Interaction = z.Interaction.Positive >= 3 && z.Contrast["E"].Median > repeat,
            Primary = z.All.Better && z.All.Wins.Positive >= 6,
            References = new[] { 26, 9 }.All(i => byIndex[i].All.Mae!.Average < byIndex[i].All.Mae!.Peak),
            EnoughMatched = z.Matched.Groups >= 6 && matched["E"] >= 2 && matched["L"] >= 2,
            Matched = z.Matched.Better
        };
        bool? support = checks == null ? null :
            checks.Quality && checks.Boundaries && checks.Repetition && checks.Cache && checks.Interaction &&
            checks.Primary && checks.References && checks.EnoughMatched && checks.Matched;
        var d = z.Decay;
        bool? attenuation = !complete ? null : qualityOk && d[300].Retained > d[800].Retained &&
            d[800].Retained > d[1900].Retained && d[1900].Retained > d[2400].Retained &&
            d[300].Retained - d[2400].Retained > repeat && d[300].S > d[2400].S && d[300].C > d[2400].C;
        return new
        {
            Scope = "R、D 在中途请求新表，S 空等，C 只读取已有副本。按 R、D 的两段峰值、时长加权均值和末值预测 S、C 终点。" +
                "每组先平均绝对误差，再对组等权。胜负差为均值误差减峰值误差。T1、T2 为毫秒，W1、W2 为 CCX 均功率。",
            Interpretation = "八组齐全且质量与边界均通过时，要求至少六组分离量超过复现误差，误差中位不超过 5。" +
                "C 与 S 的绝对差中位须不超过复现误差中位与 1 中较大者，单一方向至多六组。" +
                "四个早晚差至少三个为正，早相请求差中位须超过复现误差中位。" +
                "全量与匹配集的峰值误差均须小于均值和末值误差，全量至少六组胜过均值，d[26]、d[9] 均须均值胜出。" +
                "两半 CCX 差均不超过 2 W 的匹配集须覆盖至少六组，早晚各至少两组。" +
                "衰减仅指按计划间隔观察到的方向线索。均功率匹配不能保证瞬时峰值相同，不能确认硬件读清或保持时长。",
            MatchWatts, Arms = arms, Pairs = pairs, Groups = groups, ByIndex = byIndex, MatchedGroups = matched,
            Checks = checks, SupportPeak = support, Attenuation = attenuation
        };
    }
}
