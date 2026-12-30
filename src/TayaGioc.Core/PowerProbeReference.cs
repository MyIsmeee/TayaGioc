using System.Text.Json;

namespace TayaGioc.Core;

/// <summary>One declared source per file. A timestamp identifies a host request, never a firmware sample.</summary>
public static class PowerProbeReference
{
    private static readonly PowerReference.Field[] Fields =
    [
        .. PowerReference.Fields.DistinctBy(f => f.Quantity),
        new("socketPower", "W", 26, true),
        new("vddPower", "W", 51, true), new("socPower", "W", 56, true), new("miscPower", "W", 61, true)
    ];

    // Submit competing offsets to the same observation, even when their usual labels differ.
    private static int[] Candidates(int index) => index switch
    {
        3 or 26 => [3, 26, 277],
        9 or 50 => [9, 50],
        48 or 49 => [48, 49],
        53 or 54 => [53, 54],
        58 or 59 => [58, 59],
        _ => [index]
    };

    public static object Template(PowerProbeFile probe) => new
    {
        schemaVersion = 1, probeSha256 = probe.Sha256, cpuName = probe.CpuName,
        smuVersion = probe.SmuVersion, tableVersion = probe.TableVersion, disabledMask = probe.DisabledMask,
        sourceKind = "", source = "", basis = "",
        readings = Fields.Select(f => new
        {
            frameIndex = (int?)null, quantity = f.Quantity, unit = f.Unit,
            start = "", end = "", windowKind = "", timingUncertaintyMs = (double?)null,
            value = (double?)null, uncertainty = (double?)null
        }).ToArray()
    };

