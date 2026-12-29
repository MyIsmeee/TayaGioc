using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    internal async Task<object?> VerifyWorkloadsAsync(string? folder, Snapshot machine, Action<string, bool, bool> draw)
    {
        if (!_verifying || _replay is not { } replay) throw new InvalidOperationException();
        if (folder == null || _verificationLog == null || replay.Start >= replay.End) return null;
        var prior = (replay.Position, replay.History.ToCsv(), _selection, _baseline);
        await SwitchReplayView(ReplayView.Workload);
        draw("workload-empty", true, false);

        // All work amounts are synthetic. Only the CSV data and the snapshot are observed.
        async Task<string> Example(string name, MetricHistory.Replay source, DateTimeOffset from, DateTimeOffset to)
        {
            var path = Path.Combine(folder, $"workload-{name}.json");
            var template = WorkloadResult.Template(source.CsvSha256, from, to);
            var json = JsonNode.Parse(template)!.AsObject();
            json["platform"] = "模拟平台 A";
            json["workload"] = "模拟渲染";
            json["version"] = "1.0";
            json["scenario"] = "固定场景 · 合成用例";
            json["completed"] = 120;
            json["unit"] = "帧";
            await File.WriteAllTextAsync(path, json.ToJsonString());
            return path;
        }

        var span = replay.End - replay.Start;
        var middle = replay.Start + span / 2;
        var b = await Example("b", replay, middle, replay.End - span / 10);
        var log = await Task.Run(() => MetricHistory.Replay.Open(_verificationLog));
        var a = await Example("a", log, replay.Start, middle);
        await LoadWorkloadAsync(b);
        if (_workloadB is not { } first || first.Result.Start != middle || first.Result.Completed != 120)
            throw new InvalidDataException("Workload B did not bind to the replay.");
        PinWorkload();
        if (_workloadA != first || _workloadDifference == null)
            throw new InvalidDataException("Missing configuration was treated as a match.");
        ClearWorkloadA();
        if (_workloadA != null || _workloadB != first) throw new InvalidDataException("Clearing A changed B.");
        await LoadWorkloadAsync(a, _verificationLog);
        if (_workloadA?.Result.End != middle || _workloadB != first)
            throw new InvalidDataException("Importing an independent workload changed B.");

        var snapshot = Path.Combine(folder, $"snapshot-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(snapshot, SnapshotCodec.Serialize(machine), Encoding.UTF8);
            await LinkSnapshotAsync(false, snapshot);
            await File.WriteAllTextAsync(snapshot, SnapshotCodec.Serialize(machine with { Bios = "模拟其他固件" }));
            await LinkSnapshotAsync(true, snapshot);
            if (_workloadDifference == null || _workloadA?.Configuration == null || _workloadB?.Configuration == null)
                throw new InvalidDataException("Configuration mismatch did not block comparison.");
            draw("workload-mismatch", false, false);
            await File.WriteAllTextAsync(snapshot, SnapshotCodec.Serialize(machine), Encoding.UTF8);
            await LinkSnapshotAsync(true, snapshot);
            if (_workloadA != null && _workloadB != null && _workloadDifference == null)
            {
                string[] batch = new string[4];
                int[] boundaries = [0, 26, 50, 77, 100];
                DateTimeOffset At(int percent) => replay.Start + span * percent / 100;
                for (int i = 0; i < batch.Length; i++)
                    batch[i] = await Example($"repeat-{i + 1}", replay, At(boundaries[i]), At(boundaries[i + 1]));
                await VerifySeriesAsync(folder, snapshot, a, batch, draw);
                await SwitchReplayView(ReplayView.Workload);
            }
        }
        finally { File.Delete(snapshot); }
        if (_workloadA?.Configuration?.Bios != machine.Bios || _workloadError.Length != 0 ||
            _workloadB?.Configuration == null || _workloadDifference != _workloadB.DifferenceFrom(_workloadA))
            throw new InvalidDataException("The matched snapshot was not applied.");
        draw("workload", false, false);
        draw("workload-sources", false, true);
        PreviewAppearance("dark", false);
        draw("compact-workload", true, false);
        draw("compact-workload-sources", true, true);
        var saved = (_workloadA, _workloadB, _workloadDifference);
        await LoadWorkloadAsync(a); // The continuous log includes a BOM, metrics.csv does not.
        if (saved != (_workloadA, _workloadB, _workloadDifference) || _workloadError.Length == 0)
            throw new InvalidDataException("A mismatched CSV replaced a valid workload.");
        await LinkSnapshotAsync(true, b);
        if (saved != (_workloadA, _workloadB, _workloadDifference) || _workloadError.Length == 0)
            throw new InvalidDataException("An invalid snapshot replaced a valid configuration.");
        await LoadWorkloadAsync(b);
        if (_workloadB == null || _workloadB.Configuration != null || _workloadDifference == null ||
            _workloadA != saved._workloadA || _workloadError.Length != 0 ||
            prior != (replay.Position, replay.History.ToCsv(), _selection, _baseline))
            throw new InvalidDataException("Reimport reused a stale configuration or changed the baseline.");
        PreviewAppearance("light", false);
        static object Summary(WorkloadRun run) => new
        {
            run.Seconds, run.Throughput, run.CoveredSeconds, run.EnergyJoules, run.JoulesPerUnit
        };
        return new { SyntheticWork = true, A = Summary(saved._workloadA), B = Summary(saved._workloadB),
            Difference = saved._workloadDifference };
    }

    private async Task VerifySeriesAsync(string folder, string snapshot, string a, string[] batch,
        Action<string, bool, bool> draw)
    {
        if (!_verifying || _verificationLog == null) throw new InvalidOperationException();
        var singles = (_workloadA, _workloadB, _workloadDifference);
        await SwitchReplayView(ReplayView.Series);
        draw("series-empty", true, false);
        await AddWorkloadToSeriesAsync(false);
        await AddWorkloadToSeriesAsync(true);
        if (_series.Runs.Count != 2 || _series.Runs[0] != _workloadA || _series.Runs[1] != _workloadB)
            throw new InvalidDataException("Adding the two linked runs lost their order.");
        RemoveSeriesRun(0);
        await ImportSeriesAsync(_verificationLog, snapshot, [a]);
        if (_series.Runs.Count != 2 || _seriesError.Length != 0 ||
            _series.Runs[0].SnapshotSha256 != _workloadA?.SnapshotSha256)
            throw new InvalidDataException("Importing a second recording lost its configuration.");
        ClearSeries();
        await ImportSeriesAsync(null, snapshot, [batch[2], batch[0], batch[1]]);
        var saved = _series;
        await ImportSeriesAsync(null, snapshot, [batch[3], batch[1]]);
        if (_seriesError.Length == 0 || _series != saved || _series.Runs.Count != 3)
            throw new InvalidDataException("A duplicate partially changed the group.");
        draw("series-overlap", false, false);
        await ImportSeriesAsync(null, snapshot, [batch[3]]);
        await SwitchReplayView(ReplayView.Timeline);
        await SwitchReplayView(ReplayView.Series);
        if (_series.Runs.Count != 4 || _series.Duration.MedianAbsoluteDeviation is not > 0 ||
            _series.Runs.Any(r => r.SnapshotSha256 == null) || _seriesError.Length != 0 ||
            singles != (_workloadA, _workloadB, _workloadDifference))
            throw new InvalidDataException("Series statistics or linked sources changed unexpectedly.");
        draw("series", false, false);
        PreviewAppearance("dark", false);
        draw("compact-series", true, false);
        draw("compact-series-details", true, true);
        PreviewAppearance("light", false);
        await File.WriteAllTextAsync(Path.Combine(folder, "series.json"), WorkloadReport.Serialize(_series));
    }
}
