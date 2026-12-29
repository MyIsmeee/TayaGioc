using System.Security.Cryptography;
using System.Text;
using TayaGioc.Core;

internal static class WorkloadRunTests
{
    public static void Run(Action<bool, string> check)
    {
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException) { check(true, reason); return; }
            throw new InvalidOperationException("Accepted invalid run: " + reason);
        }

        var configuration = SnapshotCodec.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "demo.json")))
            with { ActivePowerPlan = "平衡" };
        var start = new DateTimeOffset(2026, 1, 1, 23, 59, 59, 750, TimeSpan.FromHours(8));
        var beforeGap = start.AddMilliseconds(3800);
        var afterGap = beforeGap.AddMilliseconds(1800).AddTicks(1);
        string Recording(IReadOnlyList<CoreRow> cores)
        {
            var history = new MetricHistory(cores, true);
            void Add(DateTimeOffset time, double? watts) =>
                history.Add(new(time, null, null, null, watts, null, null, null, null, null, new double?[cores.Count]));
            Add(start, 10);
            Add(start.AddSeconds(1), 30);
            Add(start.AddSeconds(1).ToUniversalTime(), 90);
            Add(start.AddSeconds(2), 50);
            Add(beforeGap, 50);
            Add(afterGap, 0);
            Add(afterGap.AddSeconds(1), 0);
            Add(afterGap.AddSeconds(2), null);
            Add(afterGap.AddSeconds(3), 10);
            return history.ToCsv();
        }

        string csv = Recording(configuration.Cores);
        var replay = MetricHistory.Replay.Parse(csv);
        var report = new WorkloadResult(replay.CsvSha256, "平台 A", "渲染", "1.0", "场景 A", "帧", 4, start, replay.End);
        WorkloadRun Range(DateTimeOffset from, DateTimeOffset to) =>
            WorkloadRun.Match(replay, report with { Start = from, End = to });
        replay.Seek(1);
        string window = replay.History.ToCsv();
        var inside = Range(start.AddMilliseconds(250).ToUniversalTime(), start.AddMilliseconds(750));
        check(inside.PowerSampleTimes == 0 && inside.SparsePower && inside.JoulesPerUnit.HasValue,
            "A fully interpolated run can have zero measured instants inside it");
        check(inside.Seconds == .5 && inside.CoveredSeconds == .5 && inside.EnergyJoules == 10 &&
            inside.JoulesPerUnit == 2.5 && inside.Throughput == 8, "Interpolate both endpoints within one sample interval");
        var split = Range(start.AddMilliseconds(500), start.AddMilliseconds(1500));
        check(split.PowerSampleTimes == 1 && split.SparsePower &&
            Range(start, start.AddSeconds(1)).PowerSampleTimes == 2,
            "Count an instant shared by different offsets only once, including the boundaries");
        check(split.EnergyJoules == 52.5 && split.CoveredSeconds == 1 &&
            Range(start, start.AddSeconds(1)).EnergyJoules == 20 &&
            Range(start.AddSeconds(1), start.AddSeconds(2)).EnergyJoules == 70,
            "Coincident instants retain independent left and right readings without adding time");
        var complete = Range(start, beforeGap);
        check(!complete.SparsePower && complete.PowerSampleTimes == 4, "Only distinct valid power times count");
        check(complete.CoveredSeconds == 3.8 && complete.EnergyJoules == 180 && complete.JoulesPerUnit == 45,
            "A complete run includes the interval exactly at the cadence threshold");
        var partial = Range(start, beforeGap.AddTicks(1));
        check(partial.CoveredSeconds == 3.8 && partial.EnergyJoules == 180 && partial.JoulesPerUnit is null,
            "One tick of missing coverage prevents normalization");
        var gap = Range(beforeGap.AddMilliseconds(1), afterGap.AddMilliseconds(-1));
        check(gap.CoveredSeconds == 0 && gap.EnergyJoules is null && gap.JoulesPerUnit is null,
            "Clipping cannot repair a gap exceeding the threshold by one tick");
        var zero = Range(afterGap, afterGap.AddTicks(1));
        check(zero.Seconds == 1e-7 && zero.EnergyJoules == 0 && zero.JoulesPerUnit == 0,
            "A one-tick interval of valid zero power remains covered");
        var missing = Range(afterGap.AddSeconds(1), replay.End);
        check(missing.PowerSampleTimes == 2 && !missing.SparsePower, "A missing interior value is not a power sample");
        check(missing.EnergyJoules is null && missing.CoveredSeconds == 0 && missing.Throughput == 2,
            "An absent reading breaks both adjacent intervals without hiding throughput");
        var full = WorkloadRun.Match(replay, report);
        check(full.EnergyJoules == replay.Measure(0, replay.Count - 1).EnergyJoules &&
            full.CoveredSeconds == 4.8 && full.JoulesPerUnit is null && replay.Position == 1 && replay.History.ToCsv() == window,
            "Run and baseline share native integration rules and leave the replay untouched");
        Reject(() => Range(start.AddTicks(-1), replay.End), "Run starts before the first frame");
        Reject(() => Range(start, replay.End.AddTicks(1)), "Run ends after the last frame");
        Reject(() => Range(start, start.ToUniversalTime()), "Equal instants with different offsets");
        Reject(() => Range(replay.End, start), "Reversed run");
        Reject(() => WorkloadRun.Match(replay, report with { Completed = 0 }), "Zero work");
        var canceled = new CancellationToken(canceled: true);
        try { WorkloadRun.Match(replay, report, canceled); throw new InvalidOperationException("Cancellation ignored."); }
        catch (OperationCanceledException ex) { check(ex.CancellationToken == canceled, "Match honors cancellation"); }

        var bytes = Encoding.UTF8.GetBytes("\uFEFF" + csv);
        string path = Path.Combine(Path.GetTempPath(), $"TayaGioc-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllBytes(path, bytes);
            var other = MetricHistory.Replay.Open(path);
            check(other.CsvSha256 == Convert.ToHexString(SHA256.HashData(bytes)) &&
                other.CsvSha256 == MetricHistory.Replay.Parse("\uFEFF" + csv).CsvSha256,
                "The original file bytes, including its UTF-8 BOM, identify the recording");
            Reject(() => WorkloadRun.Match(other, report), "Different BOM");
            Reject(() => WorkloadRun.Match(MetricHistory.Replay.Parse(csv.Replace("\r\n", "\n")), report),
                "Different line endings");
            var a = complete.WithConfiguration(configuration);
            var b = WorkloadRun.Match(other, report with { CsvSha256 = other.CsvSha256, End = start.AddSeconds(1) })
                .WithConfiguration(configuration with
                {
                    CapturedOn = "2026-01-02", Warnings = ["示例"], Cores = configuration.Cores.Reverse().ToArray(),
                    Dimms = configuration.Dimms.Reverse().ToArray()
                });
            check(a.Configuration?.ActivePowerPlan == "平衡" && complete.Configuration is null &&
                a.EnergyJoules == complete.EnergyJoules && a.Result == complete.Result && b.DifferenceFrom(a) is null,
                "Binding preserves the original and accepts equivalent configuration across recordings and durations");
            File.WriteAllBytes(path, [.. bytes, 0xFF]);
            Reject(() => MetricHistory.Replay.Open(path), "Malformed UTF-8 in the source CSV");
        }
        finally { File.Delete(path); }

        var baseline = full.WithConfiguration(configuration);
        check(full.DifferenceFrom(baseline) != null && baseline.DifferenceFrom(full) != null &&
            full.DifferenceFrom(full) != null, "Both runs need configuration evidence");
        foreach (var (field, changed) in new[]
        {
            ("platform", report with { Platform = "平台 B" }), ("workload", report with { Workload = "编码" }),
            ("version", report with { Version = "1.1" }), ("scenario", report with { Scenario = "场景 B" }),
            ("unit", report with { Unit = "张" }), ("amount", report with { Completed = 4.000000001m })
        })
            check(WorkloadRun.Match(replay, changed).WithConfiguration(configuration).DifferenceFrom(baseline) != null,
                $"A different workload declaration blocks comparison: {field}");
        WorkloadRun WithWork(decimal amount) =>
            WorkloadRun.Match(replay, report with { Completed = amount }).WithConfiguration(configuration);
        check(WithWork(999999999999999.999999999m).DifferenceFrom(WithWork(1000000000000000m)) != null,
            "Work comparison retains decimals even if the displayed throughput rounds to the same double");
        var first = configuration.Dimms[0];
        Snapshot ChangeDimm(DimmRow dimm) => configuration with { Dimms = [dimm, configuration.Dimms[1]] };
        var brand = full.WithConfiguration(ChangeDimm(first with { Manufacturer = "Foo Bar", PartNumber = "X" }));
        var model = full.WithConfiguration(ChangeDimm(first with { Manufacturer = "Foo", PartNumber = "Bar X" }));
        check(brand.DifferenceFrom(model) != null, "Compare DIMM fields before formatting them for display");
        foreach (var changed in new[]
        {
            configuration with { Bios = "Demo 2.0" }, configuration with { ActivePowerPlan = "节能" },
            ChangeDimm(first with { ConfiguredSpeed = 4800 })
        })
            check(full.WithConfiguration(changed).DifferenceFrom(baseline) != null,
                "An identical platform label cannot mask a changed configuration");
        var cores = configuration.Cores.ToArray();
        cores[0] = cores[0] with { Group = 1 };
        Reject(() => full.WithConfiguration(configuration with { Cores = cores }), "Mismatched processor group");
        cores[0] = configuration.Cores[0] with { WindowsCore = 1 };
        Reject(() => full.WithConfiguration(configuration with { Cores = cores }), "Mismatched Windows core index");
        foreach (var incomplete in new[]
        {
            configuration with { CpuName = "" }, configuration with { Board = "" }, configuration with { Bios = "" },
            configuration with { Os = "" }, configuration with { ActivePowerPlan = " " }, configuration with { Bios = "\u200B" },
            configuration with { Cores = [] }, configuration with { Dimms = [] },
            ChangeDimm(first with { CapacityBytes = 0 }), ChangeDimm(first with { ConfiguredSpeed = null }),
            ChangeDimm(first with { ConfiguredSpeed = 0 })
        })
        {
            var run = full.WithConfiguration(incomplete);
            check(run.DifferenceFrom(run) != null, "Matching incomplete snapshots cannot authorize a comparison");
        }
        var noCores = MetricHistory.Replay.Parse(Recording([]));
        var unverified = WorkloadRun.Match(noCores, report with { CsvSha256 = noCores.CsvSha256 })
            .WithConfiguration(configuration);
        check(unverified.DifferenceFrom(unverified) != null, "CSV without core identifiers cannot confirm topology");
    }
}
