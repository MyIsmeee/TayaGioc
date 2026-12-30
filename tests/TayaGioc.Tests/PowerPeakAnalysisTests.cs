using System.Text.Json;
using TayaGioc.Core;

internal static class PowerPeakAnalysisTests
{
    public static void Run(Action<bool, string> check)
    {
        static PowerProbeFrame Frame(int i, float d64, float d9 = 1)
        {
            var p = new float[SmuLayout.PrefixBytes / sizeof(float)];
            p[8] = p[63] = 100;
            p[9] = d9;
            p[64] = d64;
            long start = (1L << 56) + 2500L * i;
            return new(i, start - 400, start, start + 3, start + 403, default, default, null, null,
                CcxEnergy.Measure(null, null, null, 400), SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, p), null);
        }
        static JsonElement Report(params PowerProbeFrame[] frames) => JsonSerializer.SerializeToElement(
            PowerPeakAnalysis.Analyze(new("", "", 0, SmuLayout.TableVersion, 0, 2000, frames)));
        static int Count(JsonElement report, string key) => report.GetProperty(key).GetInt32();

        var first = Frame(0, 1, 3);
        var high = Frame(1, 3, 1);
        var last = Frame(2, 2, 2);
        var result = Report(first, high, last, Frame(3, 4, float.NaN), Frame(4, 3, 1), Frame(5, 2, 2));
        check(Count(result, "AdjacentPairs") == 5 && Count(result, "Drops") == 3 &&
            Count(result, "LongestDropRun") == 2 && Count(result, "ConsecutiveTriples") == 4 &&
            Count(result, "StrictPeakCount") == 2, "Count strict peaks and descending steps independently of d[9]");
        var peak = result.GetProperty("ShortestEnvelope");
        check(Count(peak, "Index") == 1 && Count(peak, "EnvelopeTicks") == 5003 &&
            peak.GetProperty("EnvelopeMs").GetDouble() == 2501.5,
            "Subtract outer monotonic endpoints before conversion and keep the first shortest envelope");
        check(result.GetProperty("D64Minus9").Deserialize<RepeatMetric>() is { Count: 5, Minimum: -2, Maximum: 2 } &&
            result.GetProperty("D64D9PearsonR").GetDouble() < -0.999999,
            "Keep positive pairs with negative or zero signed gaps and exclude missing d[9] only from comparisons");
        var varied = Report(first, high, last with { PmEndTick = last.PmEndTick + 10 },
            Frame(3, 4), Frame(4, 1));
        check(Count(varied.GetProperty("ShortestEnvelope"), "Index") == 3,
            "Select by outer request span even when peak heights differ");

        var flat = Report(Frame(0, 1), Frame(1, 2.5f), Frame(2, 2.5f), Frame(3, 1));
        check(Count(flat, "Ties") == 1 && Count(flat, "StrictPeakCount") == 0 &&
            flat.GetProperty("ShortestEnvelope").ValueKind == JsonValueKind.Null &&
            flat.GetProperty("D64D9PearsonR").ValueKind == JsonValueKind.Null,
            "Plateaus supply no strict peak and a constant reference has no correlation");
        var sparse = Report(first, high, Frame(2, float.NaN), Frame(3, 2), Frame(5, 4), Frame(6, 0), Frame(7, 2));
        check(Count(sparse, "AdjacentPairs") == 1 && Count(sparse, "ConsecutiveTriples") == 0 &&
            sparse.GetProperty("D64").Deserialize<RepeatMetric>() is { Count: 6, Minimum: 0 } &&
            sparse.GetProperty("Frames")[2].GetProperty("D64Reason").ValueKind == JsonValueKind.String,
            "Missing values, skipped frames and zeroes interrupt positive sequences without losing valid zeroes");
        var absent = Report(first with { Evidence = null });
        check(Count(absent.GetProperty("D64"), "Count") == 0 &&
            absent.GetProperty("D64D9PearsonR").ValueKind == JsonValueKind.Null,
            "Preserve a missing PM copy without manufacturing a peak or a reading");

        static bool Reject(long frequency, params PowerProbeFrame[] frames)
        {
            try { PowerPeakAnalysis.Analyze(new("", "", 0, SmuLayout.TableVersion, 0, frequency, frames)); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        check(Reject(0, first) && Reject(2000) && Reject(2000, first, high with { PmStartTick = first.PmEndTick }) &&
            Reject(2000, first with { PmEndTick = first.PmStartTick - 1 }) && Reject(2000, first, high with { Index = 0 }),
            "Reject invalid clocks, empty inputs and ambiguous frame order");
    }
}
