using TayaGioc.Core;

internal static class WorkloadSeriesTests
{
    public static void Run(Action<bool, string> check)
    {
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException ex) { check(ex.Message.Length > 0, reason); return; }
            throw new InvalidOperationException("Invalid series accepted: " + reason);
        }

        var configuration = SnapshotCodec.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "demo.json")))
            with { ActivePowerPlan = "平衡" };
        var start = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.FromHours(8));
        WorkloadRun Sample(DateTimeOffset from, double seconds, double? watts, bool partial = false,
            bool linked = true, string version = "1.0", decimal completed = 4m)
        {
            var history = new MetricHistory(configuration.Cores, true);
            void Frame(DateTimeOffset time, double? power) =>
                history.Add(new(time, null, null, null, power, null, null, null, null, null,
                    new double?[configuration.Cores.Count]));
            for (int i = 0; i < seconds; i++) Frame(from.AddSeconds(i), watts);
            var end = from.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
            Frame(end, partial ? null : watts);
            var replay = MetricHistory.Replay.Parse(history.ToCsv());
            var result = new WorkloadResult(replay.CsvSha256, "平台", "渲染", version, "场景", "帧", completed, from, end);
            var run = WorkloadRun.Match(replay, result);
            return linked ? run.WithConfiguration(configuration) : run;
        }

        var empty = WorkloadSeries.Empty;
        var none = new RepeatMetric(0, null, null, null, null);
        check(empty.Runs.Count == 0 && empty.Duration == none && empty.Throughput == none &&
            empty.JoulesPerUnit == none && empty.Append([]).Runs.Count == 0, "No estimates for an empty group");
        var a = Sample(start, 1, 0);
        var b = Sample(start.AddSeconds(1).ToUniversalTime(), 2, 4);
        var c = Sample(start.AddSeconds(3).ToOffset(TimeSpan.FromHours(-3)), 4, 4);
        var d = Sample(start.AddSeconds(7), 8, 4, partial: true);
        var one = empty.Append([a]);
        check(one.Duration == new RepeatMetric(1, 1, 1, 1, null) &&
            one.JoulesPerUnit == new RepeatMetric(1, 0, 0, 0, null), "One covered zero is valid without a deviation");
        var batch = new[] { d, c, b };
        var series = one.Append(batch);
        batch[0] = a;
        check(series.Runs.SequenceEqual([a, b, c, d]) && one.Runs.SequenceEqual([a]) && empty.Runs.Count == 0,
            "Sort by absolute time across files and offsets, allow touching endpoints and copy the input collection");
        check(series.Runs is not IList<WorkloadRun> list || list.IsReadOnly, "No externally writable list");
        check(series.Duration == new RepeatMetric(4, 3, 1, 8, 1.5) &&
            series.Throughput == new RepeatMetric(4, 1.5, .5, 4, .75), "Independent unweighted even medians and raw MAD");
        check(d.EnergyJoules > 0 && series.JoulesPerUnit == new RepeatMetric(3, 2, 0, 4, 2),
            "Exclude partial coverage from energy only and preserve the unscaled odd MAD");
        var absent = Sample(start.AddSeconds(15), 1, null);
        var sparse = empty.Append([absent, d]);
        check(sparse.JoulesPerUnit == none && sparse.Throughput.Count == 2 &&
            sparse.Append([a]).JoulesPerUnit == one.JoulesPerUnit, "Each metric counts only its own usable values");

        var middleRemoved = series.RemoveAt(1);
        check(middleRemoved.Runs.SequenceEqual([a, c, d]) && middleRemoved.Duration == new RepeatMetric(3, 4, 1, 8, 3) &&
            middleRemoved.JoulesPerUnit == new RepeatMetric(2, 2, 0, 4, 2) && series.Runs.Count == 4,
            "Deleting a sorted row recomputes statistics without modifying the original");
        check(series.RemoveAt(0).RemoveAt(2).Runs.SequenceEqual([b, c]) && one.RemoveAt(0).Duration == none &&
            middleRemoved.Append([b]).Runs.SequenceEqual(series.Runs), "Delete either endpoint and reinsert in order");
        foreach (int bad in new[] { -1, series.Runs.Count })
        {
            try { series.RemoveAt(bad); throw new InvalidOperationException("Accepted invalid removal index."); }
            catch (ArgumentOutOfRangeException) { check(series.Runs.Count == 4, "Out-of-range removal preserves series"); }
        }

        Reject(() => empty.Append([null!]), "Missing run");
        Reject(() => empty.Append([Sample(start, 1, 4, linked: false)]), "Even the first run requires its own snapshot");
        Reject(() => empty.Append([a.WithConfiguration(configuration with { Bios = "" })]), "Incomplete configuration");
        Reject(() => one.Append([c, b.WithConfiguration(configuration with { Bios = "Other" })]), "Mixed configuration");
        Reject(() => one.Append([b, Sample(start.AddSeconds(3), 1, 2, version: "2")]), "Mixed workload version");
        Reject(() => one.Append([Sample(start.AddSeconds(1), 1, 4, completed: 4.000000001m)]), "Mixed quantities");
        Reject(() => one.Append([a]), "Duplicate run");
        var copy = Sample(start.ToUniversalTime(), 1, 1);
        check(copy.Result.CsvSha256 != a.Result.CsvSha256, "Equivalent interval in distinct recordings");
        Reject(() => empty.Append([a, copy]), "Duplicate interval in another file");
        Reject(() => one.Append([Sample(start.AddSeconds(1).AddTicks(-1), 1, 0)]), "One tick of overlap");
        Reject(() => one.Append([c, b, Sample(start.AddSeconds(4), 1, 1)]), "Overlap within a batch");
        Reject(() => empty.Append([c, Sample(start, 8, 1)]), "New interval contains an earlier entry");
        check(one.Runs.SequenceEqual([a]) && one.Duration.Count == 1, "Failed batch leaves no partial rows");

        var outlier = Sample(start.AddSeconds(2), 1, 1e12);
        var extremes = one.Append([outlier, Sample(start.AddSeconds(1), 1, 0)]);
        check(extremes.JoulesPerUnit == new RepeatMetric(3, 0, 0, 2.5e11, 0),
            "Retain outliers even when the median and MAD are zero");
        var tiny = Sample(start, 1e-7, 1e12, completed: 1_000_000_000_000_000m);
        check(empty.Append([tiny]).Throughput.Median is > 1e21 and < 1e23, "Sub-millisecond high throughput remains finite");

        int visited = 0;
        IEnumerable<WorkloadRun> Rows()
        {
            for (int i = 0; i < WorkloadSeries.MaxRuns + 3; i++)
            {
                visited++;
                yield return Sample(start.AddSeconds(i), 1, 1);
            }
        }
        var full = empty.Append(Rows().Take(WorkloadSeries.MaxRuns));
        check(full.Runs.Count == 64 && full.Duration == new RepeatMetric(64, 1, 1, 1, 0), "Accept the exact group limit");
        visited = 0;
        Reject(() => empty.Append(Rows()), "Too many measurements");
        check(visited == 65, "Stop reading the source after the first excess run");
        visited = 0;
        var canceled = new CancellationToken(true);
        try { empty.Append(Rows(), canceled); throw new InvalidOperationException("Ignored pre-cancellation."); }
        catch (OperationCanceledException ex) { check(ex.CancellationToken == canceled && visited == 0, "Cancel before enumeration"); }
        using var stop = new CancellationTokenSource();
        IEnumerable<WorkloadRun> Interrupted()
        {
            yield return b;
            stop.Cancel();
        }
        try { one.Append(Interrupted(), stop.Token); throw new InvalidOperationException("Ignored late cancellation."); }
        catch (OperationCanceledException ex)
        {
            check(ex.CancellationToken == stop.Token && one.Runs.SequenceEqual([a]), "Cancel before committing the batch");
        }
    }
}
