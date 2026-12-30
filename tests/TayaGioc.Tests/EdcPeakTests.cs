using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class EdcPeakTests
{
    public static void Run(Action<bool, string> check)
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            List<string> paths = [];
            JsonElement Read() => JsonSerializer.SerializeToElement(EdcAnalysis.Analyze(paths)).GetProperty("Peak");
            static JsonElement D64(JsonElement peak) => peak.GetProperty("ByIndex").GetProperty("64");
            for (int group = 0; group < 8; ++group)
            {
                var pair = EdcFileTests.Sample(folder, group, idealPeak: true);
                paths.Add(pair.Probe);
                paths.Add(pair.Edc);
                if (group != 0) continue;
                var first = Read();
                var p = first.GetProperty("Pairs").EnumerateArray().Single(x =>
                    x.GetProperty("Index").GetInt32() == 64 && x.GetProperty("Src").GetString() == "R" &&
                    x.GetProperty("Dst").GetString() == "C");
                check(p.GetProperty("Mid").GetDouble() == 50 && p.GetProperty("End").GetDouble() == 20 &&
                    p.GetProperty("Observed").GetDouble() == 50 && p.GetProperty("PeakAE").GetDouble() == 0 &&
                    p.GetProperty("AverageAE").GetDouble() == 15 && p.GetProperty("EndAE").GetDouble() == 30,
                    "Use actual refreshed halves to predict the cache-only endpoint");
                check(first.GetProperty("Checks").ValueKind == JsonValueKind.Null &&
                    first.GetProperty("SupportPeak").ValueKind == JsonValueKind.Null &&
                    first.GetProperty("Attenuation").ValueKind == JsonValueKind.Null,
                    "Withhold eight-group gates for a single EDC group");
                check(Math.Abs(first.GetProperty("Arms")[0].GetProperty("PulseW").GetDouble() -
                    (31.25 + 62.5 * 500 / 502)) < 1e-9, "Use actual bracketing counts for pulse power");
            }

            var full = Read();
            var z = D64(full);
            check(full.GetProperty("SupportPeak").GetBoolean() && full.GetProperty("Attenuation").GetBoolean() &&
                full.GetProperty("Checks").EnumerateObject().All(x => x.Value.GetBoolean()),
                "Pass all registered gates on ideal segmented peaks with a descending retained signal");
            check(z.GetProperty("All").GetProperty("N").GetInt32() == 32 &&
                z.GetProperty("Repeated").GetInt32() == 8 &&
                z.GetProperty("RepeatError").GetProperty("Median").GetDouble() == 0 &&
                z.GetProperty("Cache").GetProperty("Ties").GetInt32() == 8 &&
                z.GetProperty("Interaction").GetProperty("Positive").GetInt32() == 4 &&
                z.GetProperty("Interaction").GetProperty("Median").GetDouble() == 30,
                "Compare repeated loaded halves and the four fixed early-minus-late contrasts");
            check(z.GetProperty("All").GetProperty("Mae").GetProperty("End").GetDouble() == 15 &&
                z.GetProperty("Unmatched").GetProperty("Mae").ValueKind == JsonValueKind.Null &&
                z.GetProperty("Decay").GetProperty("300").GetProperty("Retained").GetDouble() == 30 &&
                z.GetProperty("Decay").GetProperty("2400").GetProperty("Retained").GetDouble() == 24,
                "Subtract each arm’s own start and leave empty subsets unscored");

            EdcFileTests.Sample(folder, 0, idealPeak: true, unmatched: true);
            var mixed = D64(Read());
            check(mixed.GetProperty("All").GetProperty("Mae").GetProperty("Peak").GetDouble() == 0.625 &&
                mixed.GetProperty("Matched").GetProperty("N").GetInt32() == 30 &&
                mixed.GetProperty("Matched").GetProperty("Mae").GetProperty("Peak").GetDouble() == 0 &&
                mixed.GetProperty("Unmatched").GetProperty("N").GetInt32() == 2 &&
                mixed.GetProperty("Unmatched").GetProperty("Mae").GetProperty("Peak").GetDouble() == 10,
                "Separate matched and unmatched pairs without trimming the primary result");

            var sidecar = JsonNode.Parse(File.ReadAllText(paths[1]))!;
            sidecar["slots"]![8]!["prior"]![333] = "0x80000000";
            File.WriteAllText(paths[1], sidecar.ToJsonString());
            var disturbed = Read();
            check(!disturbed.GetProperty("Checks").GetProperty("Quality").GetBoolean() &&
                !disturbed.GetProperty("SupportPeak").GetBoolean() && !disturbed.GetProperty("Attenuation").GetBoolean(),
                "A changed cached prefix blocks confirmatory peak and decay statements");
            for (int group = 0; group < 8; group++) EdcFileTests.Sample(folder, group);
            var flat = Read();
            check(!flat.GetProperty("Checks").GetProperty("Boundaries").GetBoolean() &&
                !flat.GetProperty("Checks").GetProperty("References").GetBoolean() &&
                !flat.GetProperty("SupportPeak").GetBoolean(), "Tied reference predictions do not support a segmented peak");
        }
        finally { Directory.Delete(folder, true); }
    }
}
