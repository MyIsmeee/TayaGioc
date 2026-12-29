using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace TayaGioc.Core;

public static class WorkloadReport
{
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.CjkUnifiedIdeographs),
        WriteIndented = true
    };

    // All files are supplied by the user. A result cannot direct us to read another path.
    public static WorkloadSeries Import(WorkloadSeries current, MetricHistory.Replay replay, string snapshotPath,
        IReadOnlyList<string> results, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (results.Count == 0 || results.Count > WorkloadSeries.MaxRuns - current.Runs.Count)
            throw new InvalidDataException($"请选择负载结果，每组最多 {WorkloadSeries.MaxRuns} 次测量。");
        var (snapshot, digest) = SnapshotCodec.Open(snapshotPath, token);

        IEnumerable<WorkloadRun> Load()
        {
            foreach (string path in results)
            {
                WorkloadRun run;
                try
                {
                    var result = WorkloadResult.Open(path, token);
                    run = WorkloadRun.Match(replay, result, token).WithConfiguration(snapshot, digest);
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException($"{Path.GetFileName(path)} · {ex.Message}", ex);
                }
                yield return run;
            }
        }

        return current.Append(Load(), token);
    }

    public static string Serialize(WorkloadSeries series)
    {
        if (series.Runs.Count == 0) throw new InvalidOperationException("请先加入测量。");
        var first = series.Runs[0].Result;
        // The report deliberately omits file paths, hardware inventory and snapshot warnings.
        return JsonSerializer.Serialize(new
        {
            reportType = "TayaGioc.WorkloadSeries",
            schemaVersion = 1,
            conditions = new { first.Platform, first.Workload, first.Version, first.Scenario, first.Completed, first.Unit },
            statistics = new { durationSeconds = series.Duration, series.Throughput, series.JoulesPerUnit },
            runs = series.Runs.Select(run => new
            {
                run.Result.Start, run.Result.End, run.Result.CsvSha256, run.SnapshotSha256,
                run.Seconds, run.Throughput, run.CoveredSeconds, run.PowerSampleTimes, run.SparsePower,
                run.EnergyJoules, run.JoulesPerUnit
            })
        }, Format);
    }

    public static Task ExportAsync(WorkloadSeries series, string path) =>
        MetricLog.ExportTextAsync(path, () => Serialize(series));
}
