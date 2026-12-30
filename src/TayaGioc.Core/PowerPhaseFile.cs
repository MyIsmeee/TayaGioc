using System.Globalization;
using System.Text.Json;

namespace TayaGioc.Core;

internal sealed record PowerPhasePulse(string Kind, int TargetMs, long[] StartTicks, long[] StopTicks);
internal sealed record PowerPhasePoint(long Tick, ulong Raw);
internal sealed record PowerPhaseArm(string Kind, int Start, int? Middle, int End, PowerPhasePoint Pre, PowerPhasePoint Post,
    long Begin, long Finish);

/// <summary>Bind one fixed-grid run to a probe. A sham divides counters but never supplies PM values.</summary>
internal sealed record PowerPhaseFile(PowerProbeFile Probe, string Sha256, string ExperimentId, string Workload,
    int Group, IReadOnlyList<PowerPhasePulse> Pulses, IReadOnlyList<PowerPhasePoint>[] Boundaries,
    IReadOnlyList<PowerPhaseArm> Arms)
{
    private static readonly (int First, int Second)[] Phases =
        [(30, 95), (70, 170), (95, 70), (170, 30), (30, 170), (70, 95), (170, 70), (95, 30)];
    private static readonly string[][] Orders =
    [
        ["ER", "ES", "LS", "LR"], ["ES", "LR", "ER", "LS"],
        ["LR", "LS", "ES", "ER"], ["LS", "ER", "LR", "ES"]
    ];
    private static readonly int[] Leads = [400, 320, 200, 160, 120, 100, 80, 60, 40, 20];

    internal static PowerPhaseFile Open(PowerProbeFile probe, string phasePath)
    {
        var (json, hash) = PowerReference.Read(phasePath, 64 * 1024);
        using var doc = PowerReference.Parse(json);
        return Decode(probe, doc.RootElement, hash);
    }

    internal static PowerPhaseFile Decode(PowerProbeFile probe, JsonElement root, string hash)
    {
        int group = root.GetProperty("group").GetInt32();
        string id = PowerReference.Text(root, "experimentId"), workload = PowerReference.Text(root, "workload");
        var jobs = root.GetProperty("pulses");
        var extra = root.GetProperty("boundary");
        var shams = root.GetProperty("shams");
        long origin = root.GetProperty("originTick").GetInt64(), hz = probe.TickFrequency;
        if (root.EnumerateObject().Count() != 12 || root.GetProperty("schemaVersion").GetInt32() != 1 ||
            !probe.Sha256.Equals(root.GetProperty("probeSha256").GetString(), StringComparison.OrdinalIgnoreCase) ||
            probe.Frames[0].Split == null || group is < 0 or >= 8 || workload != "Integer-LCG-v1 2 workers" ||
            root.GetProperty("workers").GetInt32() != 2 || root.GetProperty("spacingMs").GetInt32() != 1200 ||
            root.GetProperty("tickFrequency").GetInt64() != hz || origin < 0 || jobs.GetArrayLength() != 6 ||
            extra.GetArrayLength() != 100 || shams.GetArrayLength() != 2)
            throw new InvalidDataException("请核对分窗报告、文件摘要、相位记录版本、负载和计划时标。");

        long Ms(int ms) => checked((long)((Int128)hz * ms / 1000));
        long Due(int slot) => checked(origin + Ms(slot * 1200));
        void At(long tick, long target)
        {
            if (target < 0 || tick < target || tick - target > Ms(10))
                throw new InvalidDataException("相位记录早于计划或迟到超过 10 ms。");
        }

        var order = Orders[group % 4];
        List<PowerPhasePulse> pulses = [];
        for (int i = 0; i < 6; i++)
        {
            var job = jobs[i];
            string kind = i < 2 ? "P" : order[i - 2];
            int target = i switch { 0 => Phases[group].First, 1 => Phases[group].Second, _ => 0 };
            int slot = i < 2 ? 5 * i + 1 : 10 + 2 * (i - 2) + (kind[0] == 'L' ? 1 : 0);
            if (job.EnumerateObject().Count() != 7 || job.GetProperty("group").GetInt32() != group ||
                job.GetProperty("kind").GetString() != kind || job.GetProperty("targetMs").GetInt32() != target)
                throw new InvalidDataException("切换相位、分组或早晚峰顺序不符。");
            JsonElement Pair(string key)
            {
                var pair = job.GetProperty(key);
                if (pair.GetArrayLength() != 2) throw new InvalidDataException("需要两个线程的时标和工作量。");
                return pair;
            }
            long[] Ticks(string key) => Pair(key).EnumerateArray().Select(x => x.GetInt64()).ToArray();
            var start = Ticks("startTicks");
            var stop = Ticks("stopTicks");
            var counts = Pair("iterations");
            var sums = Pair("sums");
            for (int w = 0; w < 2; w++)
            {
                At(start[w], Due(slot) - Ms(i < 2 ? target : 850));
                At(stop[w], i < 2 ? Due(slot + 2) - Ms(target) : Due(slot) - Ms(350));
                long n = counts[w].GetInt64();
                if (n <= 0 || n % 16384 != 0 || Advance((uint)w + 1, n) != sums[w].GetUInt32())
                    throw new InvalidDataException("工作量或整数末值不符。");
            }
            pulses.Add(new(kind, target, start, stop));
        }

        var boundaries = new IReadOnlyList<PowerPhasePoint>[10];
        List<PowerPhaseArm> arms = [];
        int nextFrame = 0, nextSham = 0;
        PowerPhasePoint? previous = null, previousPost = null;
        void Accept(PowerPhasePoint point)
        {
            if (point.Raw is 0 or ulong.MaxValue || point.Raw >> 32 == (point.Raw & uint.MaxValue) ||
                previous != null && (point.Tick <= previous.Tick || point.Raw < previous.Raw))
                throw new InvalidDataException("边界或空读计数无效、时钟或能量回退。");
            previous = point;
        }
        for (int slot = 0; slot < 18; slot++)
        {
            long due = Due(slot);
            string? middle = slot >= 10 && slot % 2 == 0 ? order[(slot - 10) / 2] : null;
            int start = nextFrame - 1;
            int? index = null;
            PowerPhasePoint first, pre, post, last;
            long q, finish;
            if (middle?[1] == 'S')
            {
                var s = shams[nextSham++];
                if (s.EnumerateObject().Count() != 11 || s.GetProperty("kind").GetString() != middle)
                    throw new InvalidDataException("空读记录与计划不符。");
                long Tick(string key) => s.GetProperty(key).GetInt64();
                PowerPhasePoint Point(string key, string raw) => new(Tick(key), s.GetProperty(raw).GetUInt64());
                first = Point("first", "a");
                pre = Point("pre", "b");
                post = Point("post", "c");
                last = Point("last", "d");
                q = Tick("q");
                finish = Tick("finish");
            }
            else
            {
                index = nextFrame++;
                var f = probe.Frames[index.Value];
                var split = f.Split!;
                first = new(f.BeforeTick, Convert.ToUInt64(f.BeforeRaw, 16));
                pre = new(split.PreEndTick, Convert.ToUInt64(split.PreEndRaw, 16));
                post = new(split.PostStartTick, Convert.ToUInt64(split.PostStartRaw, 16));
                last = new(f.AfterTick, Convert.ToUInt64(f.AfterRaw, 16));
                q = f.PmStartTick;
                finish = f.PmEndTick;
            }
            // Outer counters follow the temperature check / callback. Only inner markers and
            // the ten extra kernel points had a ten-millisecond acquisition deadline.
            if (first.Tick < due - Ms(240) || last.Tick < checked(due + Ms(240)))
                throw new InvalidDataException("外侧能量计数早于计划时刻。");
            At(pre.Tick, due);
            At(q, due);
            if (pre.Tick > q || finish < q || finish - q > Ms(50) || finish > post.Tick || post.Tick >= last.Tick)
                throw new InvalidDataException("中读或空读计时顺序异常，或回调超过 50 ms。");
            if (slot < 10)
            {
                List<PowerPhasePoint> series = [];
                for (int j = 0; j < Leads.Length; j++)
                {
                    if (j == 2) series.Add(first);
                    var item = extra[slot * Leads.Length + j];
                    long tick = item.GetProperty("tick").GetInt64();
                    string? raw = item.GetProperty("raw").GetString();
                    if (item.EnumerateObject().Count() != 4 || item.GetProperty("frame").GetInt32() != slot ||
                        item.GetProperty("leadMs").GetInt32() != Leads[j] || raw is not { Length: 18 } ||
                        !raw.StartsWith("0x", StringComparison.Ordinal) || raw.Contains('\0') ||
                        !ulong.TryParse(raw.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong value))
                        throw new InvalidDataException("边界计数的帧号、时点或原码不符。");
                    At(tick, due - Ms(Leads[j]));
                    if (slot % 5 is 1 or 3 && j > 0)
                    {
                        var pulse = pulses[slot / 5];
                        if (Leads[j - 1] > pulse.TargetMs && pulse.TargetMs > Leads[j])
                        {
                            var edges = slot % 5 == 1 ? pulse.StartTicks : pulse.StopTicks;
                            if (edges.Min() < series[^1].Tick || edges.Max() > tick)
                                throw new InvalidDataException("线程切换与相邻能量读取的顺序不符。");
                        }
                    }
                    series.Add(new(tick, value));
                }
                series.Add(pre);
                foreach (var point in series) Accept(point);
                // Short auxiliary slices are for the phase kernels only. Keep the ordinary CCX limits intact.
                int exponent = (int)(probe.EnergyUnit >> 8) & 31;
                for (int j = 1; j < series.Count; j++)
                {
                    var a = series[j - 1];
                    var b = series[j];
                    double watts = Math.ScaleB(b.Raw - a.Raw, -exponent) * hz / (b.Tick - a.Tick);
                    if (watts is <= 0 or > 2000) throw new InvalidDataException("短边界计数差无效。");
                }
                boundaries[slot] = series;
            }
            else { Accept(first); Accept(pre); }
            Accept(post);
            Accept(last);
            double Elapsed(PowerPhasePoint a, PowerPhasePoint b) => (b.Tick - a.Tick) * 1000d / hz;
            // Real frames already passed this check in PowerProbeFile. Include the sham gap as well.
            if (index == null && CcxEnergy.Measure(probe.EnergyUnit, first.Raw, last.Raw, Elapsed(first, last)).Reason != null)
                throw new InvalidDataException("空读整段能量无效。");
            if (CcxEnergy.Measure(probe.EnergyUnit, first.Raw, pre.Raw, Elapsed(first, pre)).Reason != null ||
                CcxEnergy.Measure(probe.EnergyUnit, post.Raw, last.Raw, Elapsed(post, last)).Reason != null ||
                previousPost != null && CcxEnergy.BetweenRequests(probe.EnergyUnit, previousPost.Raw, pre.Raw,
                    Elapsed(previousPost, pre)).Reason != null)
                throw new InvalidDataException("相位网格的分窗能量或半程计数无效。");
            previousPost = post;
            if (middle != null) arms.Add(new(middle, start, index, nextFrame, pre, post, q, finish));
        }
        return new(probe, hash, id, workload, group, pulses, boundaries, arms);
    }

    // Check an affine recurrence in logarithmic time, independent of the claimed workload size.
    internal static uint Advance(uint value, long count)
    {
        unchecked
        {
            uint a = 1664525, b = 1013904223;
            for (; count > 0; count >>= 1)
            {
                if ((count & 1) != 0) value = a * value + b;
                b = a * b + b;
                a *= a;
            }
            return value;
        }
    }
}
