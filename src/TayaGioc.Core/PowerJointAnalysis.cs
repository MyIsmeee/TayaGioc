namespace TayaGioc.Core;

/// <summary>Test fixed, unscaled PM differences against zero and each other on the same frames.</summary>
public static class PowerJointAnalysis
{
    public static object Analyze(IReadOnlyList<SmuPowerEvidence> frames)
    {
        if (frames.Count == 0) throw new InvalidDataException("没有可核对的 PM 样本。");
        var rows = frames.Select(Read).ToArray();
        var common = rows.Where(r => r.ExcludedReasons.Length == 0).ToArray();
        return new
        {
            Scope = "同一 PM 表内分别用 d[49] 和 d[48] 乘以 (d[9] − d[50]) 估计功率差，残差为差值减估计，不拟合斜率或截距。" +
                "明细保留可算项，汇总要求七项原值均为正。差值为零仍比较绝对误差，不计同号或反号。" +
                "误差改善量为零差假设的绝对误差减去估计的绝对误差。逐次删去一个共同帧后若少于三帧或任一序列恒定，相关系数无定义。" +
                "帧索引从零起，极值并列取首次。结果不能确认字段、测点或单位。",
            Frames = rows,
            CommonFrames = common.Length,
            AbsoluteEstimateGap = RepeatMetric.Measure(common.Select(r =>
                (double?)Math.Abs(r.Estimate49!.Value - r.Estimate48!.Value))),
            IdenticalEstimates = common.Count(r => r.Estimate49 == r.Estimate48),
            D3Minus26 = Compare(common, r => r.D3Minus26),
            D277Minus26 = Compare(common, r => r.D277Minus26)
        };
    }

    internal sealed record Row(int Index, string[] ExcludedReasons, double? D3Minus26, double? D277Minus26,
        double? D9Minus50, double? Estimate49, double? Estimate48)
    {
        public double? D3Residual49 => D3Minus26 - Estimate49;
        public double? D3Residual48 => D3Minus26 - Estimate48;
        public double? D277Residual49 => D277Minus26 - Estimate49;
        public double? D277Residual48 => D277Minus26 - Estimate48;
    }

    internal static Row Read(SmuPowerEvidence frame, int index)
    {
        List<string> reasons = [];
        void Check(int i, float? value, string? reason)
        {
            if (value is not > 0) reasons.Add($"d[{i}] {reason ?? "原值为零"}");
        }
        foreach (var cell in frame.Power.Cells)
            if (cell.Index is 3 or 9 or 48 or 49 or 50) Check(cell.Index, cell.Value, cell.Reason);
        foreach (var word in frame.Cells)
            if (word.Index is 26 or 277) Check(word.Index, word.Value, word.Reason);

        double? Estimate(int i) => frame.Power.Cells.Single(c => c.Index == i).Value * frame.D9Minus50;
        return new(index, [.. reasons], frame.D3Minus26, -frame.D26Minus277, frame.D9Minus50,
            Estimate(49), Estimate(48));
    }

    private static object Compare(Row[] rows, Func<Row, double?> difference)
    {
        var observed = rows.Select(r => difference(r)!.Value).ToArray();
        var d49 = rows.Select(r => r.Estimate49!.Value).ToArray();
        var d48 = rows.Select(r => r.Estimate48!.Value).ToArray();
        var errors49 = observed.Select((x, i) => Math.Abs(x - d49[i])).ToArray();
        var errors48 = observed.Select((x, i) => Math.Abs(x - d48[i])).ToArray();
        var indices = Enumerable.Range(0, rows.Length).ToArray();

        object AgainstZero(double[] estimate, double[] errors)
        {
            var gain = observed.Select((x, i) => Math.Abs(x) - errors[i]).ToArray();
            var deleted = indices.Select(i => PowerRelations.Pearson(
                observed.Where((_, j) => j != i).ToArray(), estimate.Where((_, j) => j != i).ToArray())).ToArray();
            var range = RepeatMetric.Measure(deleted);
            int? Omitted(double? r) => r == null ? null : rows[Array.IndexOf(deleted, r)].Index;
            return new
            {
                EstimateCloser = gain.Count(g => g > 0),
                ZeroCloser = gain.Count(g => g < 0),
                Ties = gain.Count(g => g == 0),
                AbsoluteErrorReduction = RepeatMetric.Measure(gain.Select(g => (double?)g)),
                LeaveOneOutPearsonR = range,
                Undefined = deleted.Length - range.Count,
                MinimumOmittedFrame = Omitted(range.Minimum),
                MaximumOmittedFrame = Omitted(range.Maximum)
            };
        }

        // Both voltage candidates are positive, so either estimate gives the same sign.
        return new
        {
            BothPositive = indices.Count(i => observed[i] > 0 && d49[i] > 0),
            BothNegative = indices.Count(i => observed[i] < 0 && d49[i] < 0),
            OppositeSigns = indices.Count(i => observed[i] * d49[i] < 0),
            EitherZero = indices.Count(i => observed[i] == 0 || d49[i] == 0),
            D49Closer = indices.Count(i => errors49[i] < errors48[i]),
            D48Closer = indices.Count(i => errors48[i] < errors49[i]),
            Ties = indices.Count(i => errors48[i] == errors49[i]),
            D49 = AgainstZero(d49, errors49),
            D48 = AgainstZero(d48, errors48)
        };
    }
}
