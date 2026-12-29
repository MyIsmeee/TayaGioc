namespace TayaGioc.Core;

/// <summary>Common-frame comparisons. Neither the sum nor a nearby PM cell is an independent meter.</summary>
public sealed record PowerComparison(int Frames, int Paired, int Comparable, int D3PositiveD7Zero,
    int D7PositiveD3Zero, RepeatMetric D3, RepeatMetric D7, RepeatMetric D26, RepeatMetric D277,
    RepeatMetric Sum20To25, RepeatMetric AbsoluteD3MinusSum, RepeatMetric AbsoluteD7MinusSum,
    RepeatMetric AbsoluteD26MinusSum, RepeatMetric AbsoluteD277MinusSum,
    RepeatMetric D9Minus50, RepeatMetric D64)
{
    public string Scope => "仅对照同一份 PM 表内的候选。d[20..25] 的和用于检查数值关系，差值不能确认 PPT 或其他字段。";

    public static PowerComparison Analyze(IReadOnlyList<SmuPowerEvidence> frames)
    {
        if (frames.Count == 0) throw new InvalidDataException("没有可核对的 PM 样本。");
        var pairs = frames.Select(f => new
        {
            D3 = f.Power.Cells.Single(c => c.Index == 3).Value,
            D7 = f.Power.Cells.Single(c => c.Index == 7).Value,
            D26 = f.Cells.Single(c => c.Index == 26).Value,
            D277 = f.Cells.Single(c => c.Index == 277).Value,
            f.Sum20To25
        }).Where(p => p.D3.HasValue && p.D7.HasValue).ToArray();

        // An invalid component excludes both residuals for that frame.
        var common = pairs.Where(p => p.Sum20To25.HasValue).ToArray();
        static double? Error(float? candidate, double? sum) =>
            candidate - sum is double difference ? Math.Abs(difference) : null;
        return new(frames.Count, pairs.Length, common.Length,
            pairs.Count(p => p.D3 > 0 && p.D7 == 0), pairs.Count(p => p.D7 > 0 && p.D3 == 0),
            RepeatMetric.Measure(pairs.Select(p => (double?)p.D3)),
            RepeatMetric.Measure(pairs.Select(p => (double?)p.D7)),
            RepeatMetric.Measure(pairs.Select(p => (double?)p.D26)),
            RepeatMetric.Measure(pairs.Select(p => (double?)p.D277)),
            RepeatMetric.Measure(common.Select(p => p.Sum20To25)),
            RepeatMetric.Measure(common.Select(p => Error(p.D3, p.Sum20To25))),
            RepeatMetric.Measure(common.Select(p => Error(p.D7, p.Sum20To25))),
            RepeatMetric.Measure(common.Select(p => Error(p.D26, p.Sum20To25))),
            RepeatMetric.Measure(common.Select(p => Error(p.D277, p.Sum20To25))),
            RepeatMetric.Measure(frames.Select(f => f.D9Minus50)),
            RepeatMetric.Measure(frames.Select(f => (double?)f.Power.Cells.Single(c => c.Index == 64).Value)));
    }
}
