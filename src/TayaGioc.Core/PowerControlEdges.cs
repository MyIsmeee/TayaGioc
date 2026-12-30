namespace TayaGioc.Core;

/// <summary>Compare each response with a no-work transition at the same phase in the same run.</summary>
internal static class PowerControlEdges
{
    internal sealed record Change(double? Low, double? High, double? Point, double? BlankAnchor, double? BlankPoint,
        double? RawChange, double? BlankChange, double? Fraction)
    {
        public double? Span => High - Low;
        public double? CorrectedChange => RawChange - BlankChange;
    }

    internal sealed record Edge(int Run, int Frame, int TargetMs, string Role, string Direction,
        double EarliestMs, double LatestMs, double BlankMs, double CcxContrastWatts,
        Change D3, Change D26, Change D277, string? Exclusion)
    {
        public double? CorrectedGap => D26.CorrectedChange - D277.CorrectedChange;
        public double? PairedFractionGap => D26.Fraction - D277.Fraction;
        // Using one denominator removes a possible sign reversal from unequal spans.
        public double? SharedSpanGap => Exclusion == null ? CorrectedGap / D26.Span : null;
        public bool? Reversed => PairedFractionGap is double a && SharedSpanGap is double b ? a * b < 0 : null;
        public bool? WithinAnchors => Exclusion == null ? D3.Fraction is >= 0 and <= 1 &&
            D26.Fraction is >= 0 and <= 1 && D277.Fraction is >= 0 and <= 1 : null;
    }

    internal static Edge Measure(int run, int target, string role, bool rising, double earliest, double latest,
        double blankMs, PowerProbeFrame low, PowerProbeFrame high, PowerProbeFrame point,
        PowerProbeFrame blankAnchor, PowerProbeFrame blankPoint)
    {
        static double? Read(PowerProbeFrame f, int index) => index == 3
            ? f.Evidence!.Power.Cells.Single(c => c.Index == index).Value
            : f.Evidence!.Cells.Single(c => c.Index == index).Value;
        Change Delta(int index)
        {
            double? a = Read(low, index), b = Read(high, index), value = Read(point, index);
            double? reference = Read(blankAnchor, index), control = Read(blankPoint, index);
            double? step = rising ? value - a : b - value;
            double? noise = rising ? control - reference : reference - control;
            return new(a, b, value, reference, control, step, noise, null);
        }
        static bool Valid(Change c) => c.Low > 0 && c.High > 0 && c.Point > 0 && c.BlankAnchor > 0 && c.BlankPoint > 0;
        double contrast = Math.Min(high.Split!.BeforeRequest.AverageWatts!.Value, high.Split.AfterRequest.AverageWatts!.Value)
            - Math.Max(low.Split!.BeforeRequest.AverageWatts!.Value, low.Split.AfterRequest.AverageWatts!.Value);
        var d3 = Delta(3);
        var d26 = Delta(26);
        var d277 = Delta(277);
        string? reason = !Valid(d3) || !Valid(d26) || !Valid(d277) ? "参照、边沿或空白功率候选缺测或为零" :
            contrast < 5 ? "高低参照的 CCX 窗口间距不足 5 W" :
            d3.Span < 5 || d26.Span < 5 || d277.Span < 5 ? "至少一项功率候选的参照增量不足 5" : null;
        Change Normalize(Change c) => reason == null ? c with { Fraction = c.CorrectedChange / c.Span } : c;
        return new(run, point.Index, target, role, rising ? "rise" : "fall", earliest, latest, blankMs,
            contrast, Normalize(d3), Normalize(d26), Normalize(d277), reason);
    }

    internal static object Summarize(IReadOnlyList<Edge> rows) =>
        rows.GroupBy(r => (r.TargetMs, r.Direction)).OrderBy(g => g.Key.TargetMs)
            .ThenBy(g => g.Key.Direction, StringComparer.Ordinal).Select(g => new
            {
                g.Key.TargetMs, g.Key.Direction, Runs = g.Select(e => e.Run).Distinct().Count(), Edges = g.Count(),
                EarliestMs = g.Min(e => e.EarliestMs), LatestMs = g.Max(e => e.LatestMs),
                BlankOffsetMs = RepeatMetric.Measure(g.Select(e => (double?)(e.BlankMs - e.EarliestMs))),
                CorrectedGap = RepeatMetric.Measure(g.Select(e => e.CorrectedGap)),
                D3Fraction = RepeatMetric.Measure(g.Select(e => e.D3.Fraction)),
                D26Fraction = RepeatMetric.Measure(g.Select(e => e.D26.Fraction)),
                D277Fraction = RepeatMetric.Measure(g.Select(e => e.D277.Fraction)),
                PairedFractionGap = RepeatMetric.Measure(g.Select(e => e.PairedFractionGap)),
                SharedSpanGap = RepeatMetric.Measure(g.Select(e => e.SharedSpanGap)),
                Reversals = g.Count(e => e.Reversed == true), InRange = g.Count(e => e.WithinAnchors == true)
            }).ToArray();
}
