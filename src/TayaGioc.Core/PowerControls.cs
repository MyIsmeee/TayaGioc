using System.Text.Json;

namespace TayaGioc.Core;

public sealed record PowerControlArm(PowerProbeFrame Low, PowerProbeFrame Rise, PowerProbeFrame High,
    PowerProbeFrame? Fall, PowerProbeFrame End, PowerProbeFrame Recovery, double StopToEndMs, double DurationMs);
public sealed record PowerControlPair(int Run, int TargetMs, bool ReadFirst, PowerControlArm Read, PowerControlArm Skip);

/// <summary>One real read, a matching omission and an idle control share a single split probe.</summary>
public static class PowerControls
{
    private sealed record Protocol(string ExperimentId, string Workload, int Workers);
    private sealed record Segment(string Role, PowerProbeFrame Low, PowerProbeFrame Rise, PowerProbeFrame High,
        PowerProbeFrame? Fall, PowerProbeFrame? End, PowerProbeFrame Recovery,
        long FirstStart, long LastStart, long FirstStop, long LastStop, long MinWidth, long MaxWidth, long FallTick, double DurationMs,
        double RiseMs, double FallMs, double? EndMs)
    {
        public PowerControlArm Arm() => new(Low, Rise, High, Fall, End!, Recovery, EndMs!.Value, DurationMs);
    }

