using System.Text.Json;
using TayaGioc.Core;

static class PowerJointAnalysisTests
{
    public static void Run(Action<bool, string> check)
    {
        static SmuPowerEvidence Frame(float power, float current, float control, Action<float[]>? change = null)
        {
            var p = new float[SmuLayout.PrefixBytes / sizeof(float)];
            p[26] = 30;
            p[3] = 30 + power;
            p[277] = 30 + control;
            p[50] = 10;
            p[9] = 10 + current;
            p[49] = 1;
            p[48] = 2;
            change?.Invoke(p);
            return SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, p)!;
        }

        static JsonElement Report(params SmuPowerEvidence[] frames) =>
            JsonSerializer.SerializeToElement(PowerJointAnalysis.Analyze(frames));
        static int Count(JsonElement item, string name) => item.GetProperty(name).GetInt32();
        static RepeatMetric Metric(JsonElement item, string name) => item.GetProperty(name).Deserialize<RepeatMetric>()!;
        static bool Missing(JsonElement item, string name) => item.GetProperty(name).ValueKind == JsonValueKind.Null;

        var report = Report(Frame(-2, -2, 2), Frame(2, 2, -2), Frame(4, 2, 0), Frame(3, 2, 3),
            Frame(0, 0, 0), Frame(-1, 2, -2), Frame(-1, 0, -1));
        var first = report.GetProperty("Frames")[0];
        check(Count(first, "Index") == 0 && Count(first, "D3Minus26") == -2 &&
            Count(first, "D277Minus26") == 2 && Count(first, "D9Minus50") == -2 &&
            Count(first, "Estimate49") == -2 && Count(first, "Estimate48") == -4 &&
            Count(first, "D3Residual49") == 0 && Count(first, "D3Residual48") == 2 &&
            Count(first, "D277Residual49") == 4 && Count(first, "D277Residual48") == 6,
            "Keep both signed differences, unscaled estimates and observed-minus-estimated residuals");
        var main = report.GetProperty("D3Minus26");
        var d49 = main.GetProperty("D49");
        var d48 = main.GetProperty("D48");
        check(Count(report, "CommonFrames") == 7 && Count(main, "BothPositive") == 3 &&
            Count(main, "BothNegative") == 1 && Count(main, "OppositeSigns") == 1 && Count(main, "EitherZero") == 2,
            "Count zero differences separately from positive, negative and opposite signs");
        check(Count(d49, "EstimateCloser") == 4 && Count(d49, "ZeroCloser") == 1 && Count(d49, "Ties") == 2 &&
            Metric(d49, "AbsoluteErrorReduction") is { Count: 7, Minimum: -2, Median: 2, Maximum: 2 } &&
            Count(d48, "EstimateCloser") == 2 && Count(d48, "ZeroCloser") == 1 && Count(d48, "Ties") == 4 &&
            Metric(d48, "AbsoluteErrorReduction") is { Minimum: -4, Median: 0, Maximum: 4 },
            "Same correlation with a scaled estimate does not imply the same improvement over zero");
        check(Count(main, "D49Closer") == 3 && Count(main, "D48Closer") == 1 && Count(main, "Ties") == 3 &&
            Count(report, "IdenticalEstimates") == 2 &&
            Metric(report, "AbsoluteEstimateGap") is { Count: 7, Minimum: 0, Median: 2, Maximum: 2 },
            "Separate coincident predictions from distinct predictions equidistant from the observation");
        var control = report.GetProperty("D277Minus26");
        check(Count(control, "OppositeSigns") == 3 && Count(control.GetProperty("D49"), "ZeroCloser") == 4 &&
            Count(control.GetProperty("D48"), "EstimateCloser") == 1, "Use d[277] as a separate control");

        var bad = Frame(2, 2, 1, p => p[48] = p[277] = float.NaN);
        var sparse = Report(bad, Frame(1, 1, 1), Frame(2, 2, 1), Frame(3, 3, 1), Frame(4, -2, 2));
        var partial = sparse.GetProperty("Frames")[0];
        check(Count(sparse, "CommonFrames") == 4 && partial.GetProperty("ExcludedReasons").GetArrayLength() == 2 &&
            partial.GetProperty("ExcludedReasons")[0].GetString()!.Contains("d[48] 非有限值") &&
            Missing(partial, "D277Minus26") && Missing(partial, "Estimate48") && Missing(partial, "D3Residual48") &&
            Missing(partial, "D277Residual49") && Count(partial, "D3Residual49") == 0,
            "Explain every missing operand and retain independent arithmetic outside the common frames");
        var sensitivity = sparse.GetProperty("D3Minus26").GetProperty("D49");
        check(Metric(sensitivity, "LeaveOneOutPearsonR") is { Count: 4, Minimum: < -0.83, Maximum: > 0.999999 } &&
            Count(sensitivity, "MinimumOmittedFrame") == 3 && Count(sensitivity, "MaximumOmittedFrame") == 4,
            "Leave out only common frames and identify extrema by their original indices");
        var constant = sparse.GetProperty("D277Minus26").GetProperty("D48");
        check(Metric(constant, "LeaveOneOutPearsonR").Count == 3 && Count(constant, "Undefined") == 1,
            "Dropping the only differing value leaves a constant control with undefined correlation");

        var zero = Report(Frame(1, 1, 1, p => p[26] = p[50] = 0), Frame(1, 1, 1, p => p[9] = float.Epsilon));
        var excluded = zero.GetProperty("Frames");
        var empty = zero.GetProperty("D3Minus26").GetProperty("D49");
        check(Count(zero, "CommonFrames") == 0 && Count(zero, "IdenticalEstimates") == 0 &&
            excluded[0].GetProperty("ExcludedReasons").GetArrayLength() == 2 &&
            Missing(excluded[1], "Estimate49") && Missing(excluded[1], "D9Minus50") &&
            Count(empty, "EstimateCloser") == 0 && Count(empty, "Ties") == 0 &&
            Metric(empty, "AbsoluteErrorReduction").Count == 0 && Missing(empty, "MinimumOmittedFrame"),
            "Zero operands and invalid currents cannot support a hypothesis or yield a tie");
        var small = Report(Frame(0, 0, 0, p => { p[9] = float.BitIncrement(10); p[48] = 1; }), Frame(0, 0, 0));
        var two = small.GetProperty("D3Minus26").GetProperty("D49");
        check(Count(small, "IdenticalEstimates") == 2 && Count(two, "ZeroCloser") == 1 && Count(two, "Ties") == 1 &&
            Count(two, "Undefined") == 2 && Metric(two, "LeaveOneOutPearsonR") is { Count: 0, Minimum: null } &&
            Missing(two, "MaximumOmittedFrame"), "Keep tiny nonzero estimates and two-frame comparisons without ratios");
        bool rejected = false;
        try { PowerJointAnalysis.Analyze([]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Reject an empty joint analysis");
    }
}
