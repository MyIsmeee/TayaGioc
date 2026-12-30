namespace TayaGioc.Core;

/// <summary>Compare matched endpoints with and without an intervening PM request.</summary>
public static class PowerReadEffect
{
    private sealed record Contrast(double? ReadEnd, double? SkipEnd, double? HighGap, double? LowGap,
        string[] Missing)
    {
        public double? EndGap => SkipEnd - ReadEnd;
        public double? HighAdjusted => EndGap - HighGap;
        public double? LowAdjusted => EndGap - LowGap;
    }

    private static Contrast Compare(PowerControlPair pair, int index)
    {
        List<string> missing = [];
        double? Read(PowerProbeFrame frame, string phase)
        {
            var cell = frame.Evidence?.Power.Cells.Single(c => c.Index == index);
            if (frame.Reason == null && cell?.Value is float value) return value;
            missing.Add($"{phase} · {frame.Reason ?? cell?.Reason ?? "缺少 PM 副本"}");
            return null;
        }
        return new(Read(pair.Read.End, "中途读取段终点"), Read(pair.Skip.End, "省略读取段终点"),
            Read(pair.Skip.High, "省略读取段高参照") - Read(pair.Read.High, "中途读取段高参照"),
            Read(pair.Skip.Low, "省略读取段前低参照") - Read(pair.Read.Low, "中途读取段前低参照"), [.. missing]);
    }

    private static object Summarize(IEnumerable<Contrast> source)
    {
        var rows = source.ToArray();
        return new
        {
            EndGap = RepeatMetric.Measure(rows.Select(r => r.EndGap)),
            Positive = rows.Count(r => r.EndGap > 0), Ties = rows.Count(r => r.EndGap == 0),
            Negative = rows.Count(r => r.EndGap < 0),
            HighAdjusted = RepeatMetric.Measure(rows.Select(r => r.HighAdjusted)),
            LowAdjusted = RepeatMetric.Measure(rows.Select(r => r.LowAdjusted))
        };
    }

    public static object Analyze(IReadOnlyList<PowerControlPair> pairs)
    {
        if (pairs.Count == 0 || pairs.Any(p => p.Read.Fall == null || p.Skip.Fall != null))
            throw new InvalidDataException("每对需包含一次中途请求和一次省略该请求的对照。");
        var rows = pairs.Select(p => new
        {
            p.Run, p.TargetMs, p.ReadFirst,
            ReadEndMs = p.Read.StopToEndMs, SkipEndMs = p.Skip.StopToEndMs,
            EndGapMs = p.Skip.StopToEndMs - p.Read.StopToEndMs,
            ReadDurationMs = p.Read.DurationMs, SkipDurationMs = p.Skip.DurationMs,
            DurationGapMs = p.Skip.DurationMs - p.Read.DurationMs,
            D64 = Compare(p, 64), D9 = Compare(p, 9), D50 = Compare(p, 50)
        }).ToArray();
        return new
        {
            Scope = "差值均为省略中途 PM 请求的一段减去有该请求的一段。终点延时从最后一条工作线程停止计至终点请求开始。" +
                "按计划延时与有中途请求的一段是否在先分组，列出延时和脉宽的绝对差，不据此剔除。" +
                "终点原差另分别扣除高参照差、切换前低参照差。有效零值保留，各项独立计数，正负和平局只计终点原差。",
            Interpretation = "背景活动、脉宽与观测时刻偏差均可能影响结果。终点差不能确认 EDC、读清或保持时长，" +
                "无差异也不能排除终点前已消失的影响。",
            Pairs = rows,
            Groups = rows.GroupBy(r => (r.TargetMs, r.ReadFirst)).OrderBy(g => g.Key.TargetMs)
                .ThenByDescending(g => g.Key.ReadFirst).Select(g => new
                {
                    g.Key.TargetMs, g.Key.ReadFirst, Count = g.Count(),
                    AbsoluteEndGapMs = RepeatMetric.Measure(g.Select(r => (double?)Math.Abs(r.EndGapMs))),
                    AbsoluteDurationGapMs = RepeatMetric.Measure(g.Select(r => (double?)Math.Abs(r.DurationGapMs))),
                    D64 = Summarize(g.Select(r => r.D64)), D9 = Summarize(g.Select(r => r.D9)),
                    D50 = Summarize(g.Select(r => r.D50))
                }).ToArray()
        };
    }
}
