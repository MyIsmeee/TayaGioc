using System.Globalization;
using System.Text.Json;

namespace TayaGioc.Core;

public sealed record EdcSlot(int Slot, string Kind, int? Frame, long First, long Pre, long Q, long Finish,
    long Post, long Last, ulong A, ulong B, ulong C, ulong D, long? UpdateStart, long? UpdateEnd,
    bool? PriorMatchesPrevious);

public sealed record EdcPulse(string Kind, long[] StartTicks, long[] StopTicks, long RiseTick, ulong RiseRaw,
    long FallTick, ulong FallRaw);

/// <summary>One offline four-arm experiment. Only slots with a frame requested a new PM copy.</summary>
public sealed record EdcFile(PowerProbeFile Probe, string Sha256, string ExperimentId, string Workload,
    int Group, int LagMs, long OriginTick, IReadOnlyList<EdcSlot> Slots, IReadOnlyList<EdcPulse> Pulses)
{
    private static readonly (int LagMs, string Order)[] Schedule =
    [
        (2400, "SCDR"), (300, "CRSD"), (1900, "CRSD"), (800, "SCDR"),
        (300, "DSRC"), (2400, "RDCS"), (800, "RDCS"), (1900, "DSRC")
    ];

    public static EdcFile Open(PowerProbeFile probe, string path) =>
        (EdcFile)PowerReference.Validate(() => Decode(probe, path));

    private static EdcFile Decode(PowerProbeFile probe, string path)
    {
        var (json, hash) = PowerReference.Read(path, 512 * 1024);
        using var doc = PowerReference.Parse(json);
        return Decode(probe, doc.RootElement, hash);
    }

    internal static EdcFile Decode(PowerProbeFile probe, JsonElement root, string hash)
    {
        string id = PowerReference.Text(root, "experimentId"), workload = PowerReference.Text(root, "workload");
        int group = root.GetProperty("group").GetInt32(), lag = root.GetProperty("lagMs").GetInt32();
        long origin = root.GetProperty("originTick").GetInt64(), hz = probe.TickFrequency;
        var jobs = root.GetProperty("pulses");
        var data = root.GetProperty("slots");
        if (root.EnumerateObject().Count() != 12 || root.GetProperty("schemaVersion").GetInt32() != 1 ||
            !probe.Sha256.Equals(root.GetProperty("probeSha256").GetString(), StringComparison.OrdinalIgnoreCase) ||
            group is < 0 or >= 8 || lag != Schedule[group].LagMs || origin < 0 || hz <= 0 ||
            root.GetProperty("tickFrequency").GetInt64() != hz || root.GetProperty("spacingMs").GetInt32() != 1600 ||
            workload != "Integer-LCG-v1 2 workers" || root.GetProperty("workers").GetInt32() != 2 ||
            data.GetArrayLength() != 18 || jobs.GetArrayLength() != 4 || probe.Frames.Count != 16 ||
            probe.ExtraWords.Count != 16 || probe.Frames.Any(f => f.Split == null || f.Evidence == null))
            throw new InvalidDataException("请核对 EDC 记录的版本、分窗实验摘要、扩展原码、负载和分组计划。");
        if (probe.EmiFrames.Count > 18 || probe.EmiFrames.Count is > 0 and < 18 && probe.EmiFailure == null)
            throw new InvalidDataException("EMI 轮次不完整或超过 18 个计划槽。");

        long Ms(int ms) => checked((long)((Int128)ms * hz / 1000));
        long Due(int slot) => checked(origin + Ms(slot * 1600));
        void At(long tick, long target)
        {
            if (target < 0 || tick < target || tick - target > Ms(10))
                throw new InvalidDataException("EDC 动作早于计划或迟到超过 10 ms。");
        }

        List<EdcSlot> slots = [];
        List<EdcPulse> pulses = [];
        string order = Schedule[group].Order;
        int nextFrame = 0;
        uint[]? previous = null;
        long lastTick = -1;
        ulong lastRaw = 0;
        void Accept(long tick, ulong raw)
        {
            if (tick <= lastTick || raw < lastRaw || raw is 0 or ulong.MaxValue || raw >> 32 == (raw & uint.MaxValue))
                throw new InvalidDataException("EDC 时标或能量计数回退，或计数原码无效。");
            lastTick = tick;
            lastRaw = raw;
        }
        void Energy(long start, ulong before, long stop, ulong after, bool between = false)
        {
            double ms = (stop - start) * 1000d / hz;
            var energy = between ? CcxEnergy.BetweenRequests(probe.EnergyUnit, before, after, ms)
                : CcxEnergy.Measure(probe.EnergyUnit, before, after, ms);
            if (energy.Reason != null) throw new InvalidDataException($"EDC 区间无效。{energy.Reason}");
        }
        for (int i = 0; i < 18; i++)
        {
            int role = i < 2 ? -1 : (i - 2) % 4;
            string kind = role == -1 ? "B" : order[(i - 2) / 4].ToString();
            bool cache = role == 2 && kind == "C", sham = role == 2 && kind == "S";
            int? frame = cache || sham ? null : nextFrame++;
            long due = Due(i);
            if (role == (lag > 1600 ? 2 : 3))
            {
                long fall = checked(due + Ms((3 - role) * 1600 - lag));
                var job = jobs[pulses.Count];
                if (job.EnumerateObject().Count() != 10 || job.GetProperty("group").GetInt32() != group ||
                    job.GetProperty("kind").GetString() != kind)
                    throw new InvalidDataException("脉冲分组或顺序不符。");
                JsonElement Pair(string key)
                {
                    var pair = job.GetProperty(key);
                    if (pair.GetArrayLength() != 2) throw new InvalidDataException("需要两条工作线程的记录。");
                    return pair;
                }
                long[] Ticks(string key) => Pair(key).EnumerateArray().Select(v => v.GetInt64()).ToArray();
                var pulse = new EdcPulse(kind, Ticks("startTicks"), Ticks("stopTicks"),
                    job.GetProperty("riseTick").GetInt64(), Hex(job.GetProperty("riseRaw"), 16),
                    job.GetProperty("fallTick").GetInt64(), Hex(job.GetProperty("fallRaw"), 16));
                At(pulse.RiseTick, fall - Ms(500));
                At(pulse.FallTick, fall);
                var counts = Pair("iterations");
                var sums = Pair("sums");
                for (int worker = 0; worker < 2; worker++)
                {
                    At(pulse.StartTicks[worker], fall - Ms(500));
                    At(pulse.StopTicks[worker], fall);
                    long count = counts[worker].GetInt64();
                    if (pulse.StartTicks[worker] < pulse.RiseTick || pulse.StopTicks[worker] > pulse.FallTick ||
                        count <= 0 || count % 16384 != 0 ||
                        PowerPhaseFile.Advance((uint)worker + 1, count) != sums[worker].GetUInt32())
                        throw new InvalidDataException("脉冲边界、工作量或整数末值不符。");
                }
                Accept(pulse.RiseTick, pulse.RiseRaw);
                Accept(pulse.FallTick, pulse.FallRaw);
                Energy(pulse.RiseTick, pulse.RiseRaw, pulse.FallTick, pulse.FallRaw);
                pulses.Add(pulse);
            }

            var item = data[i];
            long Tick(string key) => item.GetProperty(key).GetInt64();
            long? Optional(string key) => item.GetProperty(key).ValueKind == JsonValueKind.Null ? null : Tick(key);
            ulong Counter(string key) => Hex(item.GetProperty(key), 16);
            if (item.EnumerateObject().Count() != 17 || item.GetProperty("slot").GetInt32() != i ||
                item.GetProperty("kind").GetString() != kind || Optional("frame") != frame)
                throw new InvalidDataException("EDC 槽号、分组顺序或真实请求帧号不符。");
            var prior = Prefix(item.GetProperty("prior"));
            var current = Prefix(item.GetProperty("current"));
            var slot = new EdcSlot(i, kind, frame, Tick("first"), Tick("pre"), Tick("q"), Tick("finish"),
                Tick("post"), Tick("last"), Counter("a"), Counter("b"), Counter("c"), Counter("d"),
                Optional("updateStart"), Optional("updateEnd"),
                previous == null || prior == null ? null : prior.AsSpan().SequenceEqual(previous));
            if ((prior == null) != sham || frame.HasValue != (current != null) ||
                frame.HasValue != slot.UpdateStart.HasValue || frame.HasValue != slot.UpdateEnd.HasValue)
                throw new InvalidDataException("空等、缓存读取或刷新记录的副本和时标不符。");

            Accept(slot.First, slot.A);
            Accept(slot.Pre, slot.B);
            Accept(slot.Post, slot.C);
            Accept(slot.Last, slot.D);
            At(slot.Pre, due);
            At(slot.Q, due);
            if (slot.First < due - Ms(240) || slot.Last < checked(due + Ms(240)) ||
                slot.First - (due - Ms(240)) > Ms(20) || slot.Last - (due + Ms(240)) > Ms(20) ||
                slot.Pre > slot.Q || slot.Q > slot.Finish || slot.Finish > slot.Post ||
                slot.Finish - slot.Q > Ms(50) || sham && slot.Finish - slot.Q < (Int128)hz * 7 / 10000 ||
                slot.UpdateStart < slot.Q || slot.UpdateEnd < slot.UpdateStart || slot.UpdateEnd > slot.Finish)
                throw new InvalidDataException("EDC 请求、缓存、空等或刷新时标异常。");
            Energy(slot.First, slot.A, slot.Last, slot.D);
            Energy(slot.First, slot.A, slot.Pre, slot.B);
            Energy(slot.Post, slot.C, slot.Last, slot.D);
            if (i > 0) Energy(slots[^1].Post, slots[^1].C, slot.Pre, slot.B, true);
            if (frame is int index)
            {
                if (current.AsSpan().SequenceEqual(prior) || current.AsSpan().SequenceEqual(previous))
                    throw new InvalidDataException("请求后没有取得变化的 PM 副本。");
                Match(probe.Frames[index], probe.ExtraWords[index], slot, current!);
                previous = current;
            }
            if (i < probe.EmiFrames.Count)
            {
                var emi = probe.EmiFrames[i];
                if (i > 0 && emi.Sequence - 1 != probe.EmiFrames[i - 1].Sequence ||
                    emi.Readings.Any(r => r.EndQpc > 0 &&
                        (r.StartQpc < slot.Post || r.StartQpc < checked(due + Ms(100)) || r.EndQpc > slot.Last)))
                    throw new InvalidDataException("EMI 轮次不连续或实际读取时段超出对应槽。");
            }
            slots.Add(slot);
        }
        return new(probe, hash, id, workload, group, lag, origin, slots.AsReadOnly(), pulses.AsReadOnly());
    }

    private static ulong Hex(JsonElement item, int digits)
    {
        string? text = item.GetString();
        if (text == null || text.Length != digits + 2 || !text.StartsWith("0x", StringComparison.Ordinal) ||
            text.Contains('\0') || !ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out ulong value))
            throw new InvalidDataException($"EDC 原码须为 0x 开头的 {digits} 位十六进制数。");
        return value;
    }

    // Keep all bits, including unused fields, only for exact copy comparisons.
    private static uint[]? Prefix(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Null) return null;
        if (item.GetArrayLength() != SmuLayout.PrefixBytes / sizeof(uint))
            throw new InvalidDataException("PM 前缀长度不符。");
        var words = item.EnumerateArray().Select(x => (uint)Hex(x, 8)).ToArray();
        if (words.All(x => x == 0) || words.All(x => x == uint.MaxValue))
            throw new InvalidDataException("PM 前缀全零或全一。");
        return words;
    }

    private static void Match(PowerProbeFrame frame, PowerExtra extra, EdcSlot slot, uint[] current)
    {
        var split = frame.Split!;
        var evidence = frame.Evidence!;
        if (frame.Index != slot.Frame || frame.BeforeTick != slot.First || frame.AfterTick != slot.Last ||
            frame.PmStartTick != slot.Q || frame.PmEndTick != slot.Finish ||
            split.PreEndTick != slot.Pre || split.PostStartTick != slot.Post ||
            frame.BeforeRaw != PowerProbeSeries.Hex(slot.A) || frame.AfterRaw != PowerProbeSeries.Hex(slot.D) ||
            split.PreEndRaw != PowerProbeSeries.Hex(slot.B) || split.PostStartRaw != PowerProbeSeries.Hex(slot.C))
            throw new InvalidDataException("EDC 实读时标或能量原码与分窗报告不符。");
        if (extra.Index != slot.Frame || current[220] != extra.D220 || current[278] != extra.D278 ||
            evidence.Power.Cells.Any(c => current[c.Index] != c.RawBits || c.Value == null) ||
            evidence.Cells.Any(c => current[c.Index] != c.RawBits || c.Value == null))
            throw new InvalidDataException("EDC 实读 PM 原码与报告不符或含缺测。");
    }
}
