using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

/// <summary>Compare two scans around each EMI read. No hardware or timing calls during analysis.</summary>
public static class CoreCounters
{
    private static readonly JsonSerializerOptions Required = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 16
    };

    public static CoreCounterReport Open(string path)
    {
        var (json, hash) = PowerReference.Read(path, 2 * 1024 * 1024);
        try
        {
            var capture = JsonSerializer.Deserialize<CoreCounterCapture>(json, Required)
                ?? throw new InvalidDataException("缺少分核计数记录。");
            return Analyze(capture) with { Sha256 = hash };
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("分核计数原码格式错误，请检查缺失、重复或多余的字段及数值类型。", ex);
        }
    }

    public static CoreCounterReport Analyze(CoreCounterCapture capture)
    {
        if (capture is not { Frequency: >= 1000 and <= 10_000_000_000, Rounds.Length: 33 or 129,
            Signature: { Vendor: "AuthenticAMD", Family: 0x1A, Model: 0x44, Stepping: 0 } })
            throw new InvalidDataException("需要 Family 1Ah Model 44h B0、有效时钟和完整的 33 或 129 轮分核记录。");
        var threads = CoreMapping.Threads(capture.Initial);
        var final = CoreMapping.Threads(capture.Final);
        if (threads.Any(t => t.Value != final[t.Key] || t.Value.Id.AmdCore is not (>= 0 and <= 7)) ||
            capture.Initial.Where((c, i) => !c.Logical.SequenceEqual(capture.Final[i].Logical)).Any())
            throw new InvalidDataException("前后拓扑、SMT 顺序或 AMD Core ID 不符合分核计数方案。");
        if (capture.Units is not { Length: 12 } || capture.Units.Any(u => u != capture.Units[0] ||
            (u & ~0x000F_1F0FUL) != 0 || ((u >> 8) & 31) == 0))
            throw new InvalidDataException("需要 12 个一致的 C001_0299 原码，保留位须为空且能量单位指数非零。");

        long hz = capture.Frequency;
        var rounds = capture.Rounds;
        var envelopes = new CoreCounterEnvelope[rounds.Length];
        var intervals = new CoreCounterInterval[rounds.Length - 1];
        HashSet<CoreEmiSource> sources = [];
        var reads = new ulong[12, 2];
        for (int i = 0; i < rounds.Length; i++)
        {
            var r = rounds[i];
            if (r is not { Before.Length: 12, After.Length: 12 })
                throw new InvalidDataException($"第 {i + 1} 轮需要前后各 12 个分核读数。");
            EmiEnergy.Validate(r.Frame);
            if (r.Frame.Frequency != hz || r.Frame.SessionId != rounds[0].Frame.SessionId ||
                r.Frame.Sequence != i + 1 || r.Frame.Readings.Length > 32 || r.Frame.Readings.Any(t => t.Name.Length > 128))
                throw new InvalidDataException($"第 {i + 1} 轮 EMI 会话、序号、时钟或通道记录不符。");

            List<string> reasons = [];
            long last = 0;
            var next = new ulong[12, 2];
            void Scan(CoreCounterPoint[] points, int side)
            {
                for (int k = 0; k < 12; k++)
                {
                    int lp = (i + side) % 2 == 0 ? k : 11 - k;
                    var point = points[k];
                    if (point == null || point.Id != threads[lp].Id || point.Start < last || point.End < point.Start)
                        throw new InvalidDataException($"第 {i + 1} 轮 LP {lp} 的身份、读取顺序或时标不符。");
                    last = point.End;
                    next[lp, side] = point.Raw;
                    if (point.Raw is 0 or ulong.MaxValue || side == 1 && point.Raw < next[lp, 0])
                        reasons.Add($"LP {lp} 的核心计数无效或轮内回退");
                }
            }
            Scan(r.Before, 0);
            long start = r.Before[0].Start;
            if (i != 0 && start - envelopes[i - 1].End < hz)
                throw new InvalidDataException($"第 {i + 1} 轮与前轮重叠或间隔不足 1 秒。");
            foreach (var reading in r.Frame.Readings.Where(t => t.Name.Length != 0).DistinctBy(t => t.Device)
                         .OrderBy(t => t.StartQpc).ThenBy(t => t.EndQpc))
            {
                if (reading.StartQpc < last)
                    throw new InvalidDataException($"第 {i + 1} 轮 EMI 与前读或另一设备的读取时段重叠。");
                last = reading.EndQpc;
            }
            Scan(r.After, 1);
            if ((Int128)(last - start) * 50 > hz) reasons.Add("总包络超过 20 ms");
            if (r.Frame.Reason != null) reasons.Add(r.Frame.Reason);
            envelopes[i] = new(i, start, last, (last - start) * 1000d / hz, [.. reasons]);

            var values = EmiEnergy.Difference(i == 0 ? null : rounds[i - 1].Frame, r.Frame)
                .Where(v => v is { Package: 0, Core: >= 0 and < 6 }).ToArray();
            foreach (var v in values)
            {
                var t = v.Reading;
                sources.Add(new(v.Core!.Value, t.Device, t.Channel, t.Version, t.Oem, t.Model, t.Revision, t.Name));
            }
            if (i > 0) intervals[i - 1] = Interval(i - 1, intervals.Length / 2, reads, next,
                envelopes[i - 1], envelopes[i], values);
            reads = next;
        }

        var cores = capture.Initial.OrderBy(c => c.WindowsCore).ToArray();
        int exponent = (int)((capture.Units[0] >> 8) & 31);
        var quantization = Quantization(intervals);
        bool conflict = sources.DistinctBy(t => t.Core).Count() != sources.Count;
        return new(null, capture.Signature, hz, cores, capture.Units[0], exponent,
            [.. sources.OrderBy(t => t.Core).ThenBy(t => t.Device).ThenBy(t => t.Channel)], envelopes, intervals,
            quantization, CoreCounterScoring.Score(cores, intervals, exponent, conflict, null),
            CoreCounterScoring.Score(cores, intervals, exponent, conflict, quantization));
    }

    private static CoreCounterInterval Interval(int index, int split, ulong[,] first, ulong[,] last,
        CoreCounterEnvelope a, CoreCounterEnvelope b, EmiPower[] values)
    {
        List<string> reasons = [.. a.Exclusions.Select(r => $"前轮：{r}"), .. b.Exclusions.Select(r => $"后轮：{r}")];
        var ranges = new CoreCounterRange[12];
        for (int lp = 0; lp < 12; lp++)
        {
            ulong left = first[lp, 0], innerLeft = first[lp, 1], innerRight = last[lp, 0], right = last[lp, 1];
            if (left == 0 || right == ulong.MaxValue || left > innerLeft || innerLeft > innerRight || innerRight > right)
            {
                string reason = $"LP {lp} 的核心计数无效或回退";
                reasons.Add(reason);
                ranges[lp] = new(lp, null, null, reason);
            }
            else ranges[lp] = new(lp, innerRight - innerLeft, right - left, null);
        }
        var emi = new CoreCounterDelta[6];
        for (int c = 0; c < 6; c++)
        {
            var matches = values.Where(t => t.Core == c).ToArray();
            string? reason = matches.Length == 0 ? "缺少通道" : matches.Length > 1 ? "同一计量域存在重名通道" :
                matches[0].Reading.Name != $"RAPL_Package0_Core{c}_CORE" ? "通道名不符合方案" : matches[0].Reason;
            if (reason != null)
            {
                reasons.Add($"EMI Core{c}：{reason}");
                emi[c] = new(c, null, null, null, reason);
                continue;
            }
            // 15 μJ corresponds to 12500/3 pWh. Work in thirds of a pWh before conversion.
            ulong delta = matches[0].DeltaPWh!.Value;
            ulong remainder = (delta % 12500) * 3 % 12500;
            emi[c] = new(c, delta, matches[0].Delta100ns, Math.Min(remainder, 12500 - remainder) / 3d, null);
        }
        return new(index, index / split, ranges, emi, [.. reasons]);
    }

    private static CoreCounterQuantization Quantization(CoreCounterInterval[] intervals)
    {
        // Include adjacent EMI deltas even when a slow MSR scan excludes their comparison window.
        var values = intervals.SelectMany(w => w.Emi).Select(c => c.DistancePWh).OfType<double>().ToArray();
        int expected = intervals.Length * 6;
        double? maximum = values.Length == 0 ? null : values.Max();
        string? reason = values.Length != expected ? "未取得所有相邻区间的六通道 EMI 差分" :
            maximum > 1 ? "能量增量偏离 15 µJ 整数倍超过 1 pWh" : null;
        return new(expected, values.Length, maximum, reason == null, reason);
    }
}