    public static object Analyze(IReadOnlyList<string> paths) => PowerReference.Validate(() =>
    {
        if (paths.Count < 2 || paths.Count > 2 * PowerResponse.MaxRuns || paths.Count % 2 != 0)
            throw new InvalidDataException("请按时间顺序提供 1–16 对分窗报告和对照记录。");
        PowerProbeFile? previous = null;
        Protocol? protocol = null;
        List<object> runs = [];
        List<PowerProbeFile> probes = [];
        List<PowerControlPair> pairs = [];
        List<PowerControlEdges.Edge> edges = [];
        List<SmuPowerEvidence> samples = [];
        int priorGroup = -1;
        for (int i = 0; i < paths.Count; i += 2)
        {
            int run = i / 2;
            var probe = PowerProbeFile.Open(paths[i]);
            var (json, digest) = PowerReference.Read(paths[i + 1], 32 * 1024);
            using var doc = PowerReference.Parse(json);
            var root = doc.RootElement;
            var pulses = root.GetProperty("pulses");
            var sham = root.GetProperty("sham");
            int group = sham.GetProperty("group").GetInt32();
            int target = root.GetProperty("targetMs").GetInt32();
            var current = new Protocol(PowerReference.Text(root, "experimentId"), PowerReference.Text(root, "workload"),
                root.GetProperty("workers").GetInt32());
            if (root.EnumerateObject().Count() != 9 || root.GetProperty("schemaVersion").GetInt32() != 1 ||
                !probe.Sha256.Equals(root.GetProperty("probeSha256").GetString(), StringComparison.OrdinalIgnoreCase) ||
                root.GetProperty("tickFrequency").GetInt64() != probe.TickFrequency || probe.Frames[0].Split == null ||
                current.Workers is < 1 or > 12 || target is < 1 or > 1800 || group <= priorGroup ||
                pulses.GetArrayLength() != 3 || previous != null && (current != protocol || !probe.Follows(previous)))
                throw new InvalidDataException("请核对 v2 原文件、控制记录版本、负载、实验标识、平台与组间时序。");

            string order = string.Concat(pulses.EnumerateArray().Select(p => PowerReference.Text(p, "kind")));
            if (string.Concat(order.Order()) != "BRS")
                throw new InvalidDataException("每组需要 R、S、B 各一段。");
            int first = 0;
            List<Segment> segments = [];
            foreach (var pulse in pulses.EnumerateArray())
            {
                var segment = ParseSegment(probe, pulse, first, target, current.Workers, sham);
                segments.Add(segment);
                first += segment.Role == "R" ? 6 : 5;
            }
            bool Spread(IEnumerable<long> ticks) => (ticks.Max() - ticks.Min()) * 1000d / probe.TickFrequency > 20;
            if (Spread(segments.SelectMany(s => new[] { s.MinWidth, s.MaxWidth })) ||
                Spread(segments.Select(s => s.Rise.PmStartTick - s.LastStart)) ||
                Spread(segments.Select(s => s.FallTick - s.LastStop)) ||
                Spread(segments.Where(s => s.End != null).Select(s => s.End!.PmStartTick - s.LastStop)) ||
                Spread(segments.Select(s => s.LastStop - s.High.PmStartTick)) ||
                Spread(segments.Select(s => s.Recovery.PmStartTick - s.LastStop)))
                throw new InvalidDataException("同组线程脉宽、边沿、终点或参照时距相差超过 20 ms。");
            var read = segments.Single(s => s.Role == "R");
            var skip = segments.Single(s => s.Role == "S");
            var blank = segments.Single(s => s.Role == "B");
            pairs.Add(new(run, target, read.Low.Index < skip.Low.Index, read.Arm(), skip.Arm()));
            foreach (var segment in new[] { read, skip })
            {
                AddEdge(segment, true);
                if (segment.Fall != null) AddEdge(segment, false);
            }
            void AddEdge(Segment s, bool rising)
            {
                long trigger = rising ? s.FirstStart : s.FirstStop;
                var point = rising ? s.Rise : s.Fall!;
                double latest = (point.PmEndTick - trigger) * 1000d / probe.TickFrequency;
                edges.Add(PowerControlEdges.Measure(run, target, s.Role, rising,
                    rising ? s.RiseMs : s.FallMs, latest, rising ? blank.RiseMs : blank.FallMs,
                    rising ? s.Low : s.Recovery, s.High, point,
                    rising ? blank.Low : blank.High, rising ? blank.Rise : blank.Fall!));
            }
            runs.Add(new
            {
                Index = run, Group = group, Order = order, TargetMs = target,
                ProbeSha256 = probe.Sha256, ControlsSha256 = digest,
                EndpointWindows = EndpointWindows(probe, read, skip, sham),
                Segments = segments.Select(s => new
                {
                    s.Role, Low = s.Low.Index, Rise = s.Rise.Index, High = s.High.Index, Fall = s.Fall?.Index,
                    End = s.End?.Index, Recovery = s.Recovery.Index, s.DurationMs, s.RiseMs, s.FallMs, s.EndMs
                }).ToArray()
            });
            samples.AddRange(probe.Frames.Select(f => f.Evidence!));
            priorGroup = group;
            protocol = current;
            probes.Add(probe);
            previous = probe;
        }
        return new
        {
            ReportType = "TayaGioc.PowerControls", SchemaVersion = 1, Protocol = protocol,
            previous!.CpuName, previous.SmuVersion, previous.TableVersion, previous.DisabledMask, previous.TickFrequency,
            Scope = "R 在停止负载后额外请求一次 PM，S 在相同时点只记录计数，B 为空白。文件绑定与时序核对不能证明物理来源或确实没有其他读取。" +
                "上升用本段前低，下降用恢复低。按方向扣同组空白变化后除以各自高低跨度。保留未归一化的原值差、跨度与异常。" +
                "同组共用空白的两次上升不能视为两个独立重复。时刻均为主机观测，不能据此指定固件延迟。",
            Intervals = PowerRequestIntervals.Analyze(probes),
            Runs = runs, Edges = edges, Groups = PowerControlEdges.Summarize(edges),
            ReadEffect = PowerReadEffect.Analyze(pairs),
            Joint = PowerJointAnalysis.Analyze(samples), Exceptions = PowerExceptions.Analyze(samples)
        };
    });

    // Treat the idle marker as a competing start time, never as an actual PM request.
    private static object EndpointWindows(PowerProbeFile probe, Segment read, Segment skip, JsonElement sham)
    {
        long Tick(string name) => sham.GetProperty(name).GetInt64();
        double Ms(long ticks) => ticks * 1000d / probe.TickFrequency;
        ulong a = sham.GetProperty("a").GetUInt64(), b = sham.GetProperty("b").GetUInt64();
        ulong c = sham.GetProperty("c").GetUInt64();
        var blankBefore = CcxEnergy.Measure(probe.EnergyUnit, a, b, Ms(Tick("pre") - Tick("first")));
        var end = skip.End!.Split!;
        double elapsed = Ms(end.PreEndTick - Tick("post"));
        var shorter = CcxEnergy.BetweenRequests(probe.EnergyUnit, c, Convert.ToUInt64(end.PreEndRaw, 16), elapsed);

