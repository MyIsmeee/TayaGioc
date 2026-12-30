using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

public sealed record CoreSlotCapture(int SchemaVersion, string CpuName, CpuSignature Signature,
    uint SmuVersion, uint TableVersion, long TickFrequency, CoreSlotRound[] Rounds);

public sealed record CoreSlotRound(CoreCopy Copy, EmiFrame Frame);

public sealed record CoreSlotReport(string? Sha256, string CpuName, CpuSignature Signature, uint SmuVersion,
    uint TableVersion, long TickFrequency, Guid SessionId, CoreEmiSource[] Sources, CoreSlotWindow[] Windows,
    CoreSlotSummary All, CoreSlotSummary Training, CoreSlotSummary Check, CoreSlotSummary? Low, CoreSlotSummary? High,
    CoreSlotSummary[] Splits)
{
    public string ReportType => "TayaGioc.CoreSlots";
    public int SchemaVersion => 1;
    public int CacheMismatches => Windows.Count(w => w.PriorMatchesPrevious == false);
    public string Selection => (Low == null ? "首份作基线，前后各 16 窗。" :
        "低窗取空闲至工作前，高窗取工作前至结束后。前两轮选序，后续轮检查。v3 起低窗从独立 PM 起点核对，旧版首个低窗无前序。") +
        "逐窗等权，六项均有效才纳入。缓存与前次副本不符或 EMI 设备时长偏离主机结束间隔超过 5% 时排除该窗。" +
        "固定顺序为 EMI Core0–5 对 d[302..307]，另按平均绝对差比较全部 720 种排列。并列时不指定唯一顺序。";
    public string Scope => "原值及乘 0.98304 后的数值各自减 EMI 设备区间均功率。仅测试计量尺度假设，不更改 EMI 单位。" +
        "主机时段不等于固件窗口，不能确定字段单位、独立性、物理核心或时钟槽归属。";
}

public sealed record CoreSlotWindow(int Index, int? Round, int? Logical, string Phase, long Start, long End,
    long? PreviousEnd, bool? PriorMatchesPrevious, CoreSlotReading[] Channels, string? Reason);

/// <summary>Fixed-order pair only. Slot is the tested PM lane, not a CPU identity.</summary>
public sealed record CoreSlotReading(int Core, int Slot, int Index, uint RawBits, double? Raw, double? Watts,
    ulong? DeltaPWh, ulong? Delta100ns, double? HostMs, double? DelayMs, string? Reason)
{
    public double? DeviceMs => Delta100ns / 10000d;
    public double? Scaled => Raw * CoreSlots.Scale;
    public double? DirectError => Raw - Watts;
    public double? ScaledError => Scaled - Watts;
}

