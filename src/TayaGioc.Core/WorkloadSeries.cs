namespace TayaGioc.Core;

public sealed record RepeatMetric(int Count, double? Median, double? Minimum, double? Maximum,
    double? MedianAbsoluteDeviation)
{
    internal static RepeatMetric Measure(IEnumerable<double?> readings)
    {
        static double Middle(double[] sorted)
        {
            int i = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[i] : (sorted[i - 1] + sorted[i]) / 2;
        }

        var values = readings.Where(v => v.HasValue).Select(v => v.GetValueOrDefault()).Where(double.IsFinite).Order().ToArray();
        if (values.Length == 0) return new(0, null, null, null, null);
        double median = Middle(values);
        double? mad = values.Length < 2 ? null : Middle(values.Select(v => Math.Abs(v - median)).Order().ToArray());
        return new(values.Length, median, values[0], values[^1], mad);
    }
}

/// <summary>One group of comparable, non-overlapping runs. Each available reading has equal weight.</summary>
public sealed class WorkloadSeries
{
    public const int MaxRuns = 64;
    public static WorkloadSeries Empty { get; } = new([]);
    public IReadOnlyList<WorkloadRun> Runs { get; }
    public RepeatMetric Duration { get; }
    public RepeatMetric Throughput { get; }
    public RepeatMetric JoulesPerUnit { get; }

    private WorkloadSeries(List<WorkloadRun> runs)
    {
        Runs = runs.AsReadOnly();
        Duration = RepeatMetric.Measure(runs.Select(r => (double?)r.Seconds));
        Throughput = RepeatMetric.Measure(runs.Select(r => (double?)r.Throughput));
        JoulesPerUnit = RepeatMetric.Measure(runs.Select(r => r.JoulesPerUnit));
    }

    public WorkloadSeries Append(IEnumerable<WorkloadRun> runs, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var next = new List<WorkloadRun>(Runs);
        WorkloadRun? firstAdded = null;
        foreach (var run in runs)
        {
            token.ThrowIfCancellationRequested();
            if (next.Count >= MaxRuns) throw new InvalidDataException($"每组最多 {MaxRuns} 次测量。");
            InvalidDataException Invalid(string reason) => new($"新增的第 {next.Count - Runs.Count + 1} 次测量无法加入，{reason}。");
            if (run == null) throw Invalid("缺少负载结果");
            if (run.MissingConfiguration() is string missing) throw Invalid(missing);
            // Each batch file shares one parsed snapshot. Compare that snapshot
            // to the previous batch just once, and still check each declaration.
            if (next.Count > 0 && run.DifferenceFrom(firstAdded ?? next[0]) is string mismatch) throw Invalid(mismatch);

            // Different CSV exports may contain the same measurements. Compare absolute instants across files.
            if (next.Any(other => run.Result.Start < other.Result.End && other.Result.Start < run.Result.End))
                throw Invalid("时段与组内记录重复或重叠");
            next.Add(run);
            firstAdded ??= run;
        }
        token.ThrowIfCancellationRequested();
        if (next.Count == Runs.Count) return this;
        next.Sort((a, b) => a.Result.Start.CompareTo(b.Result.Start));
        return new(next);
    }

    public WorkloadSeries RemoveAt(int index)
    {
        var next = new List<WorkloadRun>(Runs);
        next.RemoveAt(index);
        return next.Count == 0 ? Empty : new(next);
    }
}