        object Compare(Segment arm, bool useSham)
        {
            var endpoint = arm.End!;
            var (ms, energy) = PowerRequestIntervals.Measure(probe, endpoint.Index);
            double? prior = probe.Frames[endpoint.Index - 1].Split!.BeforeRequest.AverageWatts;
            if (useSham) (ms, energy, prior) = (elapsed, shorter, blankBefore.AverageWatts);
            double? d26 = endpoint.Evidence!.Cells.Single(x => x.Index == 26).Value;
            double? gap = -endpoint.Evidence.D26Minus277;
            double? predicted = energy.Reason == null ? 100 * (prior - endpoint.Split!.BeforeRequest.AverageWatts) / ms : null;
            return new
            {
                ElapsedMs = ms, CcxWatts = energy.AverageWatts, energy.Reason,
                D26MinusCcx = d26 - energy.AverageWatts, Gap = gap, Predicted100Ms = predicted,
                Residual100Ms = gap - predicted
            };
        }
        return new
        {
            Read = Compare(read, false), Skip = Compare(skip, false), SkipFromSham = Compare(skip, true)
        };
    }

    private static Segment ParseSegment(PowerProbeFile probe, JsonElement pulse, int index, int target,
        int workers, JsonElement sham)
    {
        string kind = PowerReference.Text(pulse, "kind");
        if (pulse.EnumerateObject().Count() != 4 || kind is not ("R" or "S" or "B"))
            throw new InvalidDataException("未知切换段。");
        long[] Vector(string key)
        {
            var array = pulse.GetProperty(key);
            if (array.GetArrayLength() != workers) throw new InvalidDataException("线程标记或工作量数量不符。");
            return array.EnumerateArray().Select(x => x.GetInt64()).ToArray();
        }
        var start = Vector("startTicks");
        var stop = Vector("stopTicks");
        var work = Vector("iterations");
        var f = probe.Frames;
        var low = f[index++];
        var rise = f[index++];
        var high = f[index++];
        var fall = kind == "S" ? null : f[index++];
        var end = kind == "B" ? null : f[index++];
        var recovery = f[index];
        long fallTick = fall?.PmStartTick ?? CheckSham(sham, probe, high, end!);
        if (work.Any(n => kind == "B" ? n != 0 : n <= 0) ||
            start.Min() <= low.AfterTick || start.Max() > rise.PmStartTick ||
            stop.Min() <= high.AfterTick || stop.Max() > fallTick)
            throw new InvalidDataException("工作量或切换时刻与声明的参照和请求不符。");
        double Ms(long ticks) => ticks * 1000d / probe.TickFrequency;
        double riseMs = Ms(rise.PmStartTick - start.Max());
        double fallMs = Ms(fallTick - stop.Max());
        double? endMs = end == null ? null : Ms(end.PmStartTick - stop.Max());
        if (Math.Abs(riseMs - target) > 20 || Math.Abs(fallMs - target) > 20 ||
            endMs is double time && Math.Abs(time - target - 1200) > 20 ||
            Ms(start.Max() - start.Min()) > 20 || Ms(stop.Max() - stop.Min()) > 20)
            throw new InvalidDataException("切换或观测时刻偏离对照协议超过 20 ms。");
        var widths = stop.Zip(start, (b, a) => b - a).ToArray();
        return new(kind, low, rise, high, fall, end, recovery, start.Min(), start.Max(), stop.Min(), stop.Max(),
            widths.Min(), widths.Max(), fallTick, Ms(stop.Max() - start.Max()), riseMs, fallMs, endMs);
    }

    private static long CheckSham(JsonElement sham, PowerProbeFile probe, PowerProbeFrame high, PowerProbeFrame end)
    {
        long Time(string key) => sham.GetProperty(key).GetInt64();
        ulong Count(string key) => sham.GetProperty(key).GetUInt64();
        long first = Time("first"), pre = Time("pre"), q = Time("q"), finish = Time("finish"),
            post = Time("post"), last = Time("last");
        ulong a = Count("a"), b = Count("b"), c = Count("c"), d = Count("d");
        bool Valid(ulong x, ulong y, long ticks) =>
            CcxEnergy.Measure(probe.EnergyUnit, x, y, ticks * 1000d / probe.TickFrequency).Reason == null;
        if (sham.EnumerateObject().Count() != 11 || first <= high.AfterTick || pre <= first || q < pre ||
            finish < q || post < finish || last <= post || last >= end.BeforeTick ||
            a < Convert.ToUInt64(high.AfterRaw, 16) || c < b || d > Convert.ToUInt64(end.BeforeRaw, 16) ||
            !Valid(a, b, pre - first) || !Valid(c, d, last - post) || !Valid(a, d, last - first))
            throw new InvalidDataException("省略 PM 请求处的时序、计数或能量区间无效。");
        return q;
    }
}
