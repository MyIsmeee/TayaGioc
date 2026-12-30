using System.Text.Json;

namespace TayaGioc.Core;

/// <summary>Replay declared workload transitions against the host clock of complete split probes.</summary>
public static class PowerResponse
{
    public const int MaxRuns = 16;

    private sealed record Protocol(string ExperimentId, string Workload, int Workers);
    private sealed record Observation(double? D3, double? D26, double? D277, double? D9, double? D50,
        double? D64, double BeforeWatts, double AfterWatts)
    {
        public static Observation From(PowerProbeFrame frame)
        {
            var e = frame.Evidence!;
            double? Cell(int i) => e.Power.Cells.Single(c => c.Index == i).Value;
            double? Word(int i) => e.Cells.Single(c => c.Index == i).Value;
            return new(Cell(3), Word(26), Word(277), Cell(9), Cell(50), Cell(64),
                frame.Split!.BeforeRequest.AverageWatts!.Value, frame.Split.AfterRequest.AverageWatts!.Value);
        }
        public bool ValidPower => D3 > 0 && D26 > 0 && D277 > 0;
    }

    private sealed record Edge(int Run, int Frame, int TargetMs, string Direction, double EarliestMs,
        double LatestMs, Observation Reading, double? Oriented26Minus277, double? D3Fraction,
        double? D26Fraction, double? D277Fraction, string? Exclusion)
    {
        public double? PairedFractionGap => D26Fraction - D277Fraction;
        public double TargetMissMs => Math.Max(0, Math.Max(EarliestMs - TargetMs, TargetMs - LatestMs));
    }

    public static object Analyze(IReadOnlyList<string> paths) => PowerReference.Validate(() =>
    {
        if (paths.Count < 2 || paths.Count > 2 * MaxRuns || paths.Count % 2 != 0)
            throw new InvalidDataException($"请按时序提供 1–{MaxRuns} 对分窗实验和阶跃记录。");
        List<object> runs = [];
        List<Edge> edges = [];
        List<SmuPowerEvidence> samples = [];
        PowerProbeFile? previous = null;
        Protocol? protocol = null;
        for (int i = 0; i < paths.Count; i += 2)
        {
            var probe = PowerProbeFile.Open(paths[i]);
            var (json, digest) = PowerReference.Read(paths[i + 1], 32 * 1024);
            using var doc = PowerReference.Parse(json);
            var root = doc.RootElement;
            var pulses = root.GetProperty("pulses");
            var current = new Protocol(PowerReference.Text(root, "experimentId"), PowerReference.Text(root, "workload"),
                root.GetProperty("workers").GetInt32());
            if (root.EnumerateObject().Count() != 7 || root.GetProperty("schemaVersion").GetInt32() != 1 ||
                !probe.Sha256.Equals(root.GetProperty("probeSha256").GetString(), StringComparison.OrdinalIgnoreCase) ||
                root.GetProperty("tickFrequency").GetInt64() != probe.TickFrequency ||
                current.Workers is < 1 or > 12 || pulses.GetArrayLength() != 4 ||
                probe.Frames.Any(f => f.Split == null))
                throw new InvalidDataException("阶跃记录需要完整的 v2 报告、原文件摘要、相同时钟频率和四段负载。");
            // The probe decoder canonicalizes both counters as fixed-width uppercase hexadecimal.
            if (previous != null && (protocol != current || previous.TickFrequency != probe.TickFrequency ||
                previous.DisabledMask != probe.DisabledMask || previous.SmuVersion != probe.SmuVersion ||
                previous.EnergyUnit != probe.EnergyUnit ||
                string.CompareOrdinal(previous.Frames[^1].AfterRaw, probe.Frames[0].BeforeRaw) > 0 ||
                previous.CpuName != probe.CpuName || previous.Frames[^1].AfterTick >= probe.Frames[0].BeforeTick ||
                probe.Frames[0].PmStartTick - previous.Frames[^1].PmEndTick < probe.TickFrequency ||
                previous.Frames[^1].PmEnd >= probe.Frames[0].PmStart))
                throw new InvalidDataException("请使用同一次实验、相同平台与负载，按时间顺序提供互不重叠的报告。");

            List<object> anchors = [];
            for (int j = 0; j < 4; j++)
                anchors.Add(ReadPulse(probe, i / 2, j * 4, pulses[j], current.Workers, edges));
            runs.Add(new { Index = i / 2, ProbeSha256 = probe.Sha256, StepsSha256 = digest,
                Anchors = anchors, Peak = PowerPeakAnalysis.Analyze(probe) });
            samples.AddRange(probe.Frames.Select(f => f.Evidence!));
            previous = probe;
            protocol = current;
        }
        return new
        {
            ReportType = "TayaGioc.PowerResponse", SchemaVersion = 1, Protocol = protocol,
            previous!.CpuName, previous.SmuVersion, previous.TableVersion, previous.DisabledMask, previous.TickFrequency,
            Scope = "每四帧依次为低负载参照、上升沿后、高负载参照、下降沿后。时间范围从工作线程实际切换到主机请求，不能当作固件延迟。" +
                "按目标延时和方向分组，保留实际时段和未归一化的观测。每个方向均以切换前为 0，切换后为 1，不裁剪过冲。" +
                "排除原因仅针对归一化。方向差要求 d[26]、d[277] 均正，按上升取前者减后者、下降反向，未扣基线偏差。d[64] 单列全部有效值。" +
                "配对差按同一边沿 d[26] 的归一化进度减 d[277]。目标偏差为计划延时到实际时间范围的最短距离。" +
                "来源、负载与时钟由文件声明，不能确认控制算法或测点。",
            Runs = runs, Edges = edges,
            Groups = edges.GroupBy(e => (e.TargetMs, e.Direction)).OrderBy(g => g.Key.TargetMs)
                .ThenBy(g => g.Key.Direction, StringComparer.Ordinal).Select(g => Summarize(g.ToArray())).ToArray(),
            Relations = PowerRelations.Analyze(samples), Joint = PowerJointAnalysis.Analyze(samples)
        };
    });

