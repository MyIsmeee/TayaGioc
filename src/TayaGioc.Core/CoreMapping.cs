using System.Runtime.InteropServices;

namespace TayaGioc.Core;

public sealed record CoreMappingReport(string CpuName, CpuSignature Signature, uint SmuVersion, uint TableVersion,
    byte DisabledMask, CoreMappingRow[] Cores, CoreMappingPulse[] Pulses, CoreEmiSource[] EmiSources,
    string? EmiReason, string? SmuReason)
{
    public string ReportType => "TayaGioc.CoreMapping";
    public int SchemaVersion => 1;
    public string Selection => "EMI 按设备计数计算两个区间的均功率。任一核心缺测或设备时长偏离主机读取结束间隔超过 5%，" +
        "该次 EMI 不投票。最大功率增量须至少 2 W 且领先至少 1 W。SMU 时钟最大增量须至少 0.2 GHz 且领先至少 0.1 GHz。" +
        "两条 LP 各三次中至少两次指向同一项，且无其他强响应。两类对应关系分别要求六核一一匹配。";
    public string Scope => "DerivedSlot 按 AMD Core ID 与启用槽的排序推导。EmiCore 和 SmuSlot 仅表示本次实验的响应对应关系。" +
        "不能据此确认 BIOS 或物理核心编号。更新前缓存与前次副本是否一致单列，v3 低位对照同段独立起点。";
}

public sealed record CoreMappingRow(int Group, int WindowsCore, int[] Logical, uint[] Apic, int AmdCore, uint Die,
    int DerivedSlot, CoreConsensus Emi, CoreConsensus Smu, int? EmiCore, int? SmuSlot);

public sealed record CoreConsensus(int? Candidate, int[] VotesByLogical, string? Reason);

public sealed record CoreMappingPulse(int Round, int Logical, bool? LowPriorMatchesPrevious,
    bool HighPriorMatchesPrevious, CoreResponse EmiWatts, CoreResponse SmuGHz);

public sealed record CoreResponse(CoreChange[] Changes, double? Peak, double? Margin, int? Winner, string? Reason);

public sealed record CoreChange(int Index, double? Low, double? High, string? Reason = null)
{
    public double? Delta => High - Low;
}

public sealed record CoreEmiSource(int Core, int Device, int Channel, int Version, string Oem, string Model,
    int Revision, string Name);

/// <summary>Offline single-CCD trials. Derive an ordering independently of both response tests.</summary>
public static class CoreMapping
{
    private static SmuLayout Decode(CoreTrial trial, CoreCopy copy)
    {
        const int words = SmuLayout.PrefixBytes / sizeof(uint);
        if (copy?.Prior?.Length != words || copy.Current?.Length != words)
            throw new InvalidDataException("需要更新前后各 334 个 PM 前缀原码。");
        return SmuLayout.DecodeCopy(trial.TableVersion, copy.Ccd, copy.Fuse,
            MemoryMarshal.Cast<uint, long>(copy.Prior.AsSpan()), MemoryMarshal.Cast<uint, long>(copy.Current.AsSpan()))
            ?? throw new InvalidDataException("PM 副本未变化，或 CCD、禁用位图与时钟槽不符。");
    }

    internal static Dictionary<int, (int WindowsCore, CpuThreadId Id)> Threads(CpuCoreMap[] map)
    {
        Dictionary<int, (int, CpuThreadId)> threads = [];
        HashSet<uint> apics = [];
        HashSet<int> cores = [], amd = [];
        if (map?.Length != 6) throw new InvalidDataException("需要 6 个 Windows 核心。");
        foreach (var core in map)
        {
            if (core is not { Group: 0, Die: 0, Logical.Length: 2, Apic.Length: 2, AmdCore: int id } ||
                core.WindowsCore is < 0 or > 255 || !cores.Add(core.WindowsCore) || !amd.Add(id))
                throw new InvalidDataException("Windows 核心、SMT 线程、AMD Core ID 或 Die 缺失或有冲突。");
            for (int i = 0; i < 2; i++)
            {
                int lp = core.Logical[i];
                uint apic = core.Apic[i];
                if (lp is < 0 or >= 12 || !apics.Add(apic) ||
                    !threads.TryAdd(lp, (core.WindowsCore, new(0, lp, apic, id, core.Die))))
                    throw new InvalidDataException("逻辑处理器或 APIC 编号无效或重复。");
            }
        }
        return threads;
    }

