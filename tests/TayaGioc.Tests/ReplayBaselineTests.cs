using System.Text;
using TayaGioc.Core;

internal static class ReplayBaselineTests
{
    public static void Run(Action<bool, string> check)
    {
        var origin = new DateTimeOffset(2026, 1, 1, 23, 59, 59, TimeSpan.FromHours(8));
        var history = new MetricHistory([], true);
        string Row(int ms, double? watts, double? load = null, double? temp = null, double? clock = null)
        {
            var time = origin.AddMilliseconds(ms);
            if (ms >= 2500) time = time.ToOffset(TimeSpan.FromHours(7));
            history.Add(new(time, load, null, temp, watts, clock, null, null, null, null, []));
            return history.LatestCsvLine!;
        }

        var replay = MetricHistory.Replay.Parse(string.Join("\n", history.CsvHeader,
            Row(0, 0, 0, -4, 800), Row(1000, 20, 20, -2), Row(2500, 60, 40, null, 1200),
            Row(3500, 10), Row(3500, 50), Row(5300, 70), Row(7101, 90),
            Row(102000, 0), Row(103000, 0), Row(104000, null), Row(105000, 40)));
        replay.History.SetWindow(10);
        replay.Seek(8);
        var snapshot = replay.History.ToCsv();
        var first = replay.Measure(0, 2);
        check(first.First == 0 && first.Last == 2 && first.Start.EqualsExact(origin) &&
            first.End.EqualsExact(origin.AddMilliseconds(2500).ToOffset(TimeSpan.FromHours(7))),
            "Inclusive baseline retains the original offsets and frame indices");
        check(first.Load == new BaselineMetric(3, 22, 40, 2.5) &&
            first.PackagePower == new BaselineMetric(3, 28, 60, 2.5) && first.EnergyJoules == 70,
            "Irregular intervals use trapezoidal time weights and include valid zeroes");
        check(first.Temperature == new BaselineMetric(2, -3, -2, 1) &&
            first.EffectiveClock == new BaselineMetric(2, null, 1200, 0),
            "Coverage is independent per metric and never spans missing readings");

        static bool Close(double? value, double expected) => value.HasValue && Math.Abs(value.Value - expected) < 1e-9;
        var boundary = replay.Measure(2, 6);
        check(boundary.PackagePower.Samples == 5 && boundary.PackagePower.Peak == 90 &&
            Close(boundary.PackagePower.CoveredSeconds, 2.8) && Close(boundary.EnergyJoules, 143) &&
            Close(boundary.PackagePower.Average, 143 / 2.8),
            "Use the whole file cadence, keep the exact threshold and drop the next longer interval");
        var duplicate = replay.Measure(3, 4);
        check(duplicate.PackagePower == new BaselineMetric(2, null, 50, 0) && duplicate.EnergyJoules is null,
            "Duplicate timestamps count readings without inventing elapsed time");
        var single = replay.Measure(5, 5);
        check(single.PackagePower == new BaselineMetric(1, null, 70, 0) && single.EnergyJoules is null &&
            single.Load == new BaselineMetric(0, null, null, 0), "Single frame cannot borrow adjacent values");
        var sparse = replay.Measure(5, 10);
        check(sparse.PackagePower == new BaselineMetric(5, 0, 90, 1) && sparse.EnergyJoules == 0,
            "Valid zero energy on a covered interval survives long pauses and missing samples");
        check(replay.Measure(6, 7).EnergyJoules is null && replay.Measure(8, 10).EnergyJoules is null,
            "No energy estimate across a pause or a missing power reading");

        bool Reject(int first, int last)
        {
            try { replay.Measure(first, last); }
            catch (ArgumentOutOfRangeException) { return true; }
            return false;
        }
        check(Reject(-1, 0) && Reject(3, 2) && Reject(0, replay.Count) && Reject(replay.Count, replay.Count),
            "Reject out-of-range or reversed baseline selections");
        var token = new CancellationToken(canceled: true);
        try
        {
            replay.Measure(0, 0, token);
            throw new InvalidOperationException("A canceled baseline completed.");
        }
        catch (OperationCanceledException ex) { check(ex.CancellationToken == token, "Observe cancellation on the first frame"); }
        try
        {
            MetricHistory.Replay.Open("", token);
            throw new InvalidOperationException("A canceled import accessed a file.");
        }
        catch (OperationCanceledException ex) { check(ex.CancellationToken == token, "Canceled import skips file access"); }
        check(replay.Position == 8 && replay.History.ToCsv() == snapshot,
            "Baseline calculations leave the replay cursor and rolling window untouched");

        // Use the original v0.2.0 prefix with more rows than the drawing budget.
        string header = history.CsvHeader.Split(",BusMHz")[0];
        string suffix = new(',', header.Count(c => c == ',') - 4);
        var csv = new StringBuilder().AppendLine(header);
        for (int i = 0; i < 5000; i++)
            csv.Append(origin.AddSeconds(i).ToString("O")).Append(",,,,2").AppendLine(suffix);
        var dense = MetricHistory.Replay.Parse(csv.ToString()).Measure(0, 4999);
        check(dense.PackagePower == new BaselineMetric(5000, 2, 2, 4999) && dense.EnergyJoules == 9998,
            "Baseline uses all native rows even in a long legacy recording");
    }
}
