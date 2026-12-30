namespace TayaGioc.Core;

/// <summary>Inspect counterexamples to the unscaled d[49] estimate on the joint analysis frame set.</summary>
public static class PowerExceptions
{
    internal sealed record Verdict(bool OppositeSigns, double ExcessAbsoluteError, double ResidualRoundingBound,
        double ExcessErrorRoundingBound, bool ResidualExceedsBound, bool ComparisonExceedsBound);

    // The desktop and the exported report classify exactly the same seven-positive-word frame set.
    internal static Verdict? Classify(SmuPowerEvidence frame, PowerJointAnalysis.Row row)
    {
        if (row.ExcludedReasons.Length != 0) return null;
        double Cell(int index) => frame.Power.Cells.Single(c => c.Index == index).Value!.Value;
        double p = row.D3Minus26!.Value, i = row.D9Minus50!.Value, v = Cell(49);
        double residual = row.D3Residual49!.Value, loss = Math.Abs(residual) - Math.Abs(p);
        double dp = HalfStep(Cell(3)) + HalfStep(frame.Cells.Single(c => c.Index == 26).Value!.Value);
        double di = HalfStep(Cell(9)) + HalfStep(Cell(50)), dv = HalfStep(v);
        double residualBound = dp + (v + dv) * di + Math.Abs(i) * dv;
        double lossBound = residualBound + dp;
        return new(p * i < 0, loss, residualBound, lossBound,
            Math.Abs(residual) > residualBound, Math.Abs(loss) > lossBound);
    }

    public static object Analyze(IReadOnlyList<SmuPowerEvidence> frames)
    {
        if (frames.Count == 0) throw new InvalidDataException("没有可核对的 PM 样本。");
        var joint = frames.Select(PowerJointAnalysis.Read).ToArray();
        var common = joint.Where(r => r.ExcludedReasons.Length == 0).ToArray();
        var voltages = RepeatMetric.Measure(common.SelectMany(r => frames[r.Index].Power.Cells
            .Where(c => c.Index is 48 or 49).Select(c => (double?)c.Value)));

        var rows = common.Select(r =>
        {
            var frame = frames[r.Index];
            var verdict = Classify(frame, r)!;
            double p = r.D3Minus26!.Value, i = r.D9Minus50!.Value;

            // For v > 0, |p - v*i| < |p| iff p*i > 0 and v*|i| < 2*|p|.
            // Test the endpoints without division. A tie at either end prevents a strict verdict.
            bool alwaysBetter = p * i > 0 && voltages.Maximum * Math.Abs(i) < 2 * Math.Abs(p);
            bool alwaysWorse = i != 0 && (p * i <= 0 || voltages.Minimum * Math.Abs(i) > 2 * Math.Abs(p));

            var missing = frame.Cells.Where(c => c.Index is >= 20 and <= 25 && !c.Value.HasValue)
                .Select(c => $"d[{c.Index}] {c.Reason}").ToArray();
            double? d26MinusSum = frame.Cells.Single(c => c.Index == 26).Value - frame.Sum20To25;
            double? d3Corrected = frame.D3MinusSum - r.Estimate49;
            double? component = frame.Rails.Single(c => c.ComponentIndex == 20).ComponentMinusVI;
            double? a = d3Corrected + component, b = d26MinusSum + component;
            return new
            {
                r.Index, r.D3Minus26, r.D9Minus50, r.Estimate49, r.Estimate48, r.D3Residual49, r.D3Residual48,
                verdict.OppositeSigns, verdict.ExcessAbsoluteError,
                PositiveMultiplierTie = p * i > 0 ? 2 * p / i : (double?)null,
                EstimateCloserThroughout = alwaysBetter, ZeroCloserThroughout = alwaysWorse,
                verdict.ResidualRoundingBound, verdict.ExcessErrorRoundingBound,
                verdict.ResidualExceedsBound, verdict.ComparisonExceedsBound,
                MissingComponents = missing, frame.Sum20To25, frame.D3MinusSum,
                D26MinusSum = d26MinusSum, D3MinusSumMinusEstimate = d3Corrected,
                D20MinusVI = component, D3Remainder = a, D26Remainder = b
            };
        }).ToArray();

        var sums = rows.Where(r => r.Sum20To25.HasValue).ToArray();
        return new
        {
            Scope = "沿用联合分析的七项正值共同帧，原索引从零起。P = d[3] − d[26]，I = d[9] − d[50]，E = d[49] × I。" +
                "列出 P 与 E 反号或超额绝对误差 |P − E| − |P| 为正的帧。平局单列计数。" +
                "在共同帧 d[48] 和 d[49] 的合并闭区间检验所有正乘数 v。仅 P、I 同号非零时存在唯一正平局点 2P/I，低于此点时 vI 优于零差。",
            Rounding = "仅假设 P、E 涉及的五项原值各自最后一次就近舍入为 binary32。每项取向上相邻间距的一半作界。" +
                "残差扰动界包含乘积交叉项，超额绝对误差扰动界再加 P 的扰动界。未涵盖此前量化、采样误差或滤波。",
            Components = "S = d[20..25] 之和，C = d[20] − d[49] × d[50]。两项余量分别为 d[3] − S − E + C 和 d[26] − S + C。" +
                "余量相减等于 P − E 是代数恒等式。同源分量的抵消不能确认测点、单位或形成原因。",
            CommonFrames = rows.Length,
            Excluded = joint.Where(r => r.ExcludedReasons.Length != 0).Select(r => new { r.Index, r.ExcludedReasons }).ToArray(),
            ZeroCloser = rows.Count(r => r.ExcessAbsoluteError > 0),
            Ties = rows.Count(r => r.ExcessAbsoluteError == 0),
            OppositeSigns = rows.Count(r => r.OppositeSigns),
            VoltageCandidates = voltages,
            EstimateCloserThroughout = rows.Count(r => r.EstimateCloserThroughout),
            ZeroCloserThroughout = rows.Count(r => r.ZeroCloserThroughout),
            ResidualExceedsBound = rows.Count(r => r.ResidualExceedsBound),
            ComparisonExceedsBound = rows.Count(r => r.ComparisonExceedsBound),
            CompleteSums = sums.Length,
            ZeroCloserUsingSum = sums.Count(r => Math.Abs(r.D3MinusSumMinusEstimate!.Value) > Math.Abs(r.D3MinusSum!.Value)),
            SameSignRemainders = sums.Count(r => r.D3Remainder * r.D26Remainder > 0),
            SmallerThanBoth = sums.Count(r => Math.Abs(r.D3Residual49!.Value) <
                Math.Min(Math.Abs(r.D3Remainder!.Value), Math.Abs(r.D26Remainder!.Value))),
            Frames = rows.Where(r => r.OppositeSigns || r.ExcessAbsoluteError > 0).ToArray()
        };
    }

    // The upward spacing also bounds the downward spacing at positive powers of two.
    private static double HalfStep(double value) => (float.BitIncrement((float)value) - value) / 2;
}
