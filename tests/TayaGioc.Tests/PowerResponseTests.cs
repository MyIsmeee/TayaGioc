using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerResponseTests
{
    private const ulong First = 0x1234_5678_0000_0001UL;

    private static JsonNode Probe(int offsetMs, ulong counter)
    {
        var probe = PowerProbeFileTests.Sample(true);
        probe["TickFrequency"] = 10000;
        for (int i = 0; i < PowerProbeSeries.Limit; i++)
        {
            var f = probe["Frames"]![i]!;
            var split = f["Split"]!;
            foreach (string key in new[] { "BeforeTick", "PmStartTick", "PmEndTick", "AfterTick" })
                f[key] = (f[key]!.GetValue<long>() + offsetMs) * 10;
            foreach (string key in new[] { "PreEndTick", "PostStartTick" })
                split[key] = (split[key]!.GetValue<long>() + offsetMs) * 10;
            foreach (string key in new[] { "PmStart", "PmEnd" })
                f[key] = f[key]!.GetValue<DateTimeOffset>().AddMilliseconds(offsetMs);

            // Two 200 ms windows, 65536 counts per joule. Only the high reference changes.
            int phase = i % 4;
            ulong before = counter + ((ulong)i << 20);
            ulong delta = phase == 2 ? 4 * 65536UL : 2 * 65536UL;
            ulong after = i switch { 6 => 163840UL, 14 => 196608UL, _ => delta };
            f["BeforeRaw"] = $"0x{before:X16}";
            split["PreEndRaw"] = $"0x{before + delta:X16}";
            split["PostStartRaw"] = $"0x{before + delta:X16}";
            f["AfterRaw"] = $"0x{before + delta + after:X16}";

            var power = f["Evidence"]!["Power"]!["Cells"]!;
            var words = f["Evidence"]!["Cells"]!;
            power[1]!["RawBits"] = BitConverter.SingleToUInt32Bits(phase switch
                { 0 => 20, 2 => i == 14 ? 25 : 40, _ => 45 });
            words[6]!["RawBits"] = BitConverter.SingleToUInt32Bits(phase switch
                { 0 => 25, 1 => i == 13 ? float.NaN : 55, 2 => 65, _ => 35 });
            words[10]!["RawBits"] = BitConverter.SingleToUInt32Bits(phase switch
                { 0 => 30, 1 => 40, 2 => i == 10 ? 34.5f : 50, _ => i == 15 && offsetMs == 0 ? 0 : 45 });
            if (i == 1) power[6]!["RawBits"] = BitConverter.SingleToUInt32Bits(74.5f);
        }
        return probe;
    }

    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static JsonNode WriteProbe(string path, JsonNode probe)
    {
        File.WriteAllText(path, probe.ToJsonString(), Encoding.UTF8);
        long Start(int i) => probe["Frames"]![i]!["PmStartTick"]!.GetValue<long>();
        int[] targets = [50, 50, 1000, 0];
        var pulses = targets.Select((targetMs, i) =>
        {
            long rise = Start(4 * i + 1) - 10 * targetMs;
            long fall = Start(4 * i + 3) - 10 * targetMs;
            return new
            {
                targetMs,
                startTicks = new[] { rise + (i switch { 1 => -20, 3 => 0, _ => 20 }), rise - (i == 1 ? 130 : 30) },
                stopTicks = i == 2 ? new[] { fall + 170, fall + 180 } : new[] { fall - 110, fall + (i == 3 ? 0 : 10) }
            };
        });
        return JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 1, experimentId = "synthetic", workload = "test", workers = 2,
            probeSha256 = Digest(path).ToLowerInvariant(), tickFrequency = probe["TickFrequency"]!.GetValue<int>(), pulses
        })!;
    }

    public static void Run(Action<bool, string> check)
    {
        string[] paths = Enumerable.Range(0, 4).Select(_ => Path.GetTempFileName()).ToArray();
        try
        {
            var first = Probe(0, First);
            var steps = WriteProbe(paths[0], first);
            File.WriteAllText(paths[1], steps.ToJsonString(), Encoding.UTF8);
            ulong boundary = Convert.ToUInt64(first["Frames"]![15]!["AfterRaw"]!.GetValue<string>(), 16);
            var second = Probe(32000, boundary);
            var later = WriteProbe(paths[2], second);
            File.WriteAllText(paths[3], later.ToJsonString());
            var report = JsonSerializer.SerializeToElement(PowerResponse.Analyze(paths));
            var runs = report.GetProperty("Runs");
            var edges = report.GetProperty("Edges");
            var groups = report.GetProperty("Groups");
            static double Value(JsonElement row, string name) => row.GetProperty(name).GetDouble();
            static bool Missing(JsonElement row, string name) => row.GetProperty(name).ValueKind == JsonValueKind.Null;
            static RepeatMetric Metric(JsonElement row, string name) => row.GetProperty(name).Deserialize<RepeatMetric>()!;
            static bool Excluded(JsonElement row) => !Missing(row, "Exclusion") && Missing(row, "D3Fraction") &&
                Missing(row, "D26Fraction") && Missing(row, "D277Fraction");

            check(runs.GetArrayLength() == 2 && edges.GetArrayLength() == 16 && groups.GetArrayLength() == 6 &&
                runs[0].GetProperty("ProbeSha256").GetString() == Digest(paths[0]) &&
                runs[0].GetProperty("StepsSha256").GetString() == Digest(paths[1]) &&
                Value(edges[8], "Run") == 1 && Value(edges[8], "Frame") == 1,
                "Bind both files including BOM and accept equal CCX counts at a non-overlapping run boundary");
            var rise = edges[0];
            var fall = edges[1];
            check(rise.GetProperty("Direction").GetString() == "rise" && Value(rise, "EarliestMs") == 48 &&
                Value(rise, "LatestMs") == 63 && fall.GetProperty("Direction").GetString() == "fall" &&
                Value(fall, "EarliestMs") == 49 && Value(fall, "LatestMs") == 71 && Value(edges[6], "EarliestMs") == 0,
                "Span the last switch to request start and first switch to request end at the declared tick rate");
            check(Value(rise, "D3Fraction") == 1.25 && Value(rise, "D26Fraction") == 0.75 &&
                Value(rise, "D277Fraction") == 0.5 && Value(rise, "Oriented26Minus277") == 15 &&
                Value(fall, "D3Fraction") == -0.25 && Value(fall, "D26Fraction") == 0.75 &&
                Value(fall, "D277Fraction") == 0.25 && Value(fall, "Oriented26Minus277") == 10,
                "Reverse the falling edge, use each candidate's own anchors and preserve overshoot in both directions");
            var anchors = runs[0].GetProperty("Anchors");
            check(Value(anchors[1], "CcxContrastWatts") == 2.5 && Excluded(edges[2]) && Excluded(edges[3]) &&
                Value(edges[2], "Oriented26Minus277") == 15 && Excluded(edges[4]) && Excluded(edges[5]),
                "One weak CCX window or candidate blocks all fractions on both edges but preserves raw differences");
            check(Excluded(edges[6]) && Missing(edges[6], "Oriented26Minus277") && Excluded(edges[7]) &&
                Missing(edges[7], "Oriented26Minus277") && Value(anchors[3], "CcxContrastWatts") == 5 &&
                Missing(edges[15], "Exclusion") && Value(edges[15], "D3Fraction") == -4,
                "Missing or zero edge values cannot create direction evidence, and both contrast thresholds include five");
            var group = groups.EnumerateArray().Single(g => Value(g, "TargetMs") == 50 &&
                g.GetProperty("Direction").GetString() == "rise");
            check(Value(rise, "PairedFractionGap") == 0.25 && Value(fall, "PairedFractionGap") == 0.5 &&
                Missing(edges[2], "PairedFractionGap") && Metric(group, "PairedFractionGap") is { Count: 2, Median: 0.25 } &&
                Value(rise, "TargetMissMs") == 0 && Value(edges[2], "TargetMissMs") == 2 &&
                Value(edges[5], "TargetMissMs") == 7 && Metric(group, "TargetMissMs") is { Count: 4, Maximum: 2 },
                "Use paired fractions only when available and measure misses on either side of the actual interval");
            check(Value(group, "Count") == 4 && Value(group, "EarliestMs") == 48 && Value(group, "LatestMs") == 73 &&
                Metric(group, "D3Fraction") is { Count: 2, Median: 1.25 } &&
                Metric(group, "Oriented26Minus277") is { Count: 4, Median: 15 } &&
                Metric(group, "D64") is { Count: 2, Median: 74.5 },
                "Pool only matching delays and directions, keeping separate raw, normalized and EDC coverage");

            void Reject(string[] files, string why)
            {
                try { PowerResponse.Analyze(files); }
                catch (InvalidDataException) { check(true, why); return; }
                throw new InvalidOperationException("Accepted invalid power response: " + why);
            }
            void Invalid(Action<JsonNode> change, string why)
            {
                var copy = later.DeepClone();
                change(copy);
                File.WriteAllText(paths[3], copy.ToJsonString());
                Reject(paths, why);
            }
            Reject(paths[..3], "Require complete report and steps pairs");
            Reject([.. paths[..2], .. paths[..2]], "Reject replaying a report twice");
            Reject([.. paths[2..], .. paths[..2]], "Require chronological reports");
            Invalid(s => s["probeSha256"] = Digest(paths[0]), "Bind steps to the exact probe bytes");
            Invalid(s => s["tickFrequency"] = 1000, "Do not mix thread and PM tick rates");
            Invalid(s => s["workload"] = "other", "Keep the same workload across reports");
            Invalid(s => s["experimentId"] = "other", "Reject another experiment even with matching hardware");
            Invalid(s => s["pulses"]!.AsArray().RemoveAt(3), "Require all four transitions");
            Invalid(s => s["pulses"]![0]!["targetMs"] = 1001, "Bound the declared delay");
            Invalid(s => s["pulses"]![0]!["startTicks"]!.AsArray().RemoveAt(1), "Require every worker timestamp");
            Invalid(s => s["pulses"]![0]!["startTicks"]![0] = second["Frames"]![0]!["AfterTick"]!.DeepClone(),
                "Reject switching during the previous reference window, including its final tick");
            Invalid(s => s["pulses"]![0]!["stopTicks"]![0] = second["Frames"]![3]!["PmStartTick"]!.GetValue<long>() + 1,
                "Reject one worker still active after the falling edge request starts");

            void InvalidProbe(JsonNode probe, string why)
            {
                var paired = WriteProbe(paths[2], probe);
                File.WriteAllText(paths[3], paired.ToJsonString());
                Reject(paths, why);
            }
            InvalidProbe(Probe(32000, boundary - 1), "Reject a one-count rollback between runs");
            second["UnitRaw"] = "0x0000000000001100";
            InvalidProbe(second, "Do not combine runs with different CCX energy units");
            second["UnitRaw"] = "0x0000000000001000";
            second["DisabledMask"] = 3;
            InvalidProbe(second, "Reject changed platform slots despite a valid individual mask");
            var bracket = PowerProbeFileTests.Sample();
            var bracketSteps = WriteProbe(paths[2], bracket);
            File.WriteAllText(paths[3], bracketSteps.ToJsonString());
            Reject(paths[2..], "A bracket-only report cannot anchor a split response");
        }
        finally { foreach (string path in paths) File.Delete(path); }
    }
}
