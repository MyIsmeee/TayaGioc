using System.Text;
using TayaGioc.Core;

internal static class ReplayTests
{
    public static void Run(Action<bool, string> check)
    {
        var origin = new DateTimeOffset(2026, 5, 31, 23, 59, 58, 125, TimeSpan.FromHours(8));
        var history = new MetricHistory([new(2, 10, [], 0), new(0, 10, [], 0)], true);
        string Row(double elapsed, double? cpu, double? temp, double? core = 0)
        {
            var stamp = origin.AddSeconds(elapsed);
            if (elapsed >= 2) stamp = stamp.ToOffset(TimeSpan.FromHours(7));
            history.Add(new(stamp, cpu, 25, temp, 20 + elapsed, 450 + elapsed,
                null, null, null, null, [core, null]));
            return history.LatestCsvLine!;
        }

        var data = MetricHistory.Replay.Parse(string.Join("\n", history.CsvHeader,
            Row(0, 0, 70), Row(1, 90, 72, 99), Row(2, null, 74), Row(3, 45, 74),
            Row(150, 90, null), Row(151, 10, 68)));
        check(data.LoadPeakPosition == 1 && data.TemperaturePeakPosition == 2,
            "First peak over the whole file, beyond the rolling window");
        check(data.FractionAt(0) == 0 && data.FractionAt(5) == 1 &&
            Math.Abs(data.FractionAt(2) - 2d / 151) < 1e-12, "Real elapsed times across offset and day boundaries");
        check(data.NearestPosition(-1) == 0 && data.NearestPosition(2) == 5 &&
            data.NearestPosition(.4) == 3 && data.NearestPosition(.6) == 4, "Nearest time in a long pause");
        check(data.NearestPosition(1.5 / 151) == 1 && data.NearestPosition(1.501 / 151) == 2,
            "Nearest frame tie goes to the earlier sample");
        check(data.GapThreshold == TimeSpan.FromSeconds(1.8) &&
            data.Trace(ReplayMetric.Load).Points.Select(p => p.Connect).SequenceEqual([false, true, false, false, true]),
            "Missing sample and long interval both break the load curve");
        check(data.Trace(ReplayMetric.Temperature).Points.Select(p => p.Connect)
            .SequenceEqual([false, true, true, true, false]), "Independent series gaps");
        data.History.SetWindow(300);
        data.Seek(data.Count - 1);
        check(data.History.Series("CpuPercent", data.GapThreshold).Where(p => p.Value.HasValue).Select(p => p.Connect)
            .SequenceEqual(data.Trace(ReplayMetric.Load).Points.Select(p => p.Connect)),
            "Window and timeline break at the same missing readings and pauses");
        var uneven = MetricHistory.Replay.Parse(string.Join("\n", history.CsvHeader,
            Row(0, 1, 70), Row(1, 2, 71), Row(2, 3, 72), Row(3, 4, 73),
            Row(150, 5, 74), Row(150, 6, 75), Row(154, 7, 76), Row(158, 8, 77)));
        uneven.History.SetWindow(10);
        uneven.Seek(6);
        check(uneven.GapThreshold == TimeSpan.FromSeconds(1.8) &&
            uneven.History.Series("CpuTempC", uneven.GapThreshold).Select(p => p.Connect).SequenceEqual([false, true, false]) &&
            !uneven.Trace(ReplayMetric.Temperature).Points[6].Connect,
            "A short window with a duplicate timestamp and a four-second pause keeps the whole-file cadence");
        check(uneven.History.Series("CpuTempC", TimeSpan.FromSeconds(4))[^1].Connect,
            "An interval exactly at the threshold remains connected");
        var originalTrace = data.Trace(ReplayMetric.Load);
        data.Seek(1);
        check(data.CoreCount == 2 && data.CoreId(0) == (2, 10) && data.CoreId(1) == (0, 10) &&
            data.CoreLoad(0) == 99 && data.CoreLoad(1) is null, "Preserve file-specific topology and gaps");
        check(data.TimeAt(data.Position) == data.History.LatestTime &&
            data.ValueAt(data.Position, ReplayMetric.PackagePower) == 21 &&
            data.ValueAt(data.Position, ReplayMetric.EffectiveClock) == 451, "Selected frame aligns power and clock");
        data.Seek(2);
        check(data.ValueAt(data.Position, ReplayMetric.Load) is null && data.CoreLoad(0) == 0 &&
            ReferenceEquals(originalTrace, data.Trace(ReplayMetric.Load)), "No stale readings or trace rebuild on seek");

        var single = MetricHistory.Replay.Parse(history.CsvHeader + "\n" + Row(0, null, null));
        check(single.FractionAt(0) == .5 && single.NearestPosition(.99) == 0 && single.LoadPeakPosition is null &&
            single.TemperaturePeakPosition is null && single.Trace(ReplayMetric.Temperature).Points.Count == 0,
            "Single frame and no usable load or temperature");
        var duplicate = MetricHistory.Replay.Parse(string.Join("\n", history.CsvHeader,
            Row(0, 0, -5), Row(0, 1, -2), Row(0, 1, -2)));
        check(duplicate.LoadPeakPosition == 1 && duplicate.TemperaturePeakPosition == 1 &&
            duplicate.FractionAt(2) == .5 && duplicate.NearestPosition(1) == 0, "Coincident peaks and timestamps");
        duplicate.Seek(2);
        check(duplicate.Position == 2 && duplicate.CoreLoad(0) == 0, "Duplicate times retain independent frame IDs");

        // More records than the chart budget, with a one-frame hole and a spike
        // in the same bucket. The original samples must remain accessible.
        var schema = new MetricHistory([], true);
        string suffix = new(',', schema.CsvHeader.Count(c => c == ',') - 1);
        var large = new StringBuilder().AppendLine(schema.CsvHeader);
        for (int i = 0; i < 12_000; i++)
        {
            var value = i switch { 1 => "0", 2 => "", 3 => "99", _ => "25" };
            large.Append(origin.AddSeconds(i).ToString("O")).Append(',').Append(value).AppendLine(suffix);
        }
        var dense = MetricHistory.Replay.Parse(large.ToString());
        var points = dense.Trace(ReplayMetric.Load).Points;
        check(dense.CoreCount == 0 && dense.LoadPeakPosition == 3 && points.Count <= 4096 &&
            points[0].Position == 0 && points[^1].Position == dense.Count - 1, "Bounded trace retains endpoints");
        check(points[1] is { Position: 1, Value: 0 } && points[2] is { Position: 3, Value: 99, Connect: false },
            "Decimation preserves extrema and cannot bridge a gap");
        check(dense.NearestPosition(dense.FractionAt(9973)) == 9973 &&
            dense.ValueAt(9973, ReplayMetric.Load) == 25, "Seek uses native rows, not reduced points");
    }
}
