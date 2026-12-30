using System.Text.Json.Serialization;

namespace TayaGioc.Core;

public sealed record PowerProbeFrame(int Index, long BeforeTick, long PmStartTick, long PmEndTick,
    long AfterTick, DateTimeOffset PmStart, DateTimeOffset PmEnd, string? BeforeRaw, string? AfterRaw,
    CcxEnergy Energy, SmuPowerEvidence? Evidence, string? Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PowerProbeSplit? Split { get; init; }
}

/// <summary>Two disjoint MSR intervals excluding the host request. Never extrapolate across it.</summary>
public sealed record PowerProbeSplit(long PreEndTick, long PostStartTick, string? PreEndRaw, string? PostStartRaw,
    CcxEnergy BeforeRequest, CcxEnergy AfterRequest)
{
    public static PowerProbeSplit Measure(ulong? unit, ulong? before, ulong? preEnd, ulong? postStart, ulong? after,
        long first, long preEndTick, long postStartTick, long last, long frequency) =>
        new(preEndTick, postStartTick, PowerProbeSeries.Hex(preEnd), PowerProbeSeries.Hex(postStart),
            CcxEnergy.Measure(unit, before, preEnd, (preEndTick - first) * 1000d / frequency),
            CcxEnergy.Measure(unit, postStart, after, (last - postStartTick) * 1000d / frequency));
}

/// <summary>One bounded series. The MSR interval brackets the host request, not the firmware sample.</summary>
public sealed record PowerProbeSeries(string? UnitRaw, long TickFrequency, IReadOnlyList<PowerProbeFrame> Frames,
    PowerComparison? Comparison, int EnergyPairs, int PositiveEnergyD3PositiveD7Zero, string? StopReason)
{
    public const int Limit = 16;
    internal static string? Hex(ulong? raw) => raw.HasValue ? $"0x{raw.Value:X16}" : null;
    public string Scope => "能量差分仅代表 L3 CCX 域。计时覆盖主机请求，固件采样时刻未知，不能直接确认 PPT。";

    // Synchronous by design. The owner holds a thread-affine CPU lease and
    // acquires the PCI mutex only inside readTable, never across a sleep.
    public static PowerProbeSeries Collect(Func<ulong?> readUnit, Func<ulong?> readCounter,
        Func<SmuPowerEvidence?> readTable, TimeProvider clock, Action<int> sleep, bool split = false,
        Action? afterRequest = null)
    {
        static ulong? ReadOnce(Func<ulong?> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }
        var frames = new List<PowerProbeFrame>(Limit);
        var unit = ReadOnce(readUnit);
        string? stop = null;
        ulong? previous = null;
        long frequency = clock.TimestampFrequency;
        for (int i = 0; i < Limit; i++)
        {
            if (i != 0) sleep(840);
            var before = ReadOnce(readCounter);
            long first = clock.GetTimestamp();
            if (before < previous)
            {
                stop = "相邻帧间 L3 CCX 能量计数回退，已停止。";
                break;
            }
            sleep(200);
            var preEnd = split ? ReadOnce(readCounter) : null;
            long preEndTick = split ? clock.GetTimestamp() : first;
            if (preEnd < before)
            {
                stop = "请求前 L3 CCX 能量计数回退，已停止。";
                break;
            }
            var start = clock.GetUtcNow();
            long pmStart = clock.GetTimestamp();
            if (pmStart <= first || (split && (preEndTick <= first || pmStart < preEndTick)) ||
                (i > 0 && (first < frames[^1].AfterTick ||
                start < frames[^1].PmEnd || pmStart - frames[^1].PmEndTick < frequency)))
            {
                stop = "时钟回退或与上次请求间隔不足一秒，已停止。";
                break;
            }
            SmuPowerEvidence? evidence = null;
            try
            {
                evidence = readTable();
                if (evidence == null) stop = "未取得有效的新 PM 表副本。";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                stop = ex is InvalidDataException or TimeoutException ? ex.Message : "读取 PM 表失败。";
            }
            long pmEnd = clock.GetTimestamp();
            var end = clock.GetUtcNow();
            var postStart = split ? ReadOnce(readCounter) : null;
            long postStartTick = split ? clock.GetTimestamp() : pmEnd;
            if (stop == null) afterRequest?.Invoke();
            sleep(200);
            var after = ReadOnce(readCounter);
            long last = clock.GetTimestamp();
            if (pmEnd < pmStart || postStartTick < pmEnd || last <= postStartTick || end < start)
                stop = "计时顺序异常，已停止。";
            if (postStart < preEnd || after < postStart || after < before)
                stop = "L3 CCX 能量计数回退，已停止。";
            previous = after;
            var energy = CcxEnergy.Measure(unit, before, after, (last - first) * 1000d / frequency);
            frames.Add(new(i, first, pmStart, pmEnd, last, start, end, Hex(before), Hex(after),
                energy, stop == null ? evidence : null, stop)
            {
                Split = split ? PowerProbeSplit.Measure(unit, before, preEnd, postStart, after,
                    first, preEndTick, postStartTick, last, frequency) : null
            });
            if (stop != null) break;
        }

        var samples = frames.Select(f => f.Evidence).OfType<SmuPowerEvidence>().ToArray();
        var paired = frames.Where(f => f.Evidence != null && f.Energy.Joules > 0).ToArray();
        int positive = paired.Count(f =>
            f.Evidence!.Power.Cells.Single(c => c.Index == 3).Value > 0 &&
            f.Evidence.Power.Cells.Single(c => c.Index == 7).Value == 0);
        return new(Hex(unit), frequency, frames.AsReadOnly(), samples.Length == 0 ? null :
            PowerComparison.Analyze(samples), paired.Length, positive, stop);
    }
}
