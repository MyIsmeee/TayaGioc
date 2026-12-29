using System.Text;
using System.Text.Json;
using TayaGioc.Core;

internal static class WorkloadResultTests
{
    public static void Run(Action<bool, string> check)
    {
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException) { check(true, reason); return; }
            throw new InvalidOperationException("Invalid workload accepted: " + reason);
        }

        string hash = new('a', 64);
        string json = $$"""
            {
              "schemaVersion": 1, "csvSha256": "{{hash}}",
              "platform": "平台 A", "workload": "Cafe\u0301", "version": "2.0",
              "scenario": "标准场景", "unit": "帧", "completed": 125.75,
              "start": "2026-01-02T07:59:59.9999999+08:00", "end": "2026-01-02T00:00:00Z"
            }
            """;
        var report = WorkloadResult.Parse(json);
        check(report.CsvSha256 == hash.ToUpperInvariant() && report.Platform == "平台 A" && report.Workload == "Cafe\u0301"
            && report.Version == "2.0" && report.Scenario == "标准场景" && report.Unit == "帧" && report.Completed == 125.75m,
            "Keep external labels verbatim and normalize the CSV hash");
        check(report.Start.Offset == TimeSpan.FromHours(8) && report.End.Offset == TimeSpan.Zero &&
            report.End - report.Start == TimeSpan.FromTicks(1), "Compare absolute instants without truncating ticks");
        string template = WorkloadResult.Template(hash, report.Start, report.End);
        using var doc = JsonDocument.Parse(template);
        var root = doc.RootElement;
        check(root.GetProperty("csvSha256").GetString() == report.CsvSha256 &&
            root.GetProperty("start").GetDateTimeOffset().EqualsExact(report.Start) &&
            root.GetProperty("end").GetDateTimeOffset().EqualsExact(report.End) &&
            root.GetProperty("completed").ValueKind == JsonValueKind.Null &&
            new[] { "platform", "workload", "version", "scenario", "unit" }.All(k => root.GetProperty(k).GetString() == ""),
            "Template pre-fills only file binding, timestamps and format version");
        Reject(() => WorkloadResult.Parse(template), "Unfilled template");
        var filled = WorkloadResult.Parse(template.Replace("\"\"", "\"示例\"").Replace("null", "1"));
        check(filled.Start.EqualsExact(report.Start) && filled.End.EqualsExact(report.End) &&
            filled.CsvSha256 == report.CsvSha256 && filled.Completed == 1, "Filled template is importable");
        Reject(() => WorkloadResult.Template(hash, report.Start, report.Start), "Empty interval");
        Reject(() => WorkloadResult.Template("bad", report.Start, report.End), "Invalid template hash");
        check(WorkloadResult.Parse(json.Replace("125.75", "0.000000001")).Completed == 0.000000001m &&
            WorkloadResult.Parse(json.Replace("125.75", "1000000000000000")).Completed == 1_000_000_000_000_000m &&
            WorkloadResult.Parse(json.Replace("125.75", "999999999999999.999999999")).Completed == 999999999999999.999999999m,
            "Exact decimal limits and adjacent quantities");
        foreach (string bad in new[] { "0", "-1", "1e2", "1.0000000000", "1000000000000000.000000001", "null", "\"5\"" })
            Reject(() => WorkloadResult.Parse(json.Replace("125.75", bad)), "Invalid completed amount " + bad);
        foreach (string bad in new[] { "", " ", " a", "a ", new string('a', 129), @"\u0301", @"a\nb", @"a\u0000",
            @"a\u2028", @"a\u202E", @"a\u200B", @"a\uFFFD", @"\uD800", "a\u3164" })
            Reject(() => WorkloadResult.Parse(json.Replace("平台 A", bad)), "Invalid workload label");
        foreach (string bad in new[] { "", "+08", "+15:00", "+08:60", "Z", "+07:00" })
            Reject(() => WorkloadResult.Parse(json.Replace("+08:00", bad)), "Missing, invalid or conflicting offset");
        foreach (string bad in new[] { ".99999991", ".", ".0 " })
            Reject(() => WorkloadResult.Parse(json.Replace(".9999999", bad)), "Invalid timestamp fraction");
        Reject(() => WorkloadResult.Parse(json.Replace("01-02", "02-30")), "Invalid calendar date");
        Reject(() => WorkloadResult.Parse(json.Replace(hash, hash[..63])), "Short CSV hash");
        Reject(() => WorkloadResult.Parse(json.Replace(hash, new string('g', 64))), "Non-hex CSV hash");
        Reject(() => WorkloadResult.Parse(json.Replace("schemaVersion\": 1", "schemaVersion\": 2")), "Unknown schema");
        Reject(() => WorkloadResult.Parse(json.Replace("scenario", "Scenario")), "Case-sensitive fields");
        Reject(() => WorkloadResult.Parse(json.Replace("{", "{\"unit\":\"帧\",")), "Duplicate key");
        Reject(() => WorkloadResult.Parse(json.Replace("{", "{\"extra\":false,")), "Unexpected property");
        Reject(() => WorkloadResult.Parse(json.Replace("\"version\": \"2.0\",", "")), "Missing version");

        var path = Path.Combine(Path.GetTempPath(), $"TayaGioc-{Guid.NewGuid():N}.local.json");
        try
        {
            var token = new CancellationToken(canceled: true);
            try { WorkloadResult.Open(path, token); throw new InvalidOperationException("Cancellation ignored."); }
            catch (OperationCanceledException ex) { check(ex.CancellationToken == token, "Cancel before file access"); }
            var exact = json + new string(' ', 32 * 1024 - Encoding.UTF8.GetByteCount(json) - 3);
            File.WriteAllText(path, exact, Encoding.UTF8);
            check(WorkloadResult.Open(path) == report, "UTF-8 BOM counts toward the 32 KiB limit");
            File.AppendAllText(path, " ");
            Reject(() => WorkloadResult.Open(path), "Oversized file");
            Reject(() => WorkloadResult.Parse("\uFEFF" + exact + " "), "Limit counts UTF-8 bytes, not characters");
            File.WriteAllBytes(path, [.. Encoding.UTF8.GetBytes(json), 0xFF]);
            Reject(() => WorkloadResult.Open(path), "Invalid UTF-8");
        }
        finally { File.Delete(path); }
    }
}
