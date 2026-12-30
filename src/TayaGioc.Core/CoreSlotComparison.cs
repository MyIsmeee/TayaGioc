using System.Numerics;

namespace TayaGioc.Core;

public sealed record CoreSlotSummary(string Name, int Total, int Used, CoreSlotFit? Direct, CoreSlotFit? Scaled,
    int Improved, int Worsened, CoreSlotExample? WorstRegression)
{
    public int Omitted => Total - Used;
    public int Unchanged => Used * 6 - Improved - Worsened;
}

public sealed record CoreSlotFit(CoreSlotError Fixed, int[] BestSlots, double BestMae, int Ties,
    int[] RunnerUpSlots, double RunnerUpMae, CoreSlotChannel[] ByCore, int[]? TrainingSlots,
    double? TrainingMae, bool? TrainingWins);

public sealed record CoreSlotChannel(int Core, int Slot, int? BestSlot, CoreSlotError Fixed, double[] MaeBySlot);

public sealed record CoreSlotError(double Mae, double MedianAbsolute, double MaximumAbsolute, double Bias,
    CoreSlotExample Worst);

public sealed record CoreSlotExample(int Window, int Core, double Raw, double Watts, double DirectError,
    double ScaledError);

public static partial class CoreSlots
{
    private static CoreSlotSummary Measure(string name, IEnumerable<CoreSlotWindow> rows, CoreSlotSummary? training = null)
    {
        var all = rows.ToArray();
        var used = all.Where(w => w.Reason == null).ToArray();
        if (used.Length == 0) return new(name, all.Length, 0, null, null, 0, 0, null);

        var points = used.SelectMany(w => w.Channels.Select(c => new CoreSlotExample(w.Index, c.Core,
            c.Raw!.Value, c.Watts!.Value, c.DirectError!.Value, c.ScaledError!.Value))).ToArray();
        // Compare absolute residuals before rounding to double. The common denominator
        // is 2^149 * 100000 * dt, so only dt varies when ordering regressions.
        int improved = 0, worsened = 0;
        CoreSlotExample? worst = null;
        BigInteger largest = 0;
        ulong largestTime = 1;
        foreach (var (i, row) in used.Index())
        foreach (var c in row.Channels)
        {
            ulong dt = c.Delta100ns!.Value;
            BigInteger x = BinaryUnits(c) * dt;
            BigInteger y = (BigInteger)c.DeltaPWh!.Value * 3600 << 149;
            BigInteger change = BigInteger.Abs(x * 98304 - y) - BigInteger.Abs(x * 100000 - y);
            if (change.Sign < 0) improved++;
            if (change.Sign <= 0) continue;
            worsened++;
            if (change * largestTime <= largest * dt) continue;
            worst = points[6 * i + c.Core];
            largest = change;
            largestTime = dt;
        }
        return new(name, all.Length, used.Length,
            Rank(used, points, false, training?.Direct), Rank(used, points, true, training?.Scaled),
            improved, worsened, worst);
    }

    private static BigInteger BinaryUnits(CoreSlotReading c) => new(Math.ScaleB(c.Raw!.Value, 149));

    private static CoreSlotFit Rank(CoreSlotWindow[] rows, CoreSlotExample[] points, bool scaled,
        CoreSlotFit? training)
    {
        // MAE differences can cancel exactly, even for distinct columns. Rank in integer units.
        // Binary32 values are multiples of 2^-149. The remaining common denominator is
        // 100000 * lcm(device intervals), with EMI at 3600/100000 and the candidate at 98304/100000.
        BigInteger span = BigInteger.One;
        foreach (var row in rows)
        foreach (var channel in row.Channels)
        {
            ulong dt = channel.Delta100ns!.Value;
            span = span / BigInteger.GreatestCommonDivisor(span, dt) * dt;
        }
        BigInteger multiplier = span * (scaled ? 98304 : 100000);
        BigInteger[,] cost = new BigInteger[6, 6];
        double[,] absolute = new double[6, 6];
        foreach (var row in rows)
        {
            var exact = row.Channels.Select(c => BinaryUnits(c) * multiplier).ToArray();
            foreach (var channel in row.Channels)
            {
                BigInteger energy = span / channel.Delta100ns!.Value * channel.DeltaPWh!.Value * 3600 << 149;
                for (int j = 0; j < 6; j++)
                {
                    cost[channel.Core, j] += BigInteger.Abs(exact[j] - energy);
                    double value = (scaled ? row.Channels[j].Scaled : row.Channels[j].Raw)!.Value;
                    absolute[channel.Core, j] += Math.Abs(value - channel.Watts!.Value);
                }
            }
        }

        BigInteger Sum(int[] order)
        {
            BigInteger total = 0;
            for (int i = 0; i < 6; i++) total += cost[i, order[i]];
            return total;
        }
        var ranked = SixPermutations.All().Select(order => (Order: order, Score: Sum(order))).OrderBy(p => p.Score).ToArray();
        int ties = ranked.Count(p => p.Score == ranked[0].Score);
        static int[] Slots(int[] order) => order.Select(i => i + 1).ToArray();
        double Mae(int[] order) => order.Select((j, i) => absolute[i, j]).Average() / rows.Length;
        int[]? selected = training?.BestSlots is { Length: 6 } slots ? slots : null;
        int[]? trained = selected?.Select(s => s - 1).ToArray();
        double Error(CoreSlotExample e) => scaled ? e.ScaledError : e.DirectError;
        CoreSlotError Stats(CoreSlotExample[] set)
        {
            var errors = set.Select(e => Math.Abs(Error(e))).Order().ToArray();
            double median = (errors[(errors.Length - 1) / 2] + errors[errors.Length / 2]) / 2;
            return new(errors.Average(), median, errors[^1], set.Average(Error), set.MaxBy(e => Math.Abs(Error(e)))!);
        }
        var columns = Enumerable.Range(0, 6);
        CoreSlotChannel Channel(int i)
        {
            var order = columns.OrderBy(j => cost[i, j]).ToArray();
            return new(i, i + 1, cost[i, order[0]] == cost[i, order[1]] ? null : order[0] + 1,
                Stats(points.Where(e => e.Core == i).ToArray()), columns.Select(j => absolute[i, j] / rows.Length).ToArray());
        }
        return new(Stats(points), ties == 1 ? Slots(ranked[0].Order) : [], Mae(ranked[0].Order), ties,
            ranked[1].Score != ranked[0].Score && ranked[1].Score != ranked[2].Score ? Slots(ranked[1].Order) : [],
            Mae(ranked[1].Order), columns.Select(Channel).ToArray(), selected, trained == null ? null : Mae(trained),
            trained == null ? null : ties == 1 && Sum(trained) == ranked[0].Score);
    }
}