    internal static void ValidateIdentity(CoreTrial trial)
    {
        if (trial.Signature is not { Stepping: 0 } || trial.CpuName == null ||
            !trial.Signature.Matches9600X(trial.CpuName) || trial.SmuVersion >> 16 != 0x62 ||
            trial.TableVersion != SmuLayout.TableVersion)
            throw new InvalidDataException("需要 9600X B0 与匹配的 SMU 固件和 PM 表版本。");
        var first = Threads(trial.Initial);
        var final = Threads(trial.Final);
        if (first.Any(t => t.Value != final[t.Key]))
            throw new InvalidDataException("实验前后的 Windows 核心、LP、APIC 或 AMD Core ID 对应关系改变。");

        CoreCopy? previous = null;
        void Check(CoreCopy copy)
        {
            var layout = Decode(trial, copy);
            if (previous == null)
            {
                if (layout.SlotOrder(new(trial.Signature, [], [], trial.Initial), trial.CpuName).Count != 6)
                    throw new InvalidDataException("AMD 核心编号与六个活动时钟槽不相容。");
            }
            else if (copy.Ccd != previous.Ccd || copy.Fuse != previous.Fuse ||
                copy.Current.AsSpan().SequenceEqual(previous.Current))
                throw new InvalidDataException("CCD 或核心位图改变，或取得的 PM 副本与上次完全相同。");
            previous = copy;
        }
        foreach (var pulse in trial.Pulses)
        {
            if (pulse == null || !first.TryGetValue(pulse.Logical, out var thread) ||
                pulse.Begin?.Identity != thread.Id || pulse.Finish?.Identity != thread.Id)
                throw new InvalidDataException("工作线程起止时的 LP、APIC、AMD Core ID 或 Die 与拓扑不符。");
            if (pulse.Preparation is { } prep) Check(prep.Anchor);
            Check(pulse.Low);
            Check(pulse.High);
        }
    }

    public static CoreMappingReport Analyze(CoreTrial trial)
    {
        CoreTrialFile.Validate(trial);
        var layout = Decode(trial, trial.Pulses[0].Low);
        var derived = layout.SlotOrder(new(trial.Signature, [], [], trial.Initial), trial.CpuName);
        var sources = new HashSet<CoreEmiSource>();
        List<CoreMappingPulse> pulses = [];
        uint[]? previous = null;
        foreach (var p in trial.Pulses)
        {
            var clocks = layout.ActiveSlots.Select(s => new CoreChange(s,
                BitConverter.UInt32BitsToSingle(p.Low.Current[325 + s]),
                BitConverter.UInt32BitsToSingle(p.High.Current[325 + s]))).ToArray();
            previous = p.Preparation?.Anchor.Current ?? previous;
            pulses.Add(new(p.Round, p.Logical,
                previous == null ? null : p.Low.Prior.AsSpan().SequenceEqual(previous),
                p.High.Prior.AsSpan().SequenceEqual(p.Low.Current),
                Response(Energy(p, sources), 2, 1), Response(clocks, .2, .1)));
            previous = p.High.Current;
        }

        var cores = trial.Initial.OrderBy(c => c.WindowsCore).Select(c => new CoreMappingRow(
            c.Group, c.WindowsCore, [.. c.Logical], [.. c.Apic], c.AmdCore!.Value, c.Die!.Value,
            derived[c.WindowsCore], Consensus(c, pulses, p => p.EmiWatts.Winner),
            Consensus(c, pulses, p => p.SmuGHz.Winner), null, null)).ToArray();
        string? emiReason = sources.DistinctBy(s => s.Core).Count() != sources.Count
            ? "同一 EMI 核心通道的来源发生变化或有歧义。" : CheckCoverage(cores.Select(c => c.Emi));
        string? smuReason = CheckCoverage(cores.Select(c => c.Smu));
        foreach (ref var core in cores.AsSpan())
            core = core with
            {
                EmiCore = emiReason == null ? core.Emi.Candidate : null,
                SmuSlot = smuReason == null ? core.Smu.Candidate : null
            };
        return new(trial.CpuName, trial.Signature, trial.SmuVersion, trial.TableVersion, layout.DisabledMask,
            cores, [.. pulses], sources.OrderBy(s => s.Core).ToArray(), emiReason, smuReason);
    }

