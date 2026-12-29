using TayaGioc.Core;

static class CcxEnergyTests
{
    public static void Run(Action<bool, string> check)
    {
        const ulong unit = 0x000A_1003;
        static bool Missing(CcxEnergy result) => result is { DeltaCounts: null, Joules: null, AverageWatts: null }
            && !string.IsNullOrWhiteSpace(result.Reason);

        var sample = CcxEnergy.Measure(unit, 19, 19 + 4 * 65536, 400);
        check(sample is { Exponent: 16, DeltaCounts: 262144, Joules: 4, AverageWatts: 10, Reason: null },
            "Scale L3 CCX counts by ESU and the measured interval in milliseconds");
        const ulong large = 0xFFFF_FFFF_FFFF_0000;
        var one = CcxEnergy.Measure(0x000F_1F0F, large, large + 1, 1000);
        check(one.Exponent == 31 && one.DeltaCounts == 1 && one.Joules == 1d / (1UL << 31) &&
            one.AverageWatts == one.Joules, "Subtract integer counts before scaling at the largest exponent");
        check(CcxEnergy.Measure(unit, 0xFFFF_0000, 0x1_0000_0000UL, 100).AverageWatts == 10 &&
            CcxEnergy.Measure(0x1F00, 1, 0x2_0000_0001UL, 400).AverageWatts == 10 &&
            Missing(CcxEnergy.Measure(unit, 0xFFFF_0000, 1, 100)),
            "Accept a real 64-bit carry and never infer a wrap of truncated low words");
        check(CcxEnergy.Measure(0x100, 7, 407, 100).AverageWatts == 2000 &&
            Missing(CcxEnergy.Measure(0x100, 7, 408, 100)), "Include the upper bound and reject a higher rate");

        ulong?[] invalidUnits = [null, 0, ulong.MaxValue, 0x000A_0003, unit | 0x10, unit | 0x2000,
            unit | 0x10_0000, unit | (1UL << 63), unit | (unit << 32)];
        check(invalidUnits.All(u => Missing(CcxEnergy.Measure(u, 1, 2, 400)) &&
            CcxEnergy.Measure(u, 1, 2, 400).Exponent == null), "Reject unavailable ESU and each reserved region");
        double[] invalidTimes = [double.NaN, double.NegativeInfinity, double.PositiveInfinity, -1, 0,
            double.BitDecrement(100), double.BitIncrement(1000)];
        check(invalidTimes.All(ms => Missing(CcxEnergy.Measure(unit, 1, 2, ms))),
            "Reject non-finite and out-of-window intervals");
        ulong?[] invalidCounts = [null, 0, ulong.MaxValue];
        check(invalidCounts.All(n => Missing(CcxEnergy.Measure(unit, n, 2, 400)) &&
            Missing(CcxEnergy.Measure(unit, 1, n, 400))) && Missing(CcxEnergy.Measure(unit, 42, 42, 400)) &&
            Missing(CcxEnergy.Measure(unit, 42, 41, 400)), "Reject invalid, unchanged and decreasing counters");
        const ulong mirror = 0x1234_5678_1234_5678;
        var first = CcxEnergy.Measure(unit, mirror, mirror + 1, 400);
        var last = CcxEnergy.Measure(unit, mirror - 1, mirror, 400);
        check(Missing(first) && Missing(last) && first.Exponent == 16 && first.Reason!.Contains("64") &&
            last.Reason!.Contains("64"), "Either mirrored endpoint leaves the full-width count unconfirmed");
    }
}
