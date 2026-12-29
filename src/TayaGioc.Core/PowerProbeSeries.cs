namespace TayaGioc.Core;

public sealed record PowerProbeFrame(int Index, long BeforeTick, long PmStartTick, long PmEndTick,
    long AfterTick, DateTimeOffset PmStart, DateTimeOffset PmEnd, string? BeforeRaw, string? AfterRaw,
    CcxEnergy Energy, SmuPowerEvidence? Evidence, string? Reason);

/// <summary>One bounded series. The MSR interval brackets the host request, not the firmware sample.</summary>
public sealed record PowerProbeSeries(string? UnitRaw, long TickFrequency, IReadOnlyList<PowerProbeFrame> Frames,
    PowerComparison? Comparison, int EnergyPairs, int PositiveEnergyD3PositiveD7Zero, string? StopReason)
{
    public const int Limit = 16;
    public string Scope => "能量差分仅代表 L3 CCX 域。计时覆盖主机请求，固件采样时刻未知，不能直接确认 PPT。";

    // Synchronous by design. The owner holds a thread-affine CPU lease and
    // acquires the PCI mutex only inside readTable, never across a sleep.
    public static PowerProbeSeries Collect(Func<ulong?> readUnit, Func<ulong?> readCounter,
        Func<SmuPowerEvidence?> readTable, TimeProvider clock, Action<int> sleep)
    {
        static string? Hex(ulong? raw) => raw.HasValue ? $"0x{raw.Value:X16}" : null;
        static ulong? ReadOnce(Func<ulong?> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }
        var frames = new List<PowerProbeFrame>(Limit);
        var unit = ReadOnce(readUnit);
        string? stop = null;
        long frequency = clock.TimestampFrequency;
        for (int i = 0; i < Limit; i++)
        {
            if (i != 0) sleep(840);
            var before = ReadOnce(readCounter);
            long first = clock.GetTimestamp();
            sleep(200);
            var start = clock.GetUtcNow();
            long pmStart = clock.GetTimestamp();
            if (pmStart <= first || (i > 0 && (first < frames[^1].AfterTick ||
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
            sleep(200);
            var after = ReadOnce(readCounter);
            long last = clock.GetTimestamp();
            if (pmEnd < pmStart || last <= pmEnd || end < start)
                stop = "计时顺序异常，已停止。";
            var energy = CcxEnergy.Measure(unit, before, after, (last - first) * 1000d / frequency);
            frames.Add(new(i, first, pmStart, pmEnd, last, start, end, Hex(before), Hex(after),
                energy, stop == null ? evidence : null, stop));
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
