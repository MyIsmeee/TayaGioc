namespace TayaGioc.Core;

/// <summary>Test a fixed sliding maximum against consecutive PM observations, using host time only.</summary>
public static class PowerPeakAnalysis
{
    private sealed record Peak(int Index, long EnvelopeTicks, double EnvelopeMs);

    public static object Analyze(PowerProbeFile probe)
    {
        if (probe.TickFrequency <= 0 || probe.Frames.Count == 0)
            throw new InvalidDataException("峰值对照需要正的单调时钟频率和至少一帧。");

        var rows = probe.Frames.Select(f =>
        {
            var cells = f.Reason == null ? f.Evidence?.Power.Cells : null;
            var peak = cells?.Single(c => c.Index == 64);
            var current = cells?.Single(c => c.Index == 9);
            string? missing = cells == null ? f.Reason ?? "缺少 PM 副本" : null;
            return new
            {
                f.Index, f.PmStartTick, f.PmEndTick,
                D64 = (double?)peak?.Value, D64Reason = missing ?? peak?.Reason,
                D9 = (double?)current?.Value, D9Reason = missing ?? current?.Reason
            };
        }).ToArray();

        List<Peak> peaks = [];
        int adjacent = 0, drops = 0, ties = 0, run = 0, longest = 0, triples = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var right = rows[i];
            if (right.Index < 0 || right.PmStartTick < 0 || right.PmEndTick < right.PmStartTick ||
                i > 0 && (right.Index <= rows[i - 1].Index || right.PmStartTick <= rows[i - 1].PmEndTick))
                throw new InvalidDataException("帧索引或 PM 请求计时顺序异常。");
            if (i == 0) continue;
            var middle = rows[i - 1];
            if (right.Index - middle.Index != 1 || middle.D64 is not > 0 || right.D64 is not > 0)
            {
                run = 0;
                continue;
            }
            adjacent++;
            if (middle.D64 == right.D64) ties++;
            if (middle.D64 > right.D64) drops++;
            run = middle.D64 > right.D64 ? run + 1 : 0;
            longest = Math.Max(longest, run);
            if (i < 2) continue;
            var left = rows[i - 2];
            if (middle.Index - left.Index != 1 || left.D64 is not > 0) continue;
            triples++;
            if (middle.D64 > left.D64 && middle.D64 > right.D64)
            {
                // A strict peak enters after the left observation and expires by the right one.
                long ticks = right.PmEndTick - left.PmStartTick;
                peaks.Add(new(middle.Index, ticks, ticks * 1000d / probe.TickFrequency));
            }
        }

        var pairs = rows.Where(r => r.D64 > 0 && r.D9 > 0).ToArray();
        return new
        {
            Scope = "d[64] 汇总保留有效零值。相邻比较只用连续正值，平局不计下降或严格峰。最长连续下降按下降次数计。" +
                "同帧 d[64] 与 d[9] 均为正才配对，相关系数要求至少三对且双方均有变化。帧索引从零起，最短包络并列取首次。",
            Interpretation = "下降与全程不重置的累计最大值直接输出不符。仅当固定长度的滑动最大值无重置、无后续滤波、量化固定且单调，" +
                "且各次观察时刻都在相应主机请求区间内或相对该区间有相同延迟时，严格峰才要求窗长小于左帧请求开始至右帧请求结束的时长。" +
                "固件采样时刻未知。包络不能确认 EDC、单位、保持时长、读清或滤波机制。",
            probe.TickFrequency, Frames = rows,
            D64 = RepeatMetric.Measure(rows.Select(r => r.D64)),
            AdjacentPairs = adjacent, Drops = drops, Ties = ties, LongestDropRun = longest,
            ConsecutiveTriples = triples, StrictPeakCount = peaks.Count, Peaks = peaks,
            ShortestEnvelope = peaks.MinBy(p => p.EnvelopeTicks),
            D64Minus9 = RepeatMetric.Measure(pairs.Select(r => r.D64 - r.D9)),
            D64D9PearsonR = PowerRelations.Pearson(pairs.Select(r => r.D64!.Value).ToArray(),
                pairs.Select(r => r.D9!.Value).ToArray())
        };
    }
}
