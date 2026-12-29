using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class WorkloadReportTests
{
    public static async Task Run(Action<bool, string> check)
    {
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException) { check(true, reason); return; }
            throw new InvalidOperationException("Accepted invalid input: " + reason);
        }

        string directory = Directory.CreateTempSubdirectory("TayaGioc-report-").FullName;
        try
        {
            string Local(string file) => Path.Combine(directory, file);
            var configuration = SnapshotCodec.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "demo.json")))
                with { ActivePowerPlan = "平衡", Board = "private-board", Warnings = ["private-warning"] };
            string snapshot = Local("snapshot.json");
            File.WriteAllText(snapshot, SnapshotCodec.Serialize(configuration), Encoding.UTF8);
            string digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(snapshot)));
            var opened = SnapshotCodec.Open(snapshot);
            check(digest == opened.Sha256 && opened.Configuration.Board == configuration.Board,
                "Snapshot digest uses the selected file, including BOM");

            var start = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.FromHours(8));
            var history = new MetricHistory(configuration.Cores, true);
            foreach (int second in new[] { 0, 1, 2, 3, 4, 5, 6 })
                history.Add(new(start.AddSeconds(second), 10, 20, 50, second == 4 ? null : 30, 1500, null, null,
                    null, null, new double?[configuration.Cores.Count]));
            var replay = MetricHistory.Replay.Parse(history.ToCsv());
            string Result(int first, int last)
            {
                string path = Local($"private-{first}.json");
                var obj = JsonNode.Parse(WorkloadResult.Template(replay.CsvSha256,
                    start.AddSeconds(first), start.AddSeconds(last)))!.AsObject();
                obj["platform"] = "设备甲";
                obj["workload"] = "测试";
                obj["version"] = "v1";
                obj["scenario"] = "固定场景";
                obj["completed"] = 6;
                obj["unit"] = "项";
                File.WriteAllText(path, obj.ToJsonString());
                return path;
            }

            string a = Result(0, 1), b = Result(1, 3), c = Result(3, 6);
            var first = WorkloadReport.Import(WorkloadSeries.Empty, replay, snapshot, [a]);
            var all = WorkloadReport.Import(first, replay, snapshot, [c, b]);
            check(first.Runs.Count == 1 && all.Duration.Median == 2 && all.Throughput.Median == 3 &&
                all.JoulesPerUnit == new RepeatMetric(2, 7.5, 5, 10, 2.5), "Append a second batch, omit only incomplete energy");
            check(all.Runs.All(run => run.SnapshotSha256 == digest) && all.Runs[2].CoveredSeconds == 1 &&
                all.Runs[2].EnergyJoules == 30 && all.Runs[2].JoulesPerUnit == null,
                "Each row carries the original snapshot digest and telemetry coverage");

            string broken = Local("broken.json");
            File.WriteAllText(broken, "{}");
            Reject(() => WorkloadReport.Import(first, replay, snapshot, [b, broken]), "A malformed row rejects the batch");
            Reject(() => WorkloadReport.Import(first, replay, snapshot, [c, a]), "A duplicate rejects the batch");
            Reject(() => WorkloadReport.Import(first, replay, snapshot, []), "Reject an empty explicit selection");
            Reject(() => WorkloadReport.Import(first, replay, "missing", Enumerable.Repeat(a, 64).ToArray()),
                "Check available places before accessing a file");
            check(first.Runs.Count == 1, "No partial replacement on failure");
            var canceled = new CancellationToken(true);
            try
            {
                WorkloadReport.Import(first, replay, "missing", ["missing"], canceled);
                throw new InvalidOperationException("The batch ignored cancellation.");
            }
            catch (OperationCanceledException ex) { check(ex.CancellationToken == canceled, "Cancel before opening snapshot"); }

            File.WriteAllText(snapshot, SnapshotCodec.Serialize(configuration with { Bios = "Other" }));
            var rebound = all.Runs[0].WithConfigurationFile(snapshot);
            check(rebound.SnapshotSha256 != digest && rebound.DifferenceFrom(all.Runs[0]) != null &&
                rebound.WithConfiguration(configuration).SnapshotSha256 == null, "A new association cannot retain the old digest");
            Reject(() => WorkloadReport.Import(first, replay, snapshot, [b]), "Configuration changed after first batch");
            File.WriteAllBytes(snapshot, new byte[2 * 1024 * 1024 + 1]);
            Reject(() => SnapshotCodec.Open(snapshot), "File bound covers workload and configuration import");

            string target = Local("series.json");
            await WorkloadReport.ExportAsync(all, target);
            string json = File.ReadAllText(target);
            var report = JsonNode.Parse(json)!.AsObject();
            var rows = report["runs"]!.AsArray();
            check(report["reportType"]!.GetValue<string>() == "TayaGioc.WorkloadSeries" &&
                report["schemaVersion"]!.GetValue<int>() == 1 && report["conditions"]!["unit"]!.GetValue<string>() == "项" &&
                report["statistics"]!["durationSeconds"]!["medianAbsoluteDeviation"]!.GetValue<double>() == 1 &&
                report["statistics"]!["joulesPerUnit"]!["count"]!.GetValue<int>() == 2, "Summary has stable units and per-metric counts");
            check(rows.Count == 3 && rows[0]!["csvSha256"]!.GetValue<string>() == replay.CsvSha256 &&
                rows[2]!["snapshotSha256"]!.GetValue<string>() == digest &&
                rows[2]!["start"]!.GetValue<DateTimeOffset>().EqualsExact(start.AddSeconds(3)) &&
                rows[2]!.AsObject().ContainsKey("joulesPerUnit") && rows[2]!["joulesPerUnit"] == null,
                "Export preserves absolute order, nulls and original file identities after files change");
            check(rows[2]!["powerSampleTimes"]!.GetValue<int>() == 3 && !rows[2]!["sparsePower"]!.GetValue<bool>(),
                "Report power sample counts separately from coverage");
            check(!json.Contains("private-") && !json.Contains("TayaGioc-report-") && !json.Contains("snapshot.json"),
                "No local paths, file names, inventory or warning text in summary");
            Reject(() => WorkloadResult.Parse(json), "An output summary is not an input result");
            try { await WorkloadReport.ExportAsync(first, target); throw new InvalidOperationException("Overwrote a report."); }
            catch (IOException) { check(File.ReadAllText(target) == json, "New output cannot replace an existing report"); }
            try { await WorkloadReport.ExportAsync(WorkloadSeries.Empty, Local("empty.json")); }
            catch (InvalidOperationException) { }
            check(!File.Exists(Local("empty.json")), "An empty group has no export");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
