namespace TayaGioc.Core;

/// <summary>Interval energy and mean power for the L3 CCX domain in AMD PPR 57896, p. 296.</summary>
public sealed record CcxEnergy(int? Exponent, ulong? DeltaCounts, double? Joules, double? AverageWatts,
    string? Reason)
{
    public static CcxEnergy Measure(ulong? unit, ulong? before, ulong? after, double elapsedMs) =>
        Measure(unit, before, after, elapsedMs, 1000);

    // Longer deltas are only for offline comparisons between two actual, consecutive PM requests.
    internal static CcxEnergy BetweenRequests(ulong unit, ulong before, ulong after, double elapsedMs) =>
        Measure(unit, before, after, elapsedMs, 5000);

    private static CcxEnergy Measure(ulong? unit, ulong? before, ulong? after, double elapsedMs, int maximumMs)
    {
        static CcxEnergy Missing(string reason, int? exponent = null) => new(exponent, null, null, null, reason);

        // C001_0299 defines only TU[19:16], ESU[12:8] and PU[3:0].
        if (unit is not ulong raw) return Missing("L3 CCX 能量单位读取失败");
        if ((raw & ~0x000F_1F0FUL) != 0) return Missing("L3 CCX 单位寄存器保留位异常");
        int exponent = (int)((raw >> 8) & 31);
        if (exponent == 0) return Missing("L3 CCX 能量单位指数为零，无法确认");
        if (!double.IsFinite(elapsedMs) || elapsedMs < 100 || elapsedMs > maximumMs)
            return Missing($"L3 CCX 计时间隔须在 100–{maximumMs} ms 内", exponent);
        if (before is not ulong first || after is not ulong last)
            return Missing("L3 CCX 能量计数器读取失败", exponent);
        if (first is 0 or ulong.MaxValue || last is 0 or ulong.MaxValue)
            return Missing("L3 CCX 能量计数器全零或全一", exponent);
        if ((first >> 32) == (first & uint.MaxValue) || (last >> 32) == (last & uint.MaxValue))
            return Missing("L3 CCX 能量计数器高低位镜像，无法确认 64 位读数", exponent);
        if (last <= first)
            return Missing(first == last ? "L3 CCX 能量计数未变化" : "L3 CCX 能量计数回退", exponent);

        // C001_029B is a full 64-bit counter. Subtract before converting to floating point.
        ulong delta = last - first;
        double joules = Math.ScaleB(delta, -exponent);
        double watts = joules * 1000 / elapsedMs;
        if (!double.IsFinite(watts) || watts is <= 0 or > 2000)
            return Missing("L3 CCX 区间平均功率超出核对范围", exponent);
        return new(exponent, delta, joules, watts, null);
    }
}
