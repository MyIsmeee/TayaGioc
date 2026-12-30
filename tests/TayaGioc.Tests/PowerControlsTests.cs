using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerControlsTests
{
    // One tick per ms. All three segments have the same slots, including the omitted PM request.
    private static (JsonNode Probe, JsonNode Controls) Sample(int group, string order, int targetMs)
    {
        var probe = PowerProbeFileTests.Sample(true);
        var pulses = new JsonArray();
        object? sham = null;
        int index = 0;
        foreach (char kind in order)
        {
            bool blank = kind == 'B';
            long origin = group * 40000L + pulses.Count * 10000L + 1000;
            long start = origin + 2300 - targetMs, stop = start + 4000;
            pulses.Add(JsonSerializer.SerializeToNode(new
            {
                kind = kind.ToString(), startTicks = new[] { start - 1, start }, stopTicks = new[] { stop, stop - 1 },
                iterations = blank ? new[] { 0, 0 } : new[] { 16384, 32768 }
            }));
            foreach (int offset in new[] { 0, 2300, 4200, 6300, 7500, 8700 })
            {
                if (blank && offset == 7500) continue;
                long q = origin + offset, first = q - 200, finish = q + 10, last = finish + 200;
                ulong a = 0x1234_5678_0000_0001UL + (ulong)q * 1024;
                // Baseline 10 W. The skipped arm's high window is 15 W in the first run and 12.5 W in the second.
                ulong delta = (kind, offset) switch
                {
                    ('R', 4200) => 262144UL, ('S', 4200) => targetMs == 1 ? 196608UL : 163840UL, _ => 131072UL
                };
                ulong b = a + delta, d = b + delta;
                if (kind == 'S' && offset == 6300)
                {
                    sham = new { group, first, pre = q, q, finish, post = finish, last, a, b, c = b, d };
                    continue;
                }
                var f = probe["Frames"]![index++]!;
                var split = f["Split"]!;
                var utc = DateTimeOffset.UnixEpoch.AddMilliseconds(q);
                f["BeforeTick"] = first;
                f["PmStartTick"] = q;
                split["PreEndTick"] = q;
                f["PmEndTick"] = finish;
                split["PostStartTick"] = finish;
                f["AfterTick"] = last;
                f["PmStart"] = utc;
                f["PmEnd"] = utc.AddMilliseconds(10);
                f["BeforeRaw"] = $"0x{a:X16}";
                split["PreEndRaw"] = $"0x{b:X16}";
                split["PostStartRaw"] = $"0x{b:X16}";
                f["AfterRaw"] = $"0x{d:X16}";

                (int d26, int d277) = (blank, offset) switch
                {
                    (true, 2300) => (22, 20), (true, 6300) => (19, 20),
                    (false, 2300) => (35, 25), (false, 4200) => (40, 40),
                    (false, 6300) => (25, 35), (false, 8700) => (15, 15), _ => (20, 20)
                };
                var power = f["Evidence"]!["Power"]!["Cells"]!;
                var words = f["Evidence"]!["Cells"]!;
                power[1]!["RawBits"] = BitConverter.SingleToUInt32Bits(d26);
                power[6]!["RawBits"] = BitConverter.SingleToUInt32Bits(kind == 'S' && offset == 7500 ? 9 : 5);
                words[6]!["RawBits"] = BitConverter.SingleToUInt32Bits(d26);
                words[10]!["RawBits"] = BitConverter.SingleToUInt32Bits(d277);
            }
        }
        return (probe, JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 1, experimentId = "synthetic", workload = "test", workers = 2,
            targetMs, tickFrequency = 1000, pulses, sham
        })!);
    }

    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Write(string path, JsonNode probe, JsonNode controls)
    {
        File.WriteAllText(path, probe.ToJsonString(), Encoding.UTF8);
        controls["probeSha256"] = Digest(path);
    }

    public static void Run(Action<bool, string> check)
    {
        string[] paths = Enumerable.Range(0, 4).Select(_ => Path.GetTempFileName()).ToArray();
        try
        {
            var (first, earlier) = Sample(7, "RSB", 1);
            var (second, later) = Sample(8, "SBR", 1800);
            Shift(first["Frames"]![15]!, 20); // Accept the inclusive blank recovery tolerance.
            // A span of five in the first skipped arm reverses the order after normalization.
            first["Frames"]![8]!["Evidence"]!["Cells"]![10]!["RawBits"] = BitConverter.SingleToUInt32Bits(25);
            // The last read arm has a weak pre-load d[277] span but a separate, usable recovery reference.
            second["Frames"]![10]!["Evidence"]!["Cells"]![10]!["RawBits"] = BitConverter.SingleToUInt32Bits(36);
            Write(paths[0], first, earlier);
            Write(paths[2], second, later);
            File.WriteAllText(paths[1], earlier.ToJsonString());
            File.WriteAllText(paths[3], later.ToJsonString());
            var report = JsonSerializer.SerializeToElement(PowerControls.Analyze(paths));
            var runs = report.GetProperty("Runs");
            var pairs = report.GetProperty("ReadEffect").GetProperty("Pairs");
            var edges = report.GetProperty("Edges").EnumerateArray().ToArray();
            static double Value(JsonElement row, string name) => row.GetProperty(name).GetDouble();
            static bool Missing(JsonElement row, string name) => row.GetProperty(name).ValueKind == JsonValueKind.Null;
            JsonElement Edge(int run, string direction, string role = "R") => edges.Skip(run * 3).Take(3).Single(e =>
                e.GetProperty("Role").GetString() == role && e.GetProperty("Direction").GetString() == direction);
            check(runs.GetArrayLength() == 2 && Value(runs[0], "Group") == 7 &&
                runs[0].GetProperty("ProbeSha256").GetString() == Digest(paths[0]) &&
                runs[1].GetProperty("ControlsSha256").GetString() == Digest(paths[3]) &&
                runs[1].GetProperty("Order").GetString() == "SBR",
                "Bind both files and preserve original group numbers and arm order");
            check(pairs.GetArrayLength() == 2 && pairs[0].GetProperty("ReadFirst").GetBoolean() &&
                !pairs[1].GetProperty("ReadFirst").GetBoolean() &&
                pairs.EnumerateArray().All(p => Value(p.GetProperty("D64"), "EndGap") == 4) &&
                edges.Length == 6 && edges.Count(e => e.GetProperty("Role").GetString() == "S" &&
                    e.GetProperty("Direction").GetString() == "rise") == 2,
                "Use both real endpoints and never invent a PM observation at a sham");
            var windows = runs[0].GetProperty("EndpointWindows");
            check(Value(windows.GetProperty("Read"), "ElapsedMs") == 1190 &&
                Value(windows.GetProperty("Skip"), "ElapsedMs") == 3290 &&
                Value(windows.GetProperty("SkipFromSham"), "ElapsedMs") == 1190 &&
                Value(windows.GetProperty("Skip"), "CcxWatts") != Value(windows.GetProperty("SkipFromSham"), "CcxWatts"),
                "Only the counterfactual endpoint treats the sham as an intervening request");
            var rise = Edge(0, "rise");
            var up = rise.GetProperty("D26");
            var fall = Edge(0, "fall");
            var down = fall.GetProperty("D26");
            check(Value(up, "RawChange") == 15 && Value(up, "BlankChange") == 2 && Value(up, "CorrectedChange") == 13 &&
                Value(up, "Span") == 20 && Value(up, "Fraction") == 0.65 && Value(rise, "CorrectedGap") == 8 &&
                Math.Abs(Value(rise, "PairedFractionGap") - 0.4) < 1e-12,
                "Subtract the same-phase blank change before normalizing by the pre-load span");
            check(Value(down, "RawChange") == 15 && Value(down, "BlankChange") == 1 &&
                Value(down, "Span") == 25 && Value(down, "Fraction") == 0.56 && Value(fall, "CorrectedGap") == 9 &&
                Math.Abs(Value(fall, "PairedFractionGap") - 0.36) < 1e-12,
                "Reverse the falling change and use the recovery low instead of the pre-load low");
            var weak = Edge(1, "rise");
            check(!Missing(weak, "Exclusion") && Missing(weak.GetProperty("D26"), "Fraction") &&
                Missing(weak, "PairedFractionGap") && Value(weak.GetProperty("D26"), "CorrectedChange") == 13 &&
                Missing(Edge(1, "fall"), "Exclusion"), "A weak pre-load span excludes only rising fractions");
            var skipped = Edge(0, "rise", "S");
            check(Missing(skipped, "Exclusion") && Value(skipped, "SharedSpanGap") == 0.4 &&
                skipped.GetProperty("Reversed").GetBoolean() && !Missing(Edge(1, "rise", "S"), "Exclusion"),
                "Accept both five-unit thresholds, detect a reversal, and reject weaker CCX contrast");
            var group = report.GetProperty("Groups").EnumerateArray().Single(g =>
                Value(g, "TargetMs") == 1 && g.GetProperty("Direction").GetString() == "rise");
            check(Value(group, "Runs") == 1 && Value(group, "Edges") == 2 && Value(group, "Reversals") == 1,
                "Two rising edges sharing a blank belong to one run");

            void Reject(string[] files, string why)
            {
                try { PowerControls.Analyze(files); }
                catch (InvalidDataException) { check(true, why); return; }
                throw new InvalidOperationException("Accepted invalid controls: " + why);
            }
            void Invalid(Action<JsonNode> change, string why)
            {
                var copy = later.DeepClone();
                change(copy);
                File.WriteAllText(paths[3], copy.ToJsonString());
                Reject(paths, why);
            }
            Reject(paths[..3], "Require a controls record for every probe");
            Reject([.. paths[2..], .. paths[..2]], "Reject reversed runs");
            var replay = earlier.DeepClone();
            replay["sham"]!["group"] = 8;
            File.WriteAllText(paths[3], replay.ToJsonString());
            Reject([.. paths[..2], paths[0], paths[3]], "A later group number cannot legitimize reused timestamps");
            Invalid(c => c["probeSha256"] = earlier["probeSha256"]!.DeepClone(), "Bind each exact probe");
            Invalid(c => c["schemaVersion"] = 2, "Reject unknown control schemas");
            Invalid(c => c["experimentId"] = "other", "Reject another experiment");
            Invalid(c => c["workload"] = "different", "Keep workload declarations consistent");
            Invalid(c => c["tickFrequency"] = 1001, "Use the probe clock for all transitions");
            Invalid(c => c["targetMs"] = 1801, "Bound the target even within timing tolerance");
            Invalid(c => c["pulses"]![1]!["kind"] = "S", "Require one blank and one arm of each kind");
            Invalid(c => c["pulses"]![0]!["startTicks"]!.AsArray().RemoveAt(1), "Require both thread starts");
            Invalid(c => c["pulses"]![1]!["iterations"]![0] = 1, "Reject work in the blank");
            Invalid(c => c["pulses"]![2]!["iterations"]![1] = 0, "Require work from every active thread");
            Invalid(c => c["pulses"]![0]!["startTicks"]![0] = second["Frames"]![0]!["AfterTick"]!.DeepClone(),
                "Require the first start strictly after the low window");
            Invalid(c => c["pulses"]![0]!["stopTicks"]![1] = second["Frames"]![2]!["AfterTick"]!.DeepClone(),
                "Require the first stop strictly after the high window");
            Invalid(c => c["pulses"]![2]!["stopTicks"]![1] = later["pulses"]![2]!["stopTicks"]![0]!.GetValue<long>() - 22,
                "Check worker skew even when the last stop is unchanged");
            Invalid(c =>
            {
                var p = c["pulses"]![2]!;
                p["startTicks"]![0] = p["startTicks"]![1]!.GetValue<long>() - 11;
                p["stopTicks"]![1] = p["stopTicks"]![0]!.GetValue<long>() - 10;
            }, "Reject a 21 ms width mismatch even when the last start and stop are unchanged");
            void BadSham(Action<JsonNode> change, string why) => Invalid(c => change(c["sham"]!), why);
            var sham = later["sham"]!;
            BadSham(s => s["group"] = -1, "Require a nonnegative source group");
            BadSham(s =>
            {
                s["pre"] = sham["pre"]!.GetValue<long>() - 21;
                s["q"] = sham["q"]!.GetValue<long>() - 21;
            }, "Reject a sham that starts 21 ms too early");
            BadSham(s => s["first"] = sham["pre"]!.GetValue<long>() - 99, "Reject a short sham window");
            BadSham(s => s["pre"] = sham["q"]!.GetValue<long>() + 1, "Exclude the sham gap from both windows");
            BadSham(s => s["c"] = sham["b"]!.GetValue<ulong>() - 1, "Reject rollback within a sham");
            BadSham(s => s["a"] = Convert.ToUInt64(second["Frames"]![2]!["AfterRaw"]!.GetValue<string>(), 16) - 1,
                "Reject rollback into a sham from the high reference");
            BadSham(s => s["d"] = Convert.ToUInt64(second["Frames"]![3]!["BeforeRaw"]!.GetValue<string>(), 16) + 1,
                "Reject rollback out of a sham into the common endpoint");

            void BadProbe(Action<JsonNode> change, string why)
            {
                var copy = second.DeepClone();
                change(copy);
                var controls = later.DeepClone();
                Write(paths[2], copy, controls);
                File.WriteAllText(paths[3], controls.ToJsonString());
                Reject(paths, why);
            }
            BadProbe(p => p["DisabledMask"] = 3, "Keep the platform consistent across groups");
            BadProbe(p =>
            {
                p["SchemaVersion"] = 1;
                foreach (var f in p["Frames"]!.AsArray()) f!.AsObject().Remove("Split");
            }, "Require a split probe even when the bracket-only file is valid");
            static void Shift(JsonNode f, int ms)
            {
                foreach (string key in new[] { "BeforeTick", "PmStartTick", "PmEndTick", "AfterTick" })
                    f[key] = f[key]!.GetValue<long>() + ms;
                var split = f["Split"]!;
                foreach (string key in new[] { "PreEndTick", "PostStartTick" })
                    split[key] = split[key]!.GetValue<long>() + ms;
                foreach (string key in new[] { "PmStart", "PmEnd" })
                    f[key] = f[key]!.GetValue<DateTimeOffset>().AddMilliseconds(ms);
            }
            BadProbe(p => Shift(p["Frames"]![3]!, 21), "Reject a skipped-arm endpoint 21 ms late");
            BadProbe(p =>
            {
                Shift(p["Frames"]![3]!, 11);
                Shift(p["Frames"]![14]!, -10);
            }, "Reject endpoint separation over 20 ms even if both are within tolerance of the target");
            BadProbe(p => Shift(p["Frames"]![9]!, 21), "Match blank recovery phase to both active segments");
            BadProbe(p => Shift(p["Frames"]![7]!, -21), "Match the blank high reference to both active segments");

            first["Frames"]![12]!["Evidence"]!["Cells"]![10]!["RawBits"] = BitConverter.SingleToUInt32Bits(float.NaN);
            Write(paths[0], first, earlier);
            File.WriteAllText(paths[1], earlier.ToJsonString());
            edges = JsonSerializer.SerializeToElement(PowerControls.Analyze(paths[..2]))
                .GetProperty("Edges").EnumerateArray().ToArray();
            var partial = Edge(0, "rise").GetProperty("D277");
            check(Value(partial, "RawChange") == 5 && Missing(partial, "BlankChange") && Missing(partial, "CorrectedChange") &&
                Missing(Edge(0, "rise"), "PairedFractionGap") && Missing(Edge(0, "rise", "S"), "PairedFractionGap") &&
                !Missing(Edge(0, "fall"), "PairedFractionGap"),
                "Missing blank data suppresses both corrected rises without erasing raw changes or the falling response");
        }
        finally { foreach (string path in paths) File.Delete(path); }
    }
}
