using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerPhasesTests
{
    public static void Run(Action<bool, string> check)
    {
        const double tau = 94.35741002250595, step = 15.625, window = 1199;
        double shift = -step * 80 / window;
        double lowpass = -step * tau * (1 - Math.Exp(-80 / tau)) / window;
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            List<string> paths = [];
            JsonElement Timing() => JsonSerializer.SerializeToElement(PowerPhases.Analyze(paths)).GetProperty("Timing");
            static bool Near(double x, double y) => Math.Abs(x - y) < 1e-10;
            void Write(int group, double delta, bool missing = false)
            {
                var (probePath, phasePath) = PowerPhaseFileTests.Sample(folder, group);
                var probe = JsonNode.Parse(File.ReadAllText(probePath))!;
                var phase = JsonNode.Parse(File.ReadAllText(phasePath))!;
                long origin = phase["originTick"]!.GetValue<long>();
                // Two flat-topped 2400 ms pulses with edges exactly on an 80 ms counter boundary.
                // The models must use observed energy segments, not the scheduled switch phases.
                ulong Raw(long tick)
                {
                    long t = tick - origin;
                    long extra = Math.Clamp(t - 1120, 0, 2400) + Math.Clamp(t - 7120, 0, 2400);
                    return 0x1234_5678_0000_0001UL + (ulong)(tick + group * 4800L + extra) * 1024;
                }
                string Hex(JsonNode? tick) => $"0x{Raw(tick!.GetValue<long>()):X16}";
                foreach (var point in phase["boundary"]!.AsArray()) point!["raw"] = Hex(point["tick"]);
                foreach (var sham in phase["shams"]!.AsArray())
                foreach (var (key, tick) in new[] { ("a", "first"), ("b", "pre"), ("c", "post"), ("d", "last") })
                    sham![key] = Raw(sham[tick]!.GetValue<long>());
                foreach (var (index, f) in probe["Frames"]!.AsArray().Index())
                {
                    var split = f!["Split"]!;
                    f["BeforeRaw"] = Hex(f["BeforeTick"]);
                    f["AfterRaw"] = Hex(f["AfterTick"]);
                    split["PreEndRaw"] = Hex(split["PreEndTick"]);
                    split["PostStartRaw"] = Hex(split["PostStartTick"]);
                    if (index is 1 or 3 or 6 or 8)
                    {
                        float value = missing && index == 1 ? float.NaN : (float)(41 + (index % 5 == 1 ? delta : -delta));
                        f["Evidence"]!["Cells"]![10]!["RawBits"] = BitConverter.SingleToUInt32Bits(value);
                    }
                }
                File.WriteAllText(probePath, probe.ToJsonString());
                phase["probeSha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(probePath)));
                File.WriteAllText(phasePath, phase.ToJsonString());
                if (paths.Count == 2 * group) paths.AddRange([probePath, phasePath]);
            }

            Write(0, shift);
            var one = Timing();
            var attached = PowerPhases.Attach(PowerProbeFile.Open(paths[0]), paths[1]);
            check(attached.Predictions.Count == 8 && attached.Pairs.Count == 6 &&
                JsonSerializer.Serialize(attached.Report) == JsonSerializer.Serialize(PowerPhases.Analyze(paths)),
                "Attached phase report uses the same computations and grouping as the batch command");
            var predictions = one.GetProperty("Predictions");
            check(one.GetProperty("RelativeSupport").ValueKind == JsonValueKind.Null &&
                predictions.GetArrayLength() == 8 && predictions[4].GetProperty("Frame").GetInt32() == 6 &&
                Near(predictions[0].GetProperty("Shift").GetDouble(), shift) &&
                Near(predictions[0].GetProperty("Lowpass").GetDouble(), lowpass) &&
                Near(predictions[2].GetProperty("Shift").GetDouble(), -shift) &&
                Near(predictions[2].GetProperty("Lowpass").GetDouble(), -lowpass) &&
                Near(predictions[1].GetProperty("Shift").GetDouble(), -step * (tau - 80) / window),
                "Boundary integrals recover analytic rise, high and fall without treating a new reference as an edge");
            for (int g = 1; g < 8; g++) Write(g, g < 5 ? shift : lowpass);
            var five = Timing();
            check(five.GetProperty("ShiftGroupWins").GetInt32() == 5 &&
                five.GetProperty("RelativeSupport").GetString() == "undetermined",
                "Five winning groups cannot decide the comparison");
            Write(5, shift);
            check(Timing().GetProperty("RelativeSupport").GetString() == "shift", "Six groups can support pure delay");
            for (int g = 0; g < 4; g++) Write(g, lowpass);
            check(Timing().GetProperty("RelativeSupport").GetString() == "lowpass", "The same threshold applies to filtering");
            Write(0, lowpass, missing: true);
            var incomplete = Timing();
            check(incomplete.GetProperty("RelativeSupport").ValueKind == JsonValueKind.Null &&
                incomplete.GetProperty("Edges").GetProperty("Compared").GetInt32() == 31 &&
                incomplete.GetProperty("Predictions")[0].GetProperty("Reason").GetString()!.Contains("277"),
                "Missing candidates remain visible and suppress the 32-edge verdict");
            bool Reject(string[] input)
            {
                try { PowerPhases.Analyze(input); }
                catch (InvalidDataException) { return true; }
                return false;
            }
            check(Reject([]) && Reject([paths[0]]) && Reject([.. paths, paths[0], paths[1]]) &&
                Reject([paths[2], paths[3], paths[0], paths[1]]) && Reject([paths[0], paths[1], paths[0], paths[1]]),
                "Reject incomplete, repeated, over-budget and reversed groups");
        }
        finally { Directory.Delete(folder, true); }
    }
}
