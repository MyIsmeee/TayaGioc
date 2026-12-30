using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace TayaGioc.Core;

/// <summary>Offline replay of a complete probe. Only the captured words and times supply measurements.</summary>
public sealed record PowerProbeFile(string Sha256, string CpuName, uint SmuVersion, uint TableVersion,
    byte DisabledMask, long TickFrequency, IReadOnlyList<PowerProbeFrame> Frames)
{
    private static readonly JsonSerializerOptions Required = new() { RespectRequiredConstructorParameters = true };
    internal ulong EnergyUnit { get; init; }
    public IReadOnlyList<EmiFrame> EmiFrames { get; private init; } = [];
    public string? EmiFailure { get; private init; }
    public IReadOnlyList<PowerExtra> ExtraWords { get; private init; } = [];

    // Counters were canonicalized as full-width uppercase hexadecimal by Decode.
    internal bool Follows(PowerProbeFile previous) =>
        previous.TickFrequency == TickFrequency && previous.DisabledMask == DisabledMask &&
        previous.SmuVersion == SmuVersion && previous.TableVersion == TableVersion &&
        previous.CpuName == CpuName && previous.EnergyUnit == EnergyUnit &&
        string.CompareOrdinal(previous.Frames[^1].AfterRaw, Frames[0].BeforeRaw) <= 0 &&
        previous.Frames[^1].AfterTick < Frames[0].BeforeTick &&
        Frames[0].PmStartTick - previous.Frames[^1].PmEndTick >= TickFrequency &&
        previous.Frames[^1].PmEnd < Frames[0].PmStart;

    public static PowerProbeFile Open(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    public static PowerProbeFile Parse(byte[] utf8)
    {
        using var file = new MemoryStream(utf8, writable: false);
        return Read(file);
    }

    private static PowerProbeFile Read(Stream file)
    {
        var (json, digest) = PowerReference.Read(file, 1024 * 1024);
        try
        {
            using var doc = PowerReference.Parse(json);
            var root = doc.RootElement;
            var frames = root.GetProperty("Frames");
            int version = root.GetProperty("SchemaVersion").GetInt32();
            if (root.GetProperty("ReportType").GetString() != "TayaGioc.PowerProbe" ||
                version is not (1 or 2) || !root.GetProperty("Complete").GetBoolean() ||
                root.GetProperty("StopReason").ValueKind != JsonValueKind.Null ||
                frames.GetArrayLength() != PowerProbeSeries.Limit)
                throw new InvalidDataException("需要完整的 16 帧供电实验原始报告（版本 1 或 2）。");

            string name = root.GetProperty("CpuName").GetString() ?? "";
            var signature = root.GetProperty("Signature").Deserialize<CpuSignature>(Required);
            uint firmware = root.GetProperty("SmuVersion").GetUInt32();
            uint table = root.GetProperty("TableVersion").GetUInt32();
            byte mask = root.GetProperty("DisabledMask").GetByte();
            if (signature is not { Stepping: 0 } || !signature.Matches9600X(name) ||
                firmware >> 16 != 0x62 || table != SmuLayout.TableVersion || BitOperations.PopCount((uint)mask) != 2)
                throw new InvalidDataException("处理器签名、SMU 固件、PM 表版本或禁用掩码与 9600X B0 不符。");

            long frequency = root.GetProperty("TickFrequency").GetInt64();
            if (frequency <= 0) throw new InvalidDataException("单调时钟频率须为正。");
            ulong unit = Register(root, "UnitRaw");
            List<PowerProbeFrame> decoded = [];
            ulong? previous = null;
            foreach (var frame in frames.EnumerateArray())
            {
                ulong before = Register(frame, "BeforeRaw"), after = Register(frame, "AfterRaw");
                if (before < previous) throw new InvalidDataException("相邻帧间 L3 CCX 能量计数回退。");
                decoded.Add(Decode(frame, decoded.Count, decoded.LastOrDefault(), frequency, unit, version, before, after));
                previous = after;
            }
            var emi = ReadEmi(root, version, frequency, decoded);
            return new(digest, name, firmware, table, mask, frequency, decoded.AsReadOnly())
            {
                EnergyUnit = unit, EmiFrames = emi, ExtraWords = PowerExtra.Read(root, version),
                EmiFailure = root.TryGetProperty("EmiFailure", out var failure) && failure.ValueKind != JsonValueKind.Null
                    ? PowerReference.Text(root, "EmiFailure") : null
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
            or ArgumentException or OverflowException or FormatException)
        {
            throw new InvalidDataException("供电实验报告格式错误，请检查缺失项、重复字段与数据类型。", ex);
        }
    }

    private static IReadOnlyList<EmiFrame> ReadEmi(JsonElement root, int version, long frequency, List<PowerProbeFrame> frames)
    {
        if (!root.TryGetProperty("EmiFrames", out var items) || items.ValueKind == JsonValueKind.Null) return [];
        if (version != 2 || items.GetArrayLength() > 64)
            throw new InvalidDataException("EMI 记录须来自同一份 v2 分窗实验，最多 64 轮。");
        List<EmiFrame> result = [];
        long last = frames[0].BeforeTick;
        foreach (var item in items.EnumerateArray())
        {
            var frame = item.Deserialize<EmiFrame>(Required) ?? throw new InvalidDataException("EMI 采样轮次缺失。");
            EmiEnergy.Validate(frame);
            if (frame.Readings.Length > 32 || frame.Readings.Any(r => r.Name.Length > 128))
                throw new InvalidDataException("实验文件每轮最多 32 个 EMI 通道，通道名最多 128 个字符。");
            if (frame.Frequency != frequency || result.Count != 0 &&
                (frame.SessionId != result[0].SessionId || frame.Sequence <= result[^1].Sequence))
                throw new InvalidDataException("EMI 时钟频率、会话或轮次顺序不符。");
            var timed = frame.Readings.Where(r => r.EndQpc > 0).ToArray();
            if (timed.Length != 0)
            {
                foreach (var r in timed.DistinctBy(r => r.Device).OrderBy(r => r.StartQpc).ThenBy(r => r.EndQpc))
                {
                    if (r.StartQpc < last || r.EndQpc > frames[^1].AfterTick)
                        throw new InvalidDataException("EMI 主机测量时段重叠、回退或超出实验范围。");
                    last = r.EndQpc;
                }
            }
            result.Add(frame);
        }
        return result.AsReadOnly();
    }

    private static PowerProbeFrame Decode(JsonElement frame, int index, PowerProbeFrame? prior,
        long frequency, ulong unit, int version, ulong before, ulong after)
    {
        long first = frame.GetProperty("BeforeTick").GetInt64();
        long start = frame.GetProperty("PmStartTick").GetInt64();
        long end = frame.GetProperty("PmEndTick").GetInt64();
        long last = frame.GetProperty("AfterTick").GetInt64();
        var utcStart = PowerReference.Time(frame, "PmStart");
        var utcEnd = PowerReference.Time(frame, "PmEnd");
        if (frame.GetProperty("Index").GetInt32() != index || frame.GetProperty("Reason").ValueKind != JsonValueKind.Null ||
            first < 0 || start <= first || end < start || last <= end || utcEnd < utcStart ||
            prior != null && (first < prior.AfterTick || start - prior.PmEndTick < frequency || utcStart < prior.PmEnd))
            throw new InvalidDataException($"第 {index + 1} 帧不完整、计时顺序错误或 PM 请求间隔不足一秒。");

        // The gap between frames has no coverage. Recompute only the bracketed interval.
        var energy = CcxEnergy.Measure(unit, before, after, (last - first) * 1000d / frequency);
        if (energy.Reason != null) throw new InvalidDataException($"第 {index + 1} 帧 · {energy.Reason}");
        PowerProbeSplit? split = null;
        if (version == 2)
        {
            var data = frame.GetProperty("Split");
            long preTick = data.GetProperty("PreEndTick").GetInt64();
            long postTick = data.GetProperty("PostStartTick").GetInt64();
            ulong pre = Register(data, "PreEndRaw"), post = Register(data, "PostStartRaw");
            if (preTick <= first || preTick > start || postTick < end || postTick >= last || post < pre)
                throw new InvalidDataException($"第 {index + 1} 帧的分窗计时或能量计数顺序错误。");
            split = PowerProbeSplit.Measure(unit, before, pre, post, after, first, preTick, postTick, last, frequency);
            if (!split.BeforeRequest.Joules.HasValue || !split.AfterRequest.Joules.HasValue)
                throw new InvalidDataException($"第 {index + 1} 帧的分窗能量无效。");
        }
        else if (frame.TryGetProperty("Split", out var unexpected) && unexpected.ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("版本 1 的供电实验报告不含分窗。");
        return new(index, first, start, end, last, utcStart, utcEnd, PowerProbeSeries.Hex(before),
            PowerProbeSeries.Hex(after), energy, Evidence(frame.GetProperty("Evidence")), null) { Split = split };
    }

    private static ulong Register(JsonElement item, string key)
    {
        string? raw = item.GetProperty(key).GetString();
        if (raw is not { Length: 18 } || !raw.StartsWith("0x", StringComparison.Ordinal) ||
            raw.Contains('\0') || !ulong.TryParse(raw.AsSpan(2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out ulong value))
            throw new InvalidDataException($"{key} 需要 0x 开头的 16 位十六进制原码。");
        return value;
    }

    private static SmuPowerEvidence Evidence(JsonElement evidence)
    {
        // Both versions preserve these two ordered subsets, not a complete PM prefix.
        var words = new uint[SmuLayout.PrefixBytes / sizeof(uint)];
        void Restore(JsonElement cells, ReadOnlySpan<int> indices)
        {
            if (cells.GetArrayLength() != indices.Length) throw new InvalidDataException("供电实验原码数量不符。");
            int position = 0;
            foreach (var cell in cells.EnumerateArray())
            {
                int index = cell.GetProperty("Index").GetInt32();
                if (index != indices[position++]) throw new InvalidDataException("供电实验字段索引或顺序不符。");
                words[index] = cell.GetProperty("RawBits").GetUInt32();
            }
        }
        Restore(evidence.GetProperty("Power").GetProperty("Cells"),
            [2, 3, 7, 8, 9, 63, 64, 48, 49, 50, 52, 53, 54, 55, 57, 58, 59, 60, 62]);
        Restore(evidence.GetProperty("Cells"), [20, 21, 22, 23, 24, 25, 26, 51, 56, 61, 277]);
        return SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, MemoryMarshal.Cast<uint, float>(words.AsSpan()))!;
    }
}
