using TayaGioc.Core;

static class PowerComparisonTests
{
    public static void Run(Action<bool, string> check)
    {
        static SmuPowerEvidence Frame(float a, float b, float component, float? other = null, float last = 41)
        {
            var prefix = new float[SmuLayout.PrefixBytes / sizeof(float)];
            prefix[2] = 100;
            prefix[3] = a;
            prefix[7] = b;
            prefix[20] = component;
            prefix[21] = 1;
            prefix[26] = other ?? a;
            prefix[277] = last;
            prefix[9] = 15;
            prefix[50] = 14.5f;
            prefix[64] = 56;
            return SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, prefix)!;
        }

        var summary = PowerComparison.Analyze([Frame(39, 0, 39), Frame(82, 0, 79),
            Frame(0, 60, float.NaN), Frame(float.PositiveInfinity, 1, 0), Frame(85, -1, 90)]);
        check(summary is { Frames: 5, Paired: 3, Comparable: 2, D3PositiveD7Zero: 2, D7PositiveD3Zero: 1 },
            "PPT candidate pairs and usable component sums have separate coverage");
        check(summary.D3 is { Minimum: 0, Median: 39, Maximum: 82 } && summary.D7 is { Count: 3, Median: 0 },
            "Both PPT distributions use the same frames and preserve an isolated zero");
        check(summary.AbsoluteD3MinusSum is { Count: 2, Median: 1.5 } &&
            summary.AbsoluteD7MinusSum is { Count: 2, Median: 60 },
            "Exclude both residuals on a partial sum and compare absolute errors before taking medians");
        check(summary.D9Minus50 is { Count: 5, Median: 0.5 } && summary.D64 is { Count: 5, Median: 56 },
            "Current candidates remain independent of missing PPT values");
        var sparse = PowerComparison.Analyze([Frame(0, float.NaN, 8), Frame(float.NaN, 0, 0)]);
        check(sparse is { Paired: 0, Comparable: 0, D3.Median: null, D7.Median: null, AbsoluteD3MinusSum.Median: null },
            "Never combine two unpaired readings from distinct copies");
        var extra = PowerComparison.Analyze([Frame(1, 2, 3, float.NaN, 5), Frame(5, 6, 7, 10, float.NaN)]);
        check(extra is { Comparable: 2, D26.Count: 1, D277.Count: 1,
                AbsoluteD26MinusSum: { Count: 1, Median: 2 }, AbsoluteD277MinusSum: { Count: 1, Median: 1 } },
            "Alternative offsets have their own coverage within the common sample set");
        bool rejected = false;
        try { PowerComparison.Analyze([]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Reject empty comparisons");
    }
}
