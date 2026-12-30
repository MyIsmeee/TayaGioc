using System.Text.Json;
using TayaGioc.Core;

static class PowerExceptionsTests
{
    public static void Run(Action<bool, string> check)
    {
        static SmuPowerEvidence Frame(float power, float current, Action<float[]>? change = null)
        {
            var p = new float[SmuLayout.PrefixBytes / sizeof(float)];
            p[3] = 20 + power;
            p[26] = p[277] = 20;
            p[9] = 10 + current;
            p[50] = 10;
            p[48] = 1.5f;
            p[49] = 1;
            p[20] = 9;
            p[21] = 4;
            p[22] = 3;
            p[23] = 2;
            p[24] = p[25] = 1;
            change?.Invoke(p);
            return SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, p)!;
        }

        static JsonElement Report(params SmuPowerEvidence[] frames) =>
            JsonSerializer.SerializeToElement(PowerExceptions.Analyze(frames));
        static double Number(JsonElement item, string name) => item.GetProperty(name).GetDouble();
        static bool Missing(JsonElement item, string name) => item.GetProperty(name).ValueKind == JsonValueKind.Null;

        var invalid = Frame(-1, 1, p => { p[277] = float.NaN; p[48] = 2; });
        var report = Report(invalid, Frame(1, 1), Frame(-1, 1), Frame(1, 3), Frame(0, 1),
            Frame(1, 2), Frame(0, 0), Frame(1, 0), Frame(3, 4));
        var cases = report.GetProperty("Frames");
        check(Number(report, "CommonFrames") == 8 && Number(report, "ZeroCloser") == 3 &&
            Number(report, "Ties") == 3 && Number(report, "OppositeSigns") == 1 &&
            cases.GetArrayLength() == 3 && Number(cases[0], "Index") == 2 &&
            report.GetProperty("Excluded")[0].GetProperty("ExcludedReasons")[0].GetString()!.Contains("d[277]"),
            "Keep joint frame indices, distinguish ties and exclude invalid controls");
        check(report.GetProperty("VoltageCandidates").Deserialize<RepeatMetric>() is { Count: 16, Minimum: 1, Maximum: 1.5 } &&
            Number(report, "EstimateCloserThroughout") == 1 && Number(report, "ZeroCloserThroughout") == 3,
            "A tie at either endpoint of the pooled positive multiplier range prevents a strict verdict");
        check(cases[0].GetProperty("OppositeSigns").GetBoolean() && Missing(cases[0], "PositiveMultiplierTie") &&
            Number(cases[1], "PositiveMultiplierTie") == 2d / 3 && !cases[1].GetProperty("OppositeSigns").GetBoolean() &&
            !cases[2].GetProperty("OppositeSigns").GetBoolean() && Missing(cases[2], "PositiveMultiplierTie"),
            "Separate opposite signs, same-sign overshoot and a zero observation");
        check(Number(cases[0], "D3Residual49") == -2 && Number(cases[0], "D3Residual48") == -2.5 &&
            Number(cases[0], "ExcessAbsoluteError") == 1 && Number(cases[0], "D20MinusVI") == -1 &&
            Number(cases[0], "D3Remainder") == -3 && Number(cases[0], "D26Remainder") == -1 &&
            Number(report, "SameSignRemainders") == 7 && Number(report, "SmallerThanBoth") == 2,
            "The signed remainders cancel algebraically, even when the estimate is worse than zero");

        double dp = Math.ScaleB(1, -19), di = Math.ScaleB(1, -20), dv = Math.ScaleB(1, -24);
        double bound = dp + di + dv + di * dv;
        check(Number(cases[0], "ResidualRoundingBound") == bound &&
            Number(cases[0], "ExcessErrorRoundingBound") == bound + dp &&
            Number(report, "ResidualExceedsBound") == 6 && Number(report, "ComparisonExceedsBound") == 5,
            "Include the cross term and count the observed difference twice for the error comparison");
        var tiny = Report(Frame(0, 0, p => p[9] = float.BitIncrement(p[50])));
        check(Number(tiny, "ZeroCloser") == 1 && Number(tiny, "ResidualExceedsBound") == 0 &&
            Number(tiny, "ComparisonExceedsBound") == 0, "A strict nominal loss need not survive input rounding");

        var partial = Report(Frame(1, -1, p => p[22] = float.NaN), Frame(1, -1, p => p[20] = 11));
        var first = partial.GetProperty("Frames")[0];
        var second = partial.GetProperty("Frames")[1];
        check(Number(partial, "CompleteSums") == 1 && Number(partial, "ZeroCloser") == 2 &&
            Number(partial, "ZeroCloserUsingSum") == 0 && Number(first, "D20MinusVI") == -1 &&
            Missing(first, "D3Remainder") && Missing(first, "D26MinusSum") &&
            first.GetProperty("MissingComponents")[0].GetString()!.Contains("d[22]") &&
            Number(second, "D3MinusSumMinusEstimate") == 0 && Number(second, "D26MinusSum") == -2,
            "Missing sum terms preserve the primary comparison and a sum substitution can change its verdict");
        var empty = Report(invalid);
        check(Number(empty, "CommonFrames") == 0 && empty.GetProperty("Frames").GetArrayLength() == 0 &&
            Missing(empty.GetProperty("VoltageCandidates"), "Minimum"), "Never manufacture a range from excluded frames");
        bool rejected = false;
        try { PowerExceptions.Analyze([]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Reject empty counterexample input");
    }
}
