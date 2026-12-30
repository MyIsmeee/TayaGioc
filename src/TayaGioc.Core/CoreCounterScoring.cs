namespace TayaGioc.Core;

internal static class CoreCounterScoring
{
    internal static CoreCounterScale Score(CpuCoreMap[] cores, CoreCounterInterval[] intervals, int exponent,
        bool sourceConflict, CoreCounterQuantization? candidate)
    {
        // 1 pWh = 9 / 2,500,000,000 J. Scale both sides to a common integer denominator,
        // including the factor of two for MSR endpoint midpoints. ESU is at most 31.
        // With 64 windows and 6 rows the weighted full-width deltas fit in Int128.
        Int128 denominator = (Int128)2_500_000_000 << Math.Max(0, exponent + 1 - 8);
        Int128 halfUnit = candidate == null ? denominator >> (exponent + 1) : 3 * denominator / 400_000;
        Int128 perPWh = 9 * (denominator / 2_500_000_000);
        var subsets = new CoreCounterSubset[4];
        for (int half = 0; half < 2; half++)
        {
            var windows = intervals.Where(w => w.Half == half && w.Included).ToArray();
            for (int side = 0; side < 2; side++)
                subsets[half * 2 + side] = Compare(cores, windows, half, side, denominator, halfUnit, perPWh,
                    candidate != null);
        }

        List<string> reasons = [];
        if (sourceConflict) reasons.Add("同一 EMI 核心通道出现多个来源，无法确认跨轮对应关系");
        if (candidate?.Reason is string reason) reasons.Add(reason);
        if (subsets.Any(s => !s.Passed)) reasons.Add("至少一个半段或 SMT 侧未通过排列和误差判据");
        if (subsets[0].Best is { } first && subsets.Skip(1).Any(s => s.Best != null && !first.SequenceEqual(s.Best)))
            reasons.Add("两半时段或两侧 SMT 的最优排列不一致");
        return new(candidate == null ? Math.ScaleB(1, -exponent) : 15e-6, subsets,
            reasons.Count == 0 ? subsets[0].Best : null, [.. reasons]);
    }

    private static CoreCounterSubset Compare(CpuCoreMap[] cores, CoreCounterInterval[] windows, int half, int side,
        Int128 denominator, Int128 halfUnit, Int128 perPWh, bool candidate)
    {
        List<string> reasons = [];
        if (windows.Length < 12) reasons.Add("本半段不足 12 个合格窗口");
        if (windows.Length == 0)
            return new(half, side, 0, null, null, null, null, null, [], null, [.. reasons]);

        var matrix = new Int128[6, 6];
        for (int i = 0; i < 6; i++)
        {
            int lp = cores[i].Logical[side];
            foreach (var w in windows)
            {
                var value = w.Counts[lp];
                Int128 energy = ((Int128)value.Inner!.Value + value.Outer!.Value) * halfUnit;
                for (int c = 0; c < 6; c++)
                    matrix[i, c] += Int128.Abs(energy - w.Emi[c].DeltaPWh!.Value * perPWh);
            }
        }

        Int128 Cost(int[] order)
        {
            Int128 sum = 0;
            for (int i = 0; i < 6; i++) sum += matrix[i, order[i]];
            return sum;
        }
        var top = SixPermutations.All().Select(order => (Order: order, Cost: Cost(order)))
            .OrderBy(x => x.Cost).Take(2).ToArray();
        var best = top[0].Order;
        bool unique = top[0].Cost < top[1].Cost;
        if (!unique) reasons.Add("存在多个同分最优排列，不能据枚举顺序确认对应关系");
        Int128 divisor = denominator * windows.Length;
        double Mae(Int128 sum) => (double)sum / (double)divisor;
        var rows = new CoreCounterRow[6];
        for (int i = 0; i < 6; i++)
        {
            var order = Enumerable.Range(0, 6).OrderBy(c => matrix[i, c]).ToArray();
            Int128 first = matrix[i, order[0]], second = matrix[i, order[1]], assigned = matrix[i, best[i]];
            int? independent = first < second ? order[0] : null;
            List<string> failures = [];
            if (independent == null) failures.Add("单核最小误差并列");
            else if (independent != best[i]) failures.Add("单核最小误差与整体排列不一致");
            if (assigned * 50 > divisor) failures.Add("平均绝对差超过 0.02 J");
            if (2 * assigned > second) failures.Add("平均绝对差超过本行次名的一半");
            rows[i] = new(cores[i].WindowsCore, cores[i].Logical[side], best[i], independent,
                Mae(assigned), Mae(second), [.. Enumerable.Range(0, 6).Select(c => Mae(matrix[i, c]))], [.. failures]);
        }
        if (rows.Any(r => r.Exclusions.Length > 0)) reasons.Add("存在未通过单核判据的行");
        return new(half, side, windows.Length, best, top[1].Order, unique,
            Mae(top[0].Cost) / 6, Mae(top[1].Cost) / 6, rows,
            candidate && unique ? Bounds(rows, windows) : null, [.. reasons]);
    }

    private static CoreCounterBounds Bounds(CoreCounterRow[] rows, CoreCounterInterval[] windows)
    {
        // Check only the chosen permutation. One candidate count is 12500/3 pWh.
        // A negative inner bound after expansion needs signed arithmetic.
        List<CoreCounterMiss> misses = [];
        int outside = 0;
        Int128 maximum = 0;
        foreach (var row in rows)
        {
            foreach (var w in windows)
            {
                var range = w.Counts[row.Logical];
                ulong inner = range.Inner!.Value, outer = range.Outer!.Value, delta = w.Emi[row.Assigned].DeltaPWh!.Value;
                Int128 scaled = (Int128)delta * 3;
                Int128 distance = Int128.Max((Int128)inner * 12500 - scaled, scaled - (Int128)outer * 12500);
                if (distance <= 0) continue;
                outside++;
                maximum = Int128.Max(maximum, distance);
                if (distance > 2 * 12500) misses.Add(new(w.Index, row.Logical, row.Assigned, inner, outer, delta));
            }
        }
        return new(rows.Length * windows.Length - misses.Count, outside, (double)maximum / 12500, [.. misses]);
    }
}
