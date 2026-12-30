using System.Text.Json;
using TayaGioc.Core;

internal static class PowerWindowAnalysisTests
{
    public static void Run(Action<bool, string> check)
    {
        string path = Path.GetTempFileName();
        try
        {
            JsonElement Analyze(bool split)
            {
                var report = PowerProbeFileTests.Sample(split);
                for (int i = 0; i < 16; i++)
                {
                    var frame = report["Frames"]![i]!;
                    var evidence = frame["Evidence"]!;
                    evidence["Power"]!["Cells"]![1]!["RawBits"] = BitConverter.SingleToUInt32Bits(5 + i);
                    evidence["Cells"]![6]!["RawBits"] = BitConverter.SingleToUInt32Bits(20 - i);
                    if (i == 6) evidence["Cells"]![10]!["RawBits"] = 0;
                    if (!split) continue;
                    ulong count = 0x1234_5678_0000_0001UL + 131072UL * (ulong)i + 1024UL * (ulong)(i + 1);
                    frame["Split"]!["PreEndRaw"] = $"0x{count:X16}";
                    frame["Split"]!["PostStartRaw"] = $"0x{count:X16}";
                }
                File.WriteAllText(path, report.ToJsonString());
                return JsonSerializer.SerializeToElement(PowerWindowAnalysis.Analyze(PowerProbeFile.Open(path)));
            }
            var v1 = Analyze(false);
            var control = v1.GetProperty("Relations").GetProperty("SumControl");
            // d[26] = 20..5, d[20..25] = 1.25 each. Missing d[277] is unrelated to this comparison.
            check(control.GetProperty("D26MinusSum20To23").GetProperty("Count").GetInt32() == 16 &&
                control.GetProperty("AbsoluteSixError").GetProperty("Maximum").GetDouble() == 12.5 &&
                control.GetProperty("AbsoluteFourPlusTwoError").GetProperty("Maximum").GetDouble() == 13,
                "Do not mistake two near-unit cells for measurements in watts");
            var old = v1.GetProperty("CcxPearsonR");
            check(old.GetProperty("Before").ValueKind == JsonValueKind.Null &&
                old.GetProperty("After").ValueKind == JsonValueKind.Null &&
                old.GetProperty("Bracket").GetProperty("Count").GetInt32() == 15 &&
                old.GetProperty("Bracket").GetProperty("D3").ValueKind == JsonValueKind.Null,
                "Never synthesize split intervals or correlate against a constant energy series");
            var v2 = Analyze(true);
            var first = v2.GetProperty("Frames")[0];
            check(first.GetProperty("BeforeMs").GetDouble() == 200 && first.GetProperty("AfterMs").GetDouble() == 200 &&
                first.GetProperty("ExcludedMs").GetDouble() == 10 && first.GetProperty("BracketMs").GetDouble() == 410 &&
                first.GetProperty("RequestUtcMs").GetDouble() == 10 && first.GetProperty("RequestMs").GetDouble() == 10,
                "Keep the full bracket, excluded interval and two windows distinct");
            var r = v2.GetProperty("CcxPearsonR");
            var before = r.GetProperty("Before");
            check(before.GetProperty("Count").GetInt32() == 15 && before.GetProperty("D3").GetDouble() > 0.999999 &&
                before.GetProperty("D26").GetDouble() < -0.999999 && before.GetProperty("D277").ValueKind == JsonValueKind.Null &&
                r.GetProperty("After").GetProperty("D3").GetDouble() < -0.999999,
                "Correlate the same positive triads, preserving opposing trends and undefined coefficients");
        }
        finally { File.Delete(path); }
    }
}
