using System.Text.Json;
using TayaGioc.Core;

static class PowerRelationsTests
{
    public static void Run(Action<bool, string> check)
    {
        static SmuPowerEvidence Frame(float delta, float mirror, float edc, Action<float[]>? change = null)
        {
            var p = new float[SmuLayout.PrefixBytes / sizeof(float)];
            p[3] = 30 + delta;
            p[26] = 30;
            p[277] = 30 - delta;
            p[9] = 10 + delta;
            p[48] = 2;
            p[49] = 1;
            p[50] = 10;
            p[51] = mirror;
            p[53] = 1.5f;
            p[54] = 1;
            p[55] = 8;
            p[56] = 8;
            p[58] = p[59] = 1.25f;
            p[60] = 4;
            p[61] = 5;
            p[63] = 100;
            p[64] = edc;
            change?.Invoke(p);
            return SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, p)!;
        }

        static JsonElement Report(params SmuPowerEvidence[] frames) =>
            JsonSerializer.SerializeToElement(PowerRelations.Analyze(frames));
        static RepeatMetric Metric(JsonElement item, string name) => item.GetProperty(name).Deserialize<RepeatMetric>()!;
        static int Count(JsonElement item, string name) => item.GetProperty(name).GetInt32();

        var missing = Frame(10, 0, float.NaN, p => p[277] = p[9] = float.NaN);
        var low = Frame(-2, 10, 7.5f);
        var mid = Frame(0, 15, -0f);
        var high = Frame(2, 20, 7.25f);
        var report = Report(missing, low, mid, high);
        var gaps = report.GetProperty("Gaps");
        var wide = gaps.GetProperty("D3Minus277");
        check(Count(report, "Frames") == 4 && report.GetProperty("Scope").GetString()!.Contains("同一 PM 表") &&
            Metric(wide, "AbsoluteGap") is { Count: 3, Minimum: 0, Median: 4, Maximum: 4 } &&
            wide.GetProperty("HalfMaximumGap").GetDouble() == 2 && Count(wide, "MaximumFrameIndex") == 1,
            "Report half the largest gap and the first original zero-based index, including ties");
        check(new[] { "D3Minus26", "D26Minus277", "D9Minus50" }.All(name =>
            Metric(gaps.GetProperty(name), "AbsoluteGap") is { Count: 3, Median: 2, Maximum: 2 }),
            "Use common positive inputs for each group and preserve a zero difference");

        var products = report.GetProperty("Products");
        check(products.GetArrayLength() == 4 && Count(products[0], "VoltageIndex") == 48 &&
            Count(products[1], "VoltageIndex") == 49 &&
            Metric(products[0], "AbsoluteResidual") is { Count: 3, Median: 2 } &&
            Metric(products[1], "AbsoluteResidual") is { Count: 3, Maximum: 0 } &&
            Metric(products[3], "AbsoluteResidual") is { Count: 3, Median: 4 },
            "Compare both signed power differences against both voltage times current differences");
        check(products[1].GetProperty("PearsonR").GetDouble() > 0.999999 &&
            products[3].GetProperty("PearsonR").GetDouble() < -0.999999 &&
            Count(products[1], "NonzeroPairs") == 2 && Count(products[1], "SameSign") == 2 &&
            Count(products[3], "SameSign") == 0, "Exclude zero differences from sign agreement only");

        var rails = report.GetProperty("Rails");
        check(Count(rails[0], "RequestCloser") == 1 && Count(rails[0], "MeasuredCloser") == 1 &&
            Count(rails[0], "Ties") == 1 && Metric(rails[0], "MeasuredAbsoluteResidual") is { Count: 3, Median: 5 },
            "Use the mirror even when a component is missing, excluding a zero mirror from both errors");
        check(Count(rails[1], "MirrorIndex") == 56 && Count(rails[1], "MeasuredCloser") == 4 &&
            Metric(rails[1], "RequestAbsoluteResidual") is { Count: 4, Minimum: 4 } &&
            Metric(rails[1], "MeasuredAbsoluteResidual") is { Count: 4, Maximum: 0 } &&
            Count(rails[2], "Ties") == 4, "Keep rail coverage independent and report equal estimates as ties");
        var d64 = report.GetProperty("D64");
        check(Count(d64, "Valid") == 3 && Count(d64, "Zero") == 1 && Count(d64, "PositiveHalfSteps") == 1,
            "Missing, zero and off-grid values cannot demonstrate half-step quantization");

        var sparse = Report(low, high, Frame(8, 10, 8, p => p[48] = float.PositiveInfinity));
        check(sparse.GetProperty("Products").EnumerateArray().All(item =>
            Metric(item, "AbsoluteResidual").Count == 2 && item.GetProperty("PearsonR").ValueKind == JsonValueKind.Null) &&
            Metric(sparse.GetProperty("Rails")[0], "MeasuredAbsoluteResidual").Count == 2 &&
            Metric(sparse.GetProperty("Gaps").GetProperty("D9Minus50"), "AbsoluteGap").Count == 3,
            "A missing request removes all dependent alternatives but keeps independent current gaps");
        var constant = Report(low, Frame(0, 10, 8, p => p[9] = 8),
            Frame(2, 10, float.BitIncrement(8), p => p[9] = 8));
        check(constant.GetProperty("Products").EnumerateArray().All(item =>
            item.GetProperty("PearsonR").ValueKind == JsonValueKind.Null), "A constant series has no correlation");
        check(Count(constant.GetProperty("D64"), "PositiveHalfSteps") == 2,
            "Include positive integers but never round a near half step onto the grid");
        var tied = Report(mid).GetProperty("Gaps").GetProperty("D3Minus26");
        check(Metric(tied, "AbsoluteGap") is { Count: 1, Maximum: 0 } &&
            tied.GetProperty("MaximumFrameIndex").ValueKind == JsonValueKind.Null &&
            tied.GetProperty("HalfMaximumGap").GetDouble() == 0,
            "Tied positive values have a defined zero distance but no separating frame");
        var zeros = Report(Frame(0, 10, 0, p => p[3] = p[50] = p[63] = 0));
        var gap = zeros.GetProperty("Gaps").GetProperty("D3Minus26");
        check(Metric(gap, "AbsoluteGap") is { Count: 0, Maximum: null } &&
            gap.GetProperty("MaximumFrameIndex").ValueKind == JsonValueKind.Null &&
            gap.GetProperty("HalfMaximumGap").ValueKind == JsonValueKind.Null &&
            Count(zeros.GetProperty("D64"), "Valid") == 0 &&
            Count(zeros.GetProperty("Rails")[0], "Ties") == 0 &&
            Metric(zeros.GetProperty("Products")[0], "AbsoluteResidual").Count == 0,
            "Empty groups and zero operands supply no agreement or separation");
        bool rejected = false;
        try { PowerRelations.Analyze([]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Reject empty PM relation reports");
    }
}