    public static object Compare(PowerProbeFile probe, string path) => PowerReference.Validate(() =>
    {
        var (json, digest) = PowerReference.Read(path, 256 * 1024);
        using var doc = PowerReference.Parse(json);
        var root = doc.RootElement;
        if (root.EnumerateObject().Count() != 10 || root.GetProperty("schemaVersion").GetInt32() != 1 ||
            !probe.Sha256.Equals(root.GetProperty("probeSha256").GetString(), StringComparison.OrdinalIgnoreCase) ||
            root.GetProperty("cpuName").GetString() != probe.CpuName ||
            root.GetProperty("smuVersion").GetUInt32() != probe.SmuVersion ||
            root.GetProperty("tableVersion").GetUInt32() != probe.TableVersion ||
            root.GetProperty("disabledMask").GetByte() != probe.DisabledMask)
            throw new InvalidDataException("请核对分帧模板版本、实验报告摘要与平台标识。");

        string sourceKind = PowerReference.Text(root, "sourceKind");
        string source = PowerReference.Text(root, "source"), basis = PowerReference.Text(root, "basis");
        if (sourceKind is not ("documentedReadback" or "externalInstrument"))
            throw new InvalidDataException("需要有依据的直接读回或独立仪器记录。");

        var readings = root.GetProperty("readings");
        if (readings.GetArrayLength() < 1 || readings.GetArrayLength() > probe.Frames.Count * Fields.Length)
            throw new InvalidDataException("请保留实际读回，每帧每个物理量最多一次。");
        HashSet<(int, string)> seen = [];
        List<object> rows = [];
        foreach (var reading in readings.EnumerateArray())
        {
            string quantity = PowerReference.Text(reading, "quantity"), unit = PowerReference.Text(reading, "unit");
            var field = Fields.SingleOrDefault(f => f.Quantity == quantity);
            int frameIndex = reading.GetProperty("frameIndex").GetInt32();
            if (reading.EnumerateObject().Count() != 9 || field == null || field.Unit != unit ||
                sourceKind == "externalInstrument" && !field.Physical ||
                frameIndex < 0 || frameIndex >= probe.Frames.Count || !seen.Add((frameIndex, quantity)))
                throw new InvalidDataException("请核对帧号、物理量、单位、来源类别和重复项。");
            var frame = probe.Frames[frameIndex];
            var (value, uncertainty) = PowerReference.Measurement(reading, unit);
            var start = PowerReference.Time(reading, "start");
            var end = PowerReference.Time(reading, "end");
            string windowKind = PowerReference.Text(reading, "windowKind");
            double timingUncertaintyMs = reading.GetProperty("timingUncertaintyMs").GetDouble();
            if (start >= end || frame.PmStart >= frame.PmEnd || start >= frame.PmEnd || end <= frame.PmStart ||
                windowKind is not ("direct" or "mean" or "peak") ||
                !double.IsFinite(timingUncertaintyMs) || timingUncertaintyMs < 0)
                throw new InvalidDataException("需要采样方式、非负时钟误差和与指定主机请求有正重叠的真实读回时段。");
            if (probe.Frames.Any(f => f.Index != frameIndex &&
                (start - f.PmEnd).TotalMilliseconds < timingUncertaintyMs &&
                (f.PmStart - end).TotalMilliseconds < timingUncertaintyMs))
                throw new InvalidDataException("计入时钟误差后读回可能跨越其他请求，无法分配给单帧。");

            var overlap = (end < frame.PmEnd ? end : frame.PmEnd) - (start > frame.PmStart ? start : frame.PmStart);
            double pmUtcMs = (frame.PmEnd - frame.PmStart).TotalMilliseconds;
            double pmRequestMs = (frame.PmEndTick - frame.PmStartTick) * 1000d / probe.TickFrequency;
            long outerTicks = frame.Split is { } split ? split.PostStartTick - split.PreEndTick :
                frame.AfterTick - frame.BeforeTick;
            // UTC readings include timestamp-call overhead but must still fit the enclosing counter interval.
            bool consistent = pmUtcMs <= outerTicks * 1000d / probe.TickFrequency;
            // Either end could account for the entire discrepancy, including a compressed UTC span.
            double marginMs = timingUncertaintyMs + Math.Abs(pmUtcMs - pmRequestMs);
            bool contained = consistent && (start - frame.PmStart).TotalMilliseconds >= marginMs &&
                (frame.PmEnd - end).TotalMilliseconds >= marginMs;
            string? exclusion = !consistent ? "UTC 请求时长超过单调时钟外侧计数间隔" :
                !contained ? "计入时钟误差后未完整落在请求内" :
                windowKind != "direct" ? "区间均值或峰值不能与未知窗口的候选直接配对" : null;
            var candidates = Candidates(field.Index).Select(index =>
                CompareCell(frame.Evidence!, index, value, uncertainty, exclusion)).ToArray();
            rows.Add(new
            {
                frameIndex, quantity, unit, value, uncertainty, start, end, windowKind, timingUncertaintyMs,
                pmStart = frame.PmStart, pmEnd = frame.PmEnd, overlapMs = overlap.TotalMilliseconds,
                pmUtcMs, pmRequestMs, marginMs, contained, exclusion, candidates
            });
        }
        return new
        {
            schemaVersion = 1, probeSha256 = probe.Sha256, referenceSha256 = digest,
            sourceKind, source, basis, rows,
            note = "只按声明核对数值和主机请求窗口。来源独立性、固件采样时刻和候选含义仍需另证。"
        };
    });

    private static object CompareCell(SmuPowerEvidence evidence, int index, double value, double uncertainty,
        string? exclusion)
    {
        var cell = evidence.Power.Cells.SingleOrDefault(c => c.Index == index);
        var word = cell == null ? evidence.Cells.Single(c => c.Index == index) : null;
        float? candidate = cell?.Value ?? word?.Value;
        double? difference = exclusion == null ? candidate - value : null;
        return new
        {
            index, rawBits = cell?.RawBits ?? word!.RawBits, candidate, reason = cell?.Reason ?? word?.Reason,
            candidateMinusReference = difference,
            withinDeclaredUncertainty = difference is double d ? Math.Abs(d) <= uncertainty : (bool?)null
        };
    }
}
