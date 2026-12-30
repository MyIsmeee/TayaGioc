namespace TayaGioc.Core;

/// <summary>Offline comparisons of alternative explanations for the same PM words.</summary>
public static class PowerRelations
{
    public static object Analyze(IReadOnlyList<SmuPowerEvidence> frames)
    {
        if (frames.Count == 0) throw new InvalidDataException("没有可核对的 PM 样本。");
        var rows = frames.Select((frame, index) => new Row(frame, index)).ToArray();
        var powers = rows.Where(r => r.Positive(3, 26, 277)).ToArray();
        var currents = rows.Where(r => r.Positive(9, 50)).ToArray();
        // All four alternatives use exactly the same frame set, even when only one voltage is missing.
        var common = powers.Where(r => r.Positive(9, 50, 48, 49)).ToArray();
        var d64 = frames.Select(f => f.Power.Cells.Single(c => c.Index == 64).Value)
            .Where(v => v.HasValue).Select(v => v.GetValueOrDefault()).ToArray();
        return new
        {
            Scope = "仅核对同一 PM 表的数值关系，不能确认字段、单位或采样窗口。间距、乘积和轨道按组取原值均为正的共同帧。" +
                "索引从零起，记录首次达到最大非零间距的帧。半间距不代表仪器精度。乘积为电压候选 × (d[9] − d[50])，同号只计两项均非零的帧。" +
                "相关系数至少需要三帧且双方均有变化。d[64] 单独统计有效值、零值及正的 0.5 整数倍。",
            Frames = frames.Count,
            SumControl = SumControl(frames),
            Gaps = new
            {
                D3Minus26 = Gap(powers, 3, 26),
                D3Minus277 = Gap(powers, 3, 277),
                D26Minus277 = Gap(powers, 26, 277),
                D9Minus50 = Gap(currents, 9, 50)
            },
            Products = new[] { Product(common, 3, 48), Product(common, 3, 49),
                Product(common, 277, 48), Product(common, 277, 49) },
            Rails = frames[0].Rails.Select(rail => Rail(rows, rail.Rail, rail.MirrorIndex)).ToArray(),
            D64 = new
            {
                Valid = d64.Length,
                Zero = d64.Count(x => x == 0),
                PositiveHalfSteps = d64.Count(x => x > 0 && x % 0.5f == 0)
            }
        };
    }

    // If the last two terms are near unity, a small residual cannot tell six powers
    // apart from four terms plus a constant. Keep the two hypotheses on the same rows.
    private static object SumControl(IReadOnlyList<SmuPowerEvidence> frames)
    {
        var rows = frames.Select(f =>
        {
            double? Value(int i) => f.Cells.Single(c => c.Index == i).Value;
            double? four = Value(20) + Value(21) + Value(22) + Value(23);
            return new { FourGap = Value(26) - four, SixGap = Value(26) - f.Sum20To25,
                D24 = Value(24), D25 = Value(25) };
        }).Where(r => r.SixGap.HasValue).ToArray();
        return new
        {
            Scope = "仅比较 d[26] 与两种算式。常数 2 用来替换接近 1 的 d[24] 和 d[25]，不指代两瓦实测功率。",
            D24 = RepeatMetric.Measure(rows.Select(r => r.D24)),
            D25 = RepeatMetric.Measure(rows.Select(r => r.D25)),
            D26MinusSum20To23 = RepeatMetric.Measure(rows.Select(r => r.FourGap)),
            AbsoluteFourPlusTwoError = RepeatMetric.Measure(rows.Select(r => (double?)Math.Abs(r.FourGap!.Value - 2))),
            AbsoluteSixError = RepeatMetric.Measure(rows.Select(r => (double?)Math.Abs(r.SixGap!.Value)))
        };
    }

    private sealed class Row
    {
        private readonly Dictionary<int, double> positive = [];
        public int Index { get; }
        public double this[int index] => positive[index];

        public Row(SmuPowerEvidence frame, int index)
        {
            Index = index;
            foreach (var cell in frame.Power.Cells)
                if (cell.Value is float value && value > 0) positive.Add(cell.Index, value);
            foreach (var word in frame.Cells)
                if (word.Value is float extra && extra > 0) positive.Add(word.Index, extra);
        }

        public bool Positive(params ReadOnlySpan<int> indices)
        {
            foreach (int index in indices)
                if (!positive.ContainsKey(index)) return false;
            return true;
        }
    }

    private static object Gap(Row[] rows, int left, int right)
    {
        double Distance(Row row) => Math.Abs(row[left] - row[right]);
        var gaps = RepeatMetric.Measure(rows.Select(r => (double?)Distance(r)));
        return new
        {
            AbsoluteGap = gaps,
            HalfMaximumGap = gaps.Maximum / 2,
            MaximumFrameIndex = gaps.Maximum > 0 ? rows.First(r => Distance(r) == gaps.Maximum).Index : (int?)null
        };
    }

    private static object Product(Row[] rows, int index, int voltage)
    {
        var pairs = rows.Select(r => (X: r[index] - r[26], Y: r[voltage] * (r[9] - r[50]))).ToArray();
        return new
        {
            Difference = $"d[{index}] − d[26]",
            VoltageIndex = voltage,
            PearsonR = Pearson(pairs.Select(p => p.X).ToArray(), pairs.Select(p => p.Y).ToArray()),
            NonzeroPairs = pairs.Count(p => p.X != 0 && p.Y != 0),
            SameSign = pairs.Count(p => p.X * p.Y > 0),
            AbsoluteResidual = RepeatMetric.Measure(pairs.Select(p => (double?)Math.Abs(p.X - p.Y)))
        };
    }

    internal static double? Pearson(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count < 3 || x.Count != y.Count || x.All(v => v == x[0]) || y.All(v => v == y[0]))
            return null;
        double meanX = x.Average(), meanY = y.Average();
        double xx = 0, yy = 0, xy = 0;
        for (int i = 0; i < x.Count; i++)
        {
            double dx = x[i] - meanX, dy = y[i] - meanY;
            xx += dx * dx;
            yy += dy * dy;
            xy += dx * dy;
        }
        double r = xy / (Math.Sqrt(xx) * Math.Sqrt(yy));
        return double.IsFinite(r) ? Math.Clamp(r, -1, 1) : null;
    }

    private static object Rail(Row[] rows, string name, int mirror)
    {
        int request = mirror - 3, measured = mirror - 2, current = mirror - 1;
        var errors = rows.Where(r => r.Positive(request, measured, current, mirror))
            .Select(r => (Request: Math.Abs(r[mirror] - r[request] * r[current]),
                Measured: Math.Abs(r[mirror] - r[measured] * r[current]))).ToArray();
        return new
        {
            Rail = name,
            MirrorIndex = mirror,
            RequestAbsoluteResidual = RepeatMetric.Measure(errors.Select(e => (double?)e.Request)),
            MeasuredAbsoluteResidual = RepeatMetric.Measure(errors.Select(e => (double?)e.Measured)),
            RequestCloser = errors.Count(e => e.Request < e.Measured),
            MeasuredCloser = errors.Count(e => e.Request > e.Measured),
            Ties = errors.Count(e => e.Request == e.Measured)
        };
    }
}