    private static CoreChange[] Energy(CorePulse p, HashSet<CoreEmiSource> sources)
    {
        // Channel names identify the domains being tested. Device enumeration order need not follow them.
        EmiPower[] Read(EmiFrame? prior, EmiFrame frame)
        {
            var fields = EmiEnergy.Difference(prior, frame)
                .Where(e => e is { Package: 0, Core: >= 0 and < 6 }).ToArray();
            foreach (var field in fields)
            {
                var r = field.Reading;
                sources.Add(new(field.Core!.Value, r.Device, r.Channel, r.Version, r.Oem, r.Model, r.Revision, r.Name));
            }
            return fields;
        }

        var idle = Read(null, p.Idle);
        var low = Read(p.Idle, p.Before);
        var high = Read(p.Before, p.After);
        return Enumerable.Range(0, 6).Select(i =>
        {
            var a = idle.FirstOrDefault(e => e.Core == i);
            var b = low.FirstOrDefault(e => e.Core == i);
            var c = high.FirstOrDefault(e => e.Core == i);
            string? reason = a == null || b == null || c == null ? "缺少 EMI 核心通道" :
                b.Reason ?? c.Reason ?? (Aligned(a, b, p.Before.Frequency) && Aligned(b, c, p.After.Frequency)
                    ? null : "EMI 设备时间与主机读取结束间隔相差超过 5%");
            return new CoreChange(i, b?.Watts, c?.Watts, reason);
        }).ToArray();
    }

    private static bool Aligned(EmiPower before, EmiPower after, long frequency)
    {
        // Compare in integer units. Accept exactly 5% on either side, even at large QPC origins.
        UInt128 host = (UInt128)(after.Reading.EndQpc - before.Reading.EndQpc) * 10_000_000;
        UInt128 device = (UInt128)after.Delta100ns!.Value * (ulong)frequency;
        return device >= host - host / 20 && device <= host + host / 20;
    }

    private static CoreResponse Response(CoreChange[] changes, double minimum, double separation)
    {
        if (changes.Any(c => c.Reason != null || c.Delta == null))
            return new(changes, null, null, null, "六核区间未全部通过校验。");
        var order = changes.OrderByDescending(c => c.Delta).ToArray();
        double peak = order[0].Delta!.Value, margin = peak - order[1].Delta!.Value;
        string? reason = peak < minimum ? "最大增量不足。" : margin < separation ? "前两名增量未分开。" : null;
        return new(changes, peak, margin, reason == null ? order[0].Index : null, reason);
    }

    private static CoreConsensus Consensus(CpuCoreMap core, List<CoreMappingPulse> pulses,
        Func<CoreMappingPulse, int?> select)
    {
        var votes = core.Logical.Select(lp => pulses.Where(p => p.Logical == lp).Select(select)
            .OfType<int>().ToArray()).ToArray();
        var candidates = votes.SelectMany(v => v).Distinct().ToArray();
        string? reason = candidates.Length > 1 ? "同核脉冲出现不同的强响应。" :
            votes.Any(v => v.Length < 2) ? "至少一条 SMT 线程不足两次强响应。" : null;
        return new(reason == null ? candidates[0] : null, votes.Select(v => v.Length).ToArray(), reason);
    }

    private static string? CheckCoverage(IEnumerable<CoreConsensus> votes) =>
        votes.Any(v => v.Candidate == null) ? "未取得全部六核的一致响应。" :
        votes.DistinctBy(v => v.Candidate).Count() != 6 ? "多个核心响应同一通道或槽位。" : null;
}