/// <summary>Compare two telemetry sources. Neither order is inferred from the workload target.</summary>
public static partial class CoreSlots
{
    public const double Scale = 0.98304;
    private const byte Mask = 0x81;
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, MaxDepth = 16
    };

    public static CoreSlotReport Open(string path)
    {
        var (json, hash) = PowerReference.Read(path, 2 * 1024 * 1024);
        try
        {
            var capture = JsonSerializer.Deserialize<CoreSlotCapture>(json, Strict)
                ?? throw new InvalidDataException("缺少自然活动槽位原码。");
            return Analyze(capture) with { Sha256 = hash };
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("请检查槽位记录的版本、字段、类型和重复键。", ex);
        }
    }

    public static CoreSlotReport Analyze(CoreTrial trial)
    {
        CoreTrialFile.Validate(trial);
        if ((byte)trial.Pulses[0].Low.Fuse != Mask)
            throw new InvalidDataException("六槽对照仅支持禁用掩码 0x81。");
        var series = new Series();
        foreach (var p in trial.Pulses)
        {
            series.Observe(p.Idle, p.Preparation?.Anchor);
            series.Add(p.Low, p.Before, "Low", p.Round, p.Logical);
            series.Add(p.High, p.After, "High", p.Round, p.Logical);
        }
        return series.Report(trial.CpuName, trial.Signature, trial.SmuVersion, trial.TableVersion, 48);
    }

    public static CoreSlotReport Analyze(CoreSlotCapture capture)
    {
        if (capture is not { SchemaVersion: 1, Rounds.Length: 33, TickFrequency: >= 1000 and <= 10_000_000_000,
                Signature.Stepping: 0, CpuName: not null, TableVersion: SmuLayout.TableVersion } ||
            !capture.Signature.Matches9600X(capture.CpuName) || capture.SmuVersion >> 16 != 0x62)
            throw new InvalidDataException("需要 9600X B0、匹配的 SMU 和 33 轮自然活动原码。");

        var series = new Series();
        long hz = capture.TickFrequency, last = 0;
        CoreCopy? previous = null;
        Guid? session = null;
        foreach (var (i, round) in capture.Rounds.Index())
        {
            if (round is not { Copy: { } copy, Frame: { } frame } || copy.Start < last || copy.End < copy.Start ||
                (Int128)(copy.End - copy.Start) * 10 > hz ||
                previous != null && (copy.Start - previous.End < hz || copy.Ccd != previous.Ccd ||
                    copy.Fuse != previous.Fuse || copy.Current.AsSpan().SequenceEqual(previous.Current)))
                throw new InvalidDataException("PM 时标、更新间隔、CCD、核心位图或前后副本异常。");
            const int words = SmuLayout.PrefixBytes / sizeof(uint);
            if ((byte)copy.Fuse != Mask || copy.Prior?.Length != words || copy.Current?.Length != words ||
                SmuLayout.DecodeCopy(capture.TableVersion, copy.Ccd, copy.Fuse,
                    MemoryMarshal.Cast<uint, long>(copy.Prior.AsSpan()),
                    MemoryMarshal.Cast<uint, long>(copy.Current.AsSpan())) == null)
                throw new InvalidDataException("需要更新前后的完整 PM 前缀，禁用位图和时钟槽须符合 0x81。");

            EmiEnergy.Validate(frame);
            session ??= frame.SessionId;
            if (frame.SessionId != session || frame.Sequence != i + 1 || frame.Frequency != hz ||
                frame.Readings.Length > 32 || frame.Readings.Any(r => r.Name.Length > 128))
                throw new InvalidDataException("EMI 会话、序号、时钟或通道数量异常。");
            last = copy.End;
            foreach (var r in frame.Readings.Where(r => r.Name.Length != 0).DistinctBy(r => r.Device)
                         .OrderBy(r => r.StartQpc).ThenBy(r => r.EndQpc))
            {
                if (r.StartQpc < last || (Int128)(r.EndQpc - copy.End) * 2 > hz)
                    throw new InvalidDataException("EMI 读取重叠或超出 PM 更新后的 500 ms 窗口。");
                last = r.EndQpc;
            }
            if (i == 0) series.Observe(frame, copy);
            else series.Add(copy, frame, "Natural", null, null);
            previous = copy;
        }
        return series.Report(capture.CpuName, capture.Signature, capture.SmuVersion, capture.TableVersion, 16);
    }

    private sealed class Series
    {
        private readonly List<CoreSlotWindow> windows = [];
        private readonly Dictionary<int, CoreEmiSource> sources = [];
        private CoreCopy? previous;
        private EmiFrame? before;

        private EmiPower?[] Channels(EmiFrame? prior, EmiFrame frame)
        {
            EmiPower?[] values = new EmiPower?[6];
            foreach (var power in EmiEnergy.Difference(prior, frame))
            {
                if (power.Package != 0 || power.Core is not int core) continue;
                if (core >= 6 || values[core] != null)
                    throw new InvalidDataException("需要唯一的 EMI P0 Core0–5 通道。");
                var r = power.Reading;
                var source = new CoreEmiSource(core, r.Device, r.Channel, r.Version, r.Oem, r.Model, r.Revision, r.Name);
                if (sources.TryGetValue(core, out var old) && source != old ||
                    sources.Values.Any(s => s.Core != core && s.Device == r.Device && s.Channel == r.Channel))
                    throw new InvalidDataException("同一会话的 EMI 核心名称或设备来源改变。");
                sources[core] = source;
                values[core] = power;
            }
            return values;
        }

        public void Observe(EmiFrame frame, CoreCopy? baseline = null)
        {
            Channels(null, frame);
            before = frame;
            if (baseline != null) previous = baseline;
        }

        public void Add(CoreCopy copy, EmiFrame frame, string phase, int? round, int? logical)
        {
            var powers = Channels(before, frame);
            var values = new CoreSlotReading[6];
            bool? matches = previous == null ? null : copy.Prior.AsSpan().SequenceEqual(previous.Current);
            string? reason = matches == false ? "更新前缓存与上次副本不符" :
                BitConverter.UInt32BitsToSingle(copy.Current[301]) != 0 ||
                BitConverter.UInt32BitsToSingle(copy.Current[308]) != 0 ? "禁用槽非零" : null;
            for (int i = 0; i < 6; i++)
            {
                var power = powers[i];
                double? host = null, delay = null;
                string? missing = power == null ? "缺少 EMI 核心通道" : power.Reason;
                if (power != null)
                {
                    var r = power.Reading;
                    delay = (r.EndQpc - copy.End) * 1000d / frame.Frequency;
                    if (power.Delta100ns is ulong dt)
                    {
                        var start = before!.Readings.Single(x => x.Device == r.Device && x.Channel == r.Channel);
                        long ticks = r.EndQpc - start.EndQpc;
                        host = ticks * 1000d / frame.Frequency;
                        Int128 reference = (Int128)ticks * 10_000_000;
                        if (Int128.Abs((Int128)dt * frame.Frequency - reference) > reference / 20)
                            missing = "EMI 设备时间与主机读取结束间隔相差超过 5%";
                    }
                }
                uint bits = copy.Current[302 + i];
                float raw = BitConverter.UInt32BitsToSingle(bits);
                bool valid = float.IsFinite(raw) && !float.IsSubnormal(raw) && raw >= 0;
                if (!valid) missing ??= "槽位原码为负、非有限值或非正规数";
                values[i] = new(i, i + 1, 302 + i, bits, valid ? raw : null, power?.Watts,
                    power?.DeltaPWh, power?.Delta100ns, host, delay, missing);
            }
            if (values.Any(v => v.Reason != null)) reason ??= "六项未全部通过校验";
            if (values.All(v => v.Raw == 0)) reason ??= "六个活动槽均为零";
            windows.Add(new(windows.Count, round, logical, phase, copy.Start, copy.End, previous?.End, matches,
                values, reason));
            previous = copy;
            before = frame;
        }

        public CoreSlotReport Report(string name, CpuSignature signature, uint firmware, uint table, int split)
        {
            var train = Measure("Training", windows.Take(split));
            bool trial = windows[0].Round != null;
            CoreSlotSummary Phase(string phase) => Measure(phase, windows.Where(w => w.Phase == phase), train);
            return new(null, name, signature, firmware, table, before!.Frequency, before.SessionId,
                sources.Values.OrderBy(s => s.Core).ToArray(), [.. windows],
                Measure("All", windows, train), train, Measure("Check", windows.Skip(split), train),
                trial ? Phase("Low") : null, trial ? Phase("High") : null,
                trial ? [.. new[] { "Low", "High" }.SelectMany(phase => new[]
                {
                    Measure("Training" + phase, windows.Take(split).Where(w => w.Phase == phase), train),
                    Measure("Check" + phase, windows.Skip(split).Where(w => w.Phase == phase), train)
                })] : []);
        }
    }
}
