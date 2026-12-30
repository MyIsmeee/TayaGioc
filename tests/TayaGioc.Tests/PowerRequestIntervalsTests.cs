using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerRequestIntervalsTests
{
    // Leave margins between the inner counter reads and the PM callback. The
    // two 250 ms windows do not include the 50 ms gap spanning the callback.
    private static JsonNode Sample(int offset = 0, bool ramp = false, bool limits = false)
    {
        var report = PowerProbeFileTests.Sample(true);
        report["TickFrequency"] = 2000;
        const ulong unit = 65536;
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        long ms = 100 + 2050L * offset;
        ulong raw = 0x1234_5678_FFF0_0001UL + 32 * unit * (ulong)offset;
        for (int i = 0; i < PowerProbeSeries.Limit; i++)
        {
            if (i > 0)
            {
                ms += limits && i == 1 ? 5050 : limits && i == 2 ? 5051 : 2050;
                raw += (limits && i == 3 ? 5000UL : 32UL) * unit;
            }
            var frame = report["Frames"]![i]!;
            var split = frame["Split"]!;
            frame["BeforeTick"] = 2 * ms;
            split["PreEndTick"] = 2 * (ms + 250);
            frame["PmStartTick"] = 2 * (ms + 260);
            frame["PmEndTick"] = 2 * (ms + 280);
            split["PostStartTick"] = 2 * (ms + 300);
            frame["AfterTick"] = 2 * (ms + 550);
            frame["PmStart"] = start.AddMilliseconds(ms + 260);
            frame["PmEnd"] = start.AddMilliseconds(ms + 280);

            // Alternate between 28 W and 8 W before the request. One extra
            // count in the gap detects rounding before 64-bit subtraction.
            ulong pre = raw + unit * (ulong)(ramp ? i + 1 : i % 2 == 0 ? 7 : 2);
            frame["BeforeRaw"] = $"0x{raw:X16}";
            split["PreEndRaw"] = $"0x{pre:X16}";
            split["PostStartRaw"] = $"0x{pre + unit + 1:X16}";
            frame["AfterRaw"] = $"0x{raw + 20 * unit:X16}";
            var cells = frame["Evidence"]!["Cells"]!;
            cells[6]!["RawBits"] = BitConverter.SingleToUInt32Bits(40 + i);
            cells[10]!["RawBits"] = BitConverter.SingleToUInt32Bits(40 + i + (i % 2 == 0 ? -1 : 1));
        }
        return report;
    }

    public static void Run(Action<bool, string> check)
    {
        static JsonElement Analyze(params PowerProbeFile[] probes) =>
            JsonSerializer.SerializeToElement(PowerRequestIntervals.Analyze(probes));
        static bool Missing(JsonElement obj, string name) => obj.GetProperty(name).ValueKind == JsonValueKind.Null;
        static double Number(JsonElement obj, string name) => obj.GetProperty(name).GetDouble();
        static RepeatMetric Metric(JsonElement obj, string name) => obj.GetProperty(name).Deserialize<RepeatMetric>()!;

        string path = Path.GetTempFileName();
        try
        {
            PowerProbeFile Decode(JsonNode report)
            {
                File.WriteAllText(path, report.ToJsonString());
                return PowerProbeFile.Open(path);
            }

            var legacy = Analyze(Decode(PowerProbeFileTests.Sample()));
            check(legacy.GetProperty("Rows").GetArrayLength() == 0 && Number(legacy, "Count") == 0 &&
                Missing(legacy, "SlopeMs") && Missing(legacy, "GapPearsonR") &&
                Metric(legacy, "AbsoluteGap") is { Count: 0, Median: null },
                "Never infer inner boundaries from legacy bracket-only frames");

            var report = Analyze(Decode(Sample()), Decode(Sample(offset: 16)));
            var rows = report.GetProperty("Rows");
            check(rows.GetArrayLength() == 30 && Number(report, "Count") == 30 &&
                Number(rows[14], "Run") == 0 && Number(rows[14], "Frame") == 15 &&
                Number(rows[15], "Run") == 1 && Number(rows[15], "Frame") == 1,
                "Never join runs, even when raw counters and timestamps are contiguous");
            check(Number(rows[0], "ElapsedMs") == 2000 && Number(rows[0], "CcxWatts") == 13 - 1d / 131072 &&
                Number(rows[1], "CcxWatts") == 18 - 1d / 131072 && Missing(rows[0], "Reason"),
                "Use previous post-start and next pre-end counts and ticks across a low-word rollover");
            check(Number(rows[0], "D26") == 41 && Number(rows[0], "D277") == 42 &&
                Number(rows[0], "Gap") == 1 && Number(rows[0], "BoundaryRate") == 0.01 &&
                Number(rows[1], "Gap") == -1 && Number(rows[1], "BoundaryRate") == -0.01,
                "Pair the right frame's d[277] minus d[26] with previous minus current pre-request watts per ms");
            check(Math.Abs(Number(report, "SlopeMs") - 100) < 1e-9 && Number(report, "GapPearsonR") > 0.999999 &&
                Number(report, "Closer100Ms") == 30 && Metric(report, "AbsoluteGap") is { Count: 30, Median: 1 } &&
                Metric(report, "AbsoluteResidual100Ms") is { Count: 30, Maximum: < 1e-12 },
                "Recover a known 100 ms ratio with both positive and negative transitions");

            var constant = Analyze(Decode(Sample(ramp: true)));
            check(Number(constant, "Count") == 15 && Missing(constant, "SlopeMs") && Missing(constant, "GapPearsonR"),
                "A constant nonzero boundary rate cannot establish a slope or correlation");
            var limits = Analyze(Decode(Sample(limits: true)));
            var bounded = limits.GetProperty("Rows");
            check(Number(limits, "Count") == 13 && Number(bounded[0], "ElapsedMs") == 5000 &&
                Number(bounded[0], "CcxWatts") > 0 && Number(bounded[1], "ElapsedMs") == 5001 &&
                Missing(bounded[1], "CcxWatts") && !Missing(bounded[1], "Reason") &&
                Missing(bounded[2], "CcxWatts") && !Missing(bounded[2], "Reason") &&
                Number(bounded[3], "CcxWatts") > 0 && CcxEnergy.Measure(0x1000, 1, 65537, 1001).Reason != null,
                "Accept 5000 ms, isolate excessive time and power, and preserve the original 1000 ms bracket limit");

            var sparse = Sample();
            var frames = sparse["Frames"]!;
            frames[1]!["Evidence"]!["Cells"]![10]!["RawBits"] = BitConverter.SingleToUInt32Bits(43);
            frames[4]!["Evidence"]!["Cells"]![10]!["RawBits"] = BitConverter.SingleToUInt32Bits(float.NaN);
            frames[5]!["Evidence"]!["Cells"]![6]!["RawBits"] = 0;
            for (int i = 6; i < PowerProbeSeries.Limit; i++)
                frames[i]!["Evidence"]!["Power"]!["Cells"]![1]!["RawBits"] = 0;
            var three = Analyze(Decode(sparse));
            var excluded = three.GetProperty("Rows");
            check(Number(three, "Count") == 3 && Math.Abs(Number(three, "SlopeMs") - 400d / 3) < 1e-9 &&
                Metric(three, "AbsoluteResidual100Ms") is { Count: 3, Median: 0, Maximum: 1 } &&
                Missing(excluded[3], "D277") && !Missing(excluded[3], "Reason") && !Missing(excluded[4], "Reason") &&
                !Missing(excluded[5], "Reason"),
                "Fit through zero on positive triads only and keep the fixed 100 ms residual independent of that fit");
            check(Missing(three.GetProperty("D3"), "PearsonR") &&
                Metric(three.GetProperty("D3"), "AbsoluteDifference") is { Count: 3, Median: > 27 and < 27.001 } &&
                Metric(three.GetProperty("D26"), "AbsoluteDifference") is { Count: 3, Median: > 28 and < 28.001 } &&
                Metric(three.GetProperty("D277"), "AbsoluteDifference") is { Count: 3, Median: > 30 and < 30.001 },
                "Use the same three right frames for CCX comparisons and leave a constant candidate uncorrelated");
            frames[3]!["Evidence"]!["Power"]!["Cells"]![1]!["RawBits"] = 0;
            var two = Analyze(Decode(sparse));
            check(Number(two, "Count") == 2 && Missing(two, "SlopeMs") && Missing(two, "GapPearsonR"),
                "Two varying pairs cannot establish a slope or correlation");
        }
        finally { File.Delete(path); }
    }
}