    private static object ReadPulse(PowerProbeFile probe, int run, int first, JsonElement pulse, int workers,
        List<Edge> edges)
    {
        int target = pulse.GetProperty("targetMs").GetInt32();
        if (pulse.EnumerateObject().Count() != 3 || target is < 0 or > 1000)
            throw new InvalidDataException("每段负载需保留目标延时及两组线程切换时刻。");
        var frames = probe.Frames;
        var low = Observation.From(frames[first]);
        var high = Observation.From(frames[first + 2]);
        // Use the same screen for all three fields, independent of the edge values.
        double contrast = Math.Min(high.BeforeWatts, high.AfterWatts) - Math.Max(low.BeforeWatts, low.AfterWatts);
        string? weak = !low.ValidPower || !high.ValidPower ? "参照功率候选缺测或为零" :
            contrast < 5 ? "高低参照的 CCX 窗口间距不足 5 W" :
            high.D3 - low.D3 < 5 || high.D26 - low.D26 < 5 || high.D277 - low.D277 < 5
                ? "至少一项功率候选的参照增量不足 5" : null;
        void AddEdge(int frameIndex, bool rising)
        {
            var times = pulse.GetProperty(rising ? "startTicks" : "stopTicks");
            var f = frames[frameIndex];
            if (times.GetArrayLength() != workers) throw new InvalidDataException("缺少工作线程的实际切换时刻。");
            var ticks = times.EnumerateArray().Select(x => x.GetInt64()).ToArray();
            if (ticks.Min() <= frames[frameIndex - 1].AfterTick || ticks.Max() > f.PmStartTick)
                throw new InvalidDataException("线程切换须在上一参照窗结束后、本帧 PM 请求开始前完成。");
            var point = Observation.From(f);
            var reason = weak ?? (!point.ValidPower ? "边沿功率候选缺测或为零" : null);
            double? Fraction(double? value, double? a, double? b) =>
                reason != null ? null : (rising ? value - a : b - value) / (b - a);
            edges.Add(new(run, frameIndex, target, rising ? "rise" : "fall",
                (f.PmStartTick - ticks.Max()) * 1000d / probe.TickFrequency,
                (f.PmEndTick - ticks.Min()) * 1000d / probe.TickFrequency,
                point, point.D26 > 0 && point.D277 > 0 ? (rising ? 1 : -1) * (point.D26 - point.D277) : null,
                Fraction(point.D3, low.D3, high.D3), Fraction(point.D26, low.D26, high.D26),
                Fraction(point.D277, low.D277, high.D277), reason));
        }
        AddEdge(first + 1, true);
        AddEdge(first + 3, false);
        return new { LowFrame = first, HighFrame = first + 2, Low = low, High = high, CcxContrastWatts = contrast,
            Exclusion = weak };
    }

    private static object Summarize(Edge[] edges) => new
    {
        edges[0].TargetMs, edges[0].Direction, Count = edges.Length,
        EarliestMs = edges.Min(e => e.EarliestMs), LatestMs = edges.Max(e => e.LatestMs),
        TargetMissMs = RepeatMetric.Measure(edges.Select(e => (double?)e.TargetMissMs)),
        Oriented26Minus277 = RepeatMetric.Measure(edges.Select(e => e.Oriented26Minus277)),
        D3Fraction = RepeatMetric.Measure(edges.Select(e => e.D3Fraction)),
        D26Fraction = RepeatMetric.Measure(edges.Select(e => e.D26Fraction)),
        D277Fraction = RepeatMetric.Measure(edges.Select(e => e.D277Fraction)),
        PairedFractionGap = RepeatMetric.Measure(edges.Select(e => e.PairedFractionGap)),
        D64 = RepeatMetric.Measure(edges.Select(e => e.Reading.D64))
    };
}
