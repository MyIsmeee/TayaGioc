using TayaGioc.Core;

internal static class WorkbenchTests
{
    public static async Task Run(Action<bool, string> check)
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var history = new MetricHistory([new CoreRow(1, 8, [2], 0)], extended: true);
        MetricFrame Frame(int second) => new(start.AddSeconds(second), second % 100, 50, 57.2, 21.123, 123,
            37, 46.5, 0, 3, [43])
        {
            GraphicsMHz = 910, VramUsedMiB = 4100.5, ReceiveKiBps = second % 2 == 0 ? 0 : null,
            Sensors = [new(1, 4400, 400, 4)]
        };
        void Reject(string csv)
        {
            try { MetricHistory.Replay.Parse(csv); }
            catch (InvalidDataException) { check(true, "Rejected malformed CSV"); return; }
            throw new InvalidOperationException("Malformed CSV accepted.");
        }

        foreach (int n in new[] { 9, 901 })
        {
            try { history.SetWindow(n); throw new InvalidOperationException("Window bounds"); }
            catch (ArgumentOutOfRangeException) { check(history.WindowSeconds == 60, "Retain original duration"); }
        }
        history.SetWindow(300);
        for (int i = 0; i <= 350; i++) history.Add(Frame(i));
        check(history.Count == 300 && history.Series("CpuPercent")[0].Time == start.AddSeconds(51), "Five minute rolling window");
        var csv = history.CaptureCsv();
        history.SetWindow(10);
        check(history.Count == 10 && history.Statistics().Single(m => m.Key == "ReceiveKiBps").Samples == 5,
            "Resize immediately removes expired rows");
        check(history.Series("ReceiveKiBps").Select(p => p.Value).SequenceEqual([null, 0, null, 0, null, 0, null, 0, null, 0]),
            "Series keeps null gaps and valid zeroes");
        var stat = history.Statistics().Single(m => m.Key == "Sensor1PowerW");
        check(stat.Info.Group == MetricGroup.Core && stat.Matches("Lhm") && stat.Matches("SENSOR1") && stat.Matches("功耗") &&
            stat.Matches("W") && !stat.Matches("GPU"), "Source, key, label and unit search");
        check(history.Statistics().Single(m => m.Key == "TachometerRpm").Info.Source == "NVAPI", "Tachometer provenance");
        check(history.Statistics().Single(m => m.Key == "Fan0Rpm").Info.Source == "NVML", "Target speed provenance");

        string full = csv();
        var replay = MetricHistory.Replay.Parse("\uFEFF" + full);
        check(replay.Count == 300 && replay.Position == 299 && replay.History.Count == 60 &&
            replay.End == start.AddSeconds(350), "Independent CSV snapshot and replay bounds");
        replay.History.SetWindow(300);
        replay.Seek(299);
        check(replay.History.ToCsv() == full, "Lossless re-export with original sparse topology and precision");
        replay.Seek(0);
        check(replay.History.Count == 1 && replay.History.Statistics()[0].Current == 51, "Seeking excludes future rows");
        replay.Seek(1);
        check(replay.History.Statistics()[0].Average == 51.5, "Seeking reconstructs historical mean");
        try { replay.Seek(300); throw new InvalidOperationException("Out of range replay position"); }
        catch (ArgumentOutOfRangeException) { check(replay.Position == 1, "Atomic cursor update"); }

        string[] lines = full.Split("\r\n");
        int previousWidth = Array.IndexOf(lines[0].Split(','), "BusMHz");
        string previous = string.Join("\r\n", lines.Take(3).Select(line => string.Join(',', line.Split(',').Take(previousWidth)))) + "\r\n";
        var old = MetricHistory.Replay.Parse(previous.Replace("\r\n", "\n"));
        check(old.History.ToCsv() == previous, "v0.2.0 import preserves its own schema");
        Reject("");
        Reject(lines[0]);
        Reject(previous.Replace("G1_Core8", "G1_Core999"));
        Reject(previous.Replace("VramUsedMiB", "CpuPercent"));
        Reject(previous.Replace("GpuPercent", "Unknown"));
        Reject(lines[0] + "\n" + lines[2] + "\n" + lines[1]);
        Reject(lines[0] + "\n" + lines[1] + ",");
        Reject(previous.Replace("2026-01", "2026-14"));
        foreach (string bad in new[] { "NaN", "1e777", "Infinity", "101", "-1", "=2+2", "1\0" })
            Reject(previous.Replace(",51,", "," + bad + ","));

        var baseline = new NetworkCounter(100, 200, 1000);
        var network = new NetworkCounter(2148, 1224, 3000);
        check(network.RateSince(baseline) == (1d, .5d), "Network delta with 2s elapsed in KiB/s");
        check(network.RateSince(null) == (null, null) && baseline.RateSince(network) == (null, null),
            "No baseline or monotonic time reversal");
        check((network with { TimestampMs = 14000 }).RateSince(baseline) == (null, null)
            && (network with { Received = 0 }).RateSince(baseline) == (null, null), "Suspended sampler or counter reset");

        var path = Path.Combine(Path.GetTempPath(), $"TayaGioc-test-{Guid.NewGuid():N}.csv");
        var exportPath = path + ".export.csv";
        try
        {
            history.Reset();
            var empty = new MetricLog(path, history);
            empty.AppendLatest();
            await empty.FinishAsync();
            check(empty.Frames == 0 && !File.Exists(path), "Stopping without a first frame creates no header-only file");
            try { MetricLog.CaptureExport(history); throw new InvalidDataException("Captured an empty window."); }
            catch (InvalidOperationException) { check(true, "Cannot export an empty window"); }

            var log = new MetricLog(path, history);
            for (int i = 0; i < 16; i++) { history.Add(Frame(i)); log.AppendLatest(); }
            var snapshot = MetricLog.CaptureExport(history);
            string expected = history.ToCsv();
            history.Reset();
            log.AppendLatest();
            await Task.WhenAll(log.FinishAsync(), snapshot(exportPath));
            await log.FinishAsync();
            var disk = MetricHistory.Replay.Open(path);
            check(disk.Count == 16 && log.Frames == 16 && disk.Start == start, "Disk log survives rollover, reset and repeated close");
            var exported = MetricHistory.Replay.Open(exportPath);
            check(exported.Count == 10 && exported.History.ToCsv() == expected, "Export freezes the selected window before reset");
            try { await snapshot(path); throw new InvalidOperationException("Export replaced an existing file"); }
            catch (IOException) { check(MetricHistory.Replay.Open(path).Count == 16, "Export cannot overwrite a concurrent recording"); }
            history.Add(Frame(30));
            var collision = new MetricLog(path, history);
            collision.AppendLatest();
            try { await collision.FinishAsync(); throw new InvalidOperationException("Overwrote an existing file"); }
            catch (IOException) { check(MetricHistory.Replay.Open(path).Count == 16, "File collision keeps prior log intact"); }

            File.Delete(exportPath);
            var rollback = new MetricLog(exportPath, history);
            rollback.AppendLatest();
            history.Add(Frame(29));
            rollback.AppendLatest();
            try { await rollback.FinishAsync(); throw new InvalidOperationException("Time reversal accepted."); }
            catch (InvalidDataException)
            {
                var prior = MetricHistory.Replay.Open(exportPath);
                check(prior.Count == 1 && prior.Start == start.AddSeconds(30), "Time reversal drains only prior valid rows");
            }
        }
        finally { File.Delete(path); File.Delete(exportPath); }
    }
}
