using System.Text.Json;
using TayaGioc.Core;

internal static class PowerReadEffectTests
{
    public static void Run(Action<bool, string> check)
    {
        static PowerProbeFrame Frame(float d64, float d9 = 1, float d50 = 1)
        {
            var words = new float[SmuLayout.PrefixBytes / sizeof(float)];
            words[8] = words[63] = 100;
            words[49] = 1;
            words[64] = d64;
            words[9] = d9;
            words[50] = d50;
            return new(0, 0, 0, 0, 0, default, default, null, null, CcxEnergy.Measure(null, null, null, 400),
                SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, words), null);
        }
        static double Value(JsonElement row, string key) => row.GetProperty(key).GetDouble();
        static RepeatMetric Metric(JsonElement row, string key) => row.GetProperty(key).Deserialize<RepeatMetric>()!;

        var read = new PowerControlArm(Frame(3), Frame(9), Frame(20), Frame(99), Frame(5, 4, 0), Frame(1), 1252, 2900);
        var skip = new PowerControlArm(Frame(2), Frame(9), Frame(26), null, Frame(9, 2, 3), Frame(9), 1250, 2903);
        var pair = new PowerControlPair(0, 50, true, read, skip);
        var result = JsonSerializer.SerializeToElement(PowerReadEffect.Analyze([
            pair,
            pair with { Run = 1, Skip = skip with { High = Frame(float.NaN), End = Frame(5, float.NaN, 1) } },
            pair with { Run = 2, ReadFirst = false, Skip = skip with { End = Frame(0) } },
            pair with { Run = 3, TargetMs = 450, Read = read with { End = Frame(5) with { Reason = "失败" } } }
        ]));
        var rows = result.GetProperty("Pairs");
        var first = rows[0].GetProperty("D64");
        check(Value(first, "EndGap") == 4 && Value(first, "HighAdjusted") == -2 && Value(first, "LowAdjusted") == 5 &&
            Value(rows[0].GetProperty("D9"), "EndGap") == -2 && Value(rows[0].GetProperty("D50"), "EndGap") == 3,
            "Contrast common endpoints and subtract each reference gap within the pair, retaining valid zeros");
        var groups = result.GetProperty("Groups");
        var d64 = groups[0].GetProperty("D64");
        check(groups.GetArrayLength() == 3 && groups[0].GetProperty("ReadFirst").GetBoolean() &&
            Value(groups[0], "Count") == 2 && Value(d64, "Positive") == 1 && Value(d64, "Ties") == 1 &&
            Metric(d64, "EndGap") is { Count: 2, Median: 2 } &&
            Metric(groups[1].GetProperty("D64"), "EndGap") is { Count: 1, Median: -5 },
            "Separate targets and order without reversing the skip-minus-read sign");
        check(Value(rows[0], "EndGapMs") == -2 && Value(rows[0], "DurationGapMs") == 3 &&
            Metric(groups[0], "AbsoluteEndGapMs").Maximum == 2 && Metric(groups[0], "AbsoluteDurationGapMs").Maximum == 3,
            "Expose endpoint and duration mismatch even when the PM cells are usable");
        check(Metric(d64, "HighAdjusted").Count == 1 && Metric(d64, "LowAdjusted").Count == 2 &&
            Metric(groups[0].GetProperty("D9"), "EndGap").Count == 1 &&
            rows[1].GetProperty("D64").GetProperty("Missing").GetArrayLength() == 1 &&
            Metric(groups[2].GetProperty("D64"), "EndGap") is { Count: 0, Median: null },
            "Missing anchors and endpoint failures affect only comparisons using those operands");
        bool rejected = false;
        try { PowerReadEffect.Analyze([pair with { Skip = read }]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Require a skipped intermediate PM request in the control arm");
    }
}
