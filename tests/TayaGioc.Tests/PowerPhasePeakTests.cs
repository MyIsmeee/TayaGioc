using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerPhasePeakTests
{
    public static void Run(Action<bool, string> check)
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var paths = new List<string>();
            JsonElement Report() => JsonSerializer.SerializeToElement(PowerPhases.Analyze(paths)).GetProperty("Peak");
            static JsonElement Pair(JsonElement report, int index) => report.GetProperty("Pairs").EnumerateArray()
                .Single(p => p.GetProperty("Group").GetInt32() == 0 && p.GetProperty("Index").GetInt32() == index &&
                    p.GetProperty("Phase").GetString() == "E");
            static void Write(string path, string phase, JsonNode probe, JsonNode sidecar)
            {
                File.WriteAllText(path, probe.ToJsonString());
                sidecar["probeSha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                File.WriteAllText(phase, sidecar.ToJsonString());
            }
            static void Set(JsonNode probe, int frame, float peak, float mean)
            {
                var e = probe["Frames"]![frame]!["Evidence"]!;
                var cells = e["Power"]!["Cells"]!;
                cells[6]!["RawBits"] = BitConverter.SingleToUInt32Bits(peak);
                cells[4]!["RawBits"] = BitConverter.SingleToUInt32Bits(mean);
                e["Cells"]![6]!["RawBits"] = BitConverter.SingleToUInt32Bits(mean);
            }
            for (int group = 0; group < 8; group++)
            {
                var (path, phase) = PowerPhaseFileTests.Sample(folder, group);
                var probe = JsonNode.Parse(File.ReadAllText(path))!;
                var sidecar = JsonNode.Parse(File.ReadAllText(phase))!;
                int frame = 10;
                foreach (var pulse in sidecar["pulses"]!.AsArray().Skip(2))
                {
                    var kind = pulse!["kind"]!.GetValue<string>();
                    if (kind[1] == 'S') Set(probe, frame++, 50, 30);
                    else
                    {
                        bool early = kind[0] == 'E';
                        Set(probe, frame++, early ? 50 : 20, early ? 40 : 20);
                        Set(probe, frame++, early ? 20 : 50, early ? 20 : 40);
                    }
                }
                Write(path, phase, probe, sidecar);
                paths.Add(path);
                paths.Add(phase);
                if (group == 0)
                {
                    var one = Report();
                    var early = Pair(one, 64);
                    check(one.GetProperty("SupportsRequestPeak").ValueKind == JsonValueKind.Null &&
                        early.GetProperty("MiddleFrame").GetInt32() == 10 && early.GetProperty("EndFrame").GetInt32() == 11 &&
                        early.GetProperty("OmittedFrame").GetInt32() == 12 && early.GetProperty("Effect").GetDouble() == 30 &&
                        early.GetProperty("PeakAE").GetDouble() == 0 && early.GetProperty("AverageAE").GetDouble() == 15,
                        "Keep the omitted arm on its own true endpoint and withhold a one-group verdict");
                }
            }
            var full = Report();
            var all = full.GetProperty("D64").GetProperty("All");
            check(full.GetProperty("SupportsRequestPeak").GetBoolean() &&
                full.GetProperty("MatchedSupportsRequestPeak").GetBoolean() && all.GetProperty("Positive").GetInt32() == 8 &&
                all.GetProperty("Interaction").GetProperty("Median").GetDouble() == 30 &&
                all.GetProperty("Total").GetProperty("PeakCloser").GetInt32() == 16 &&
                full.GetProperty("D26").GetProperty("All").GetProperty("MeanAverageAE").GetDouble() == 0,
                "Require positive early-minus-late effects and separate peak and mean controls despite reordered arms");

            var first = JsonNode.Parse(File.ReadAllText(paths[0]))!;
            var control = JsonNode.Parse(File.ReadAllText(paths[1]))!;
            Set(first, 10, 50, 440);
            Set(first, 12, 50, 440);
            Write(paths[0], paths[1], first, control);
            check(!Report().GetProperty("SupportsRequestPeak").GetBoolean(),
                "A strong interaction and good peak prediction still require successful mean controls");
            Set(first, 10, 50, 40);
            Set(first, 12, 50, 30);
            var sham = control["shams"]![0]!;
            foreach (string key in new[] { "a", "b", "c", "d" }) sham[key] = sham[key]!.GetValue<ulong>() - 200000;
            var split = first["Frames"]![10]!["Split"]!;
            split["PostStartTick"] = split["PostStartTick"]!.GetValue<long>() + 10;
            Write(paths[0], paths[1], first, control);
            var mismatch = Report();
            var matched = mismatch.GetProperty("D64").GetProperty("Matched");
            check(mismatch.GetProperty("SupportsRequestPeak").GetBoolean() &&
                mismatch.GetProperty("MatchedSupportsRequestPeak").ValueKind == JsonValueKind.Null &&
                matched.GetProperty("Count").GetInt32() == 15 &&
                matched.GetProperty("Interaction").GetProperty("Count").GetInt32() == 7 &&
                Pair(mismatch, 64).GetProperty("Average").GetDouble() == (50 * 1199 + 20 * 1189) / 2388d,
                "Use measured half durations and never combine unmatched effects across groups");

            Set(first, 10, float.NaN, 40);
            Write(paths[0], paths[1], first, control);
            var missing = Report();
            var partial = Pair(missing, 64);
            check(missing.GetProperty("SupportsRequestPeak").ValueKind == JsonValueKind.Null &&
                partial.GetProperty("Reason").GetString()!.Contains("d[64]") &&
                partial.GetProperty("Effect").GetDouble() == 30 && partial.GetProperty("PeakAE").ValueKind == JsonValueKind.Null &&
                missing.GetProperty("D64").GetProperty("All").GetProperty("Compared").GetInt32() == 15,
                "Losing one middle reading preserves both endpoints but prevents a complete-run verdict");
        }
        finally { Directory.Delete(folder, true); }
    }
}
