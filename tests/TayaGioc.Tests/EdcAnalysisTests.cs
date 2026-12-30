using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class EdcAnalysisTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var (probe, edc) = EdcFileTests.Sample(folder.FullName, 0);
            var file = PowerProbeFile.Open(probe);
            var preview = EdcAnalysis.Attach(file, edc);
            var extra = JsonSerializer.SerializeToElement(PowerWindowAnalysis.Analyze(file)).GetProperty("Extended");
            check(extra.GetArrayLength() == 16 && extra[0].GetProperty("D220").GetProperty("Value").GetDouble() == 31.25 &&
                extra[0].GetProperty("D278").GetProperty("RawBits").GetUInt32() == file.ExtraWords[0].D278,
                "Standalone extension analysis preserves original bits, not just timeline heights");
            var report = JsonSerializer.SerializeToElement(preview.Report);
            check(report.GetProperty("Candidates").GetProperty("220").GetProperty("Compatible").ValueKind == JsonValueKind.Null &&
                report.GetProperty("Boundaries").GetProperty("PassControl").ValueKind == JsonValueKind.Null &&
                report.GetRawText() == JsonSerializer.Serialize(EdcAnalysis.Analyze([probe, edc])),
                "Single-run EDC preview and CLI agree and withhold full-series verdicts");
            var timeline = PowerTimeline.Open(probe, edc);
            check(timeline.Spans.Count(s => s.Kind == "Update") == 16 && timeline.Spans.Count(s => s.Kind == "Worker") == 8 &&
                timeline.Spans.Count(s => s.Kind == "Sham") == 1 && timeline.Spans.Count(s => s.Kind == "Cache") == 1 &&
                timeline.Spans.Count(s => s.Label == "d[220]" && s.Value == 31.25) == 16,
                "Only actual PM updates generate frames and additional candidate samples");

            var data = JsonNode.Parse(File.ReadAllText(probe))!;
            var extras = data["ExtraWords"]!.AsArray();
            PowerProbeFile Decode() => PowerProbeFile.Parse(JsonSerializer.SerializeToUtf8Bytes(data));
            extras[0]!["D278"] = BitConverter.SingleToUInt32Bits(float.NaN);
            check(Decode().ExtraWords[0].Decode(278) is { Value: null, Reason: not null } &&
                Decode().ExtraWords[0].Decode(220).Value == 31.25, "Preserve bad extension bits without losing its neighbor");
            reject(() => EdcAnalysis.Attach(Decode(), edc), "A changed extra word invalidates the digest");
            extras[0]!["Index"] = 1;
            reject(() => Decode(), "Out-of-order extra words");
            extras.RemoveAt(0);
            reject(() => Decode(), "Partial extra words");
            reject(() => EdcAnalysis.Analyze([probe, edc, probe, edc]), "Duplicate groups");
            reject(() => EdcAnalysis.Analyze([probe]), "Unpaired EDC file");

            var paths = Enumerable.Range(0, 8).SelectMany(i =>
            {
                var sample = EdcFileTests.Sample(folder.FullName, i);
                return new[] { sample.Probe, sample.Edc };
            }).ToArray();
            var full = JsonSerializer.SerializeToElement(EdcAnalysis.Analyze(paths));
            var c = full.GetProperty("Candidates").GetProperty("220");
            check(full.GetProperty("Windows").GetArrayLength() == 128 &&
                c.GetProperty("Within1").GetInt32() == 120 && c.GetProperty("Compatible").GetBoolean() &&
                c.GetProperty("AbsVsCCX").GetProperty("Median").GetDouble() == 0 &&
                c.GetProperty("SameRaw26").GetInt32() == 128 && !c.GetProperty("ContrastCompatible").GetBoolean(),
                "Constant candidate passes a steady numerical comparison but cannot demonstrate contrast");
            reject(() => EdcAnalysis.Analyze([paths[2], paths[3], paths[0], paths[1]]), "Reversed groups");
        }
        finally { folder.Delete(true); }
    }
}
