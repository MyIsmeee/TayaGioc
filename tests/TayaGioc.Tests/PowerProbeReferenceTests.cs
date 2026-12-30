using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerProbeReferenceTests
{
    public static void Run(Action<bool, string> check)
    {
        string path = Path.GetTempFileName();
        try
        {
            var sample = PowerProbeFileTests.Sample(split: true);
            var cells = sample["Frames"]![0]!["Evidence"]!["Power"]!["Cells"]!;
            cells[4]!["RawBits"] = BitConverter.SingleToUInt32Bits(35); // d[9]
            cells[9]!["RawBits"] = BitConverter.SingleToUInt32Bits(36); // d[50]
            sample["Frames"]![1]!["Evidence"]!["Cells"]![10]!["RawBits"] = BitConverter.SingleToUInt32Bits(float.NaN);
            sample["Frames"]![1]!["Evidence"]!["Power"]!["Cells"]![6]!["RawBits"] = BitConverter.SingleToUInt32Bits(43.5f);
            sample["Frames"]![2]!["PmEnd"] = "2026-01-01T00:00:04.020Z"; // UTC advances faster than monotonic time.
            sample["Frames"]![3]!["PmEnd"] = "2026-01-01T00:00:06.001Z";
            File.WriteAllText(path, sample.ToJsonString());
            var probe = PowerProbeFile.Open(path);
            var template = JsonSerializer.SerializeToNode(PowerProbeReference.Template(probe))!;
            var fields = template["readings"]!.AsArray().ToDictionary(r => r!["quantity"]!.GetValue<string>(), r => r!);
            check(template["probeSha256"]!.GetValue<string>() == probe.Sha256 && fields.Count == 22 &&
                fields.Values.All(r => r["frameIndex"] == null && r["value"] == null && r["uncertainty"] == null &&
                    r["timingUncertaintyMs"] == null && r["windowKind"]!.GetValue<string>() == ""),
                "Bind a blank external template to the complete probe and never seed measurements or timing");

            JsonNode Reading(string quantity, int frame = 0)
            {
                var row = fields[quantity].DeepClone();
                row["frameIndex"] = frame;
                row["start"] = probe.Frames[frame].PmStart.AddMilliseconds(2).ToOffset(TimeSpan.FromHours(8));
                row["end"] = probe.Frames[frame].PmEnd.AddMilliseconds(-2);
                row["windowKind"] = "direct";
                row["timingUncertaintyMs"] = 2;
                row["value"] = quantity switch { "pptCurrent" => 40, "socketPower" => 41, "tdcCurrent" => 35, _ => 1.25 };
                row["uncertainty"] = 0.5;
                return row;
            }
            var reference = template.DeepClone();
            reference["sourceKind"] = "documentedReadback";
            reference["source"] = "Synthetic source";
            reference["basis"] = "Generated unit test";
            reference["readings"] = new JsonArray(Reading("pptCurrent"));
            JsonElement Compare(JsonNode input)
            {
                File.WriteAllText(path, input.ToJsonString());
                return JsonSerializer.SerializeToElement(PowerProbeReference.Compare(probe, path));
            }
            static JsonElement[] Candidates(JsonElement row) => row.GetProperty("candidates").EnumerateArray().ToArray();
            static bool Matches(JsonElement row, params int[] indices) =>
                Candidates(row).Select(x => x.GetProperty("index").GetInt32()).SequenceEqual(indices);
            static bool Excluded(JsonElement candidate) =>
                candidate.GetProperty("candidateMinusReference").ValueKind == JsonValueKind.Null &&
                candidate.GetProperty("withinDeclaredUncertainty").ValueKind == JsonValueKind.Null;

            var all = reference.DeepClone();
            var readings = new JsonArray();
            foreach (var quantity in fields.Keys) readings.Add(Reading(quantity));
            all["readings"] = readings;
            var output = Compare(all);
            var rows = output.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("quantity").GetString()!);
            check(output.GetProperty("referenceSha256").GetString() == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) &&
                rows.Count == 22 && rows.Values.All(r => r.GetProperty("contained").GetBoolean() &&
                    r.GetProperty("overlapMs").GetDouble() == 6 && r.GetProperty("exclusion").ValueKind == JsonValueKind.Null),
                "Honor inclusive clock bounds across UTC offsets and preserve the reference digest");
            foreach (string key in new[] { "pptCurrent", "socketPower" })
            {
                var row = rows[key];
                double basis = key == "pptCurrent" ? 40 : 41;
                check(Matches(row, 3, 26, 277) && Candidates(row).Select((c, i) =>
                    c.GetProperty("candidateMinusReference").GetDouble() == 40 + i - basis &&
                    c.GetProperty("withinDeclaredUncertainty").GetBoolean() == (40 + i == basis)).All(ok => ok),
                    "Use the same " + key + " observation for all three competing power words");
            }
            check(Matches(rows["tdcCurrent"], 9, 50) && Matches(rows["vddCurrent"], 9, 50) &&
                Candidates(rows["tdcCurrent"]).Select(c => c.GetProperty("candidateMinusReference").GetDouble())
                    .SequenceEqual(new[] { 0d, 1d }) && Matches(rows["tdcLimit"], 8) && Matches(rows["edcLimit"], 63),
                "Confront the two current hypotheses with one observation and keep limits separate");
            var edc = Candidates(rows["edcCurrent"]).Single();
            check(Matches(rows["edcCurrent"], 64) && Excluded(edc) &&
                edc.GetProperty("candidate").ValueKind == JsonValueKind.Null && edc.GetProperty("reason").GetString() != null,
                "An invalid EDC word leaves the difference and agreement absent");
            foreach (var (rail, start) in new[] { ("vdd", 48), ("soc", 53), ("misc", 58) })
                check(Matches(rows[rail + "RequestVoltage"], start, start + 1) &&
                    Matches(rows[rail + "MeasuredVoltage"], start, start + 1) && Matches(rows[rail + "Power"], start + 3) &&
                    Matches(rows[rail + "VrmTemperature"], start + 4), "Keep voltage alternatives and measurements on " + rail);

            var second = reference.DeepClone();
            second["readings"]!.AsArray().Add(Reading("pptCurrent", 1));
            var current = Reading("edcCurrent", 1);
            current["value"] = 43;
            second["readings"]!.AsArray().Add(current);
            var repeated = Compare(second).GetProperty("rows");
            var later = Candidates(repeated[1]);
            check(later.Length == 3 && !Excluded(later[0]) && !Excluded(later[1]) && Excluded(later[2]) &&
                later[2].GetProperty("reason").GetString() != null,
                "Permit a second frame for the same quantity and retain missing supplemental words individually");
            var validEdc = Candidates(repeated[2]).Single();
            check(validEdc.GetProperty("candidateMinusReference").GetDouble() == 0.5 &&
                validEdc.GetProperty("withinDeclaredUncertainty").GetBoolean(),
                "A valid EDC candidate on a later frame can meet the inclusive uncertainty boundary");

            JsonElement Adjust(Action<JsonNode> change)
            {
                var copy = reference.DeepClone();
                change(copy["readings"]![0]!);
                return Compare(copy).GetProperty("rows")[0];
            }
            foreach (string kind in new[] { "mean", "peak" })
            {
                var row = Adjust(r => r["windowKind"] = kind);
                check(row.GetProperty("contained").GetBoolean() && row.GetProperty("exclusion").GetString() != null &&
                    Candidates(row).All(Excluded), "Preserve timing without pairing a " + kind + " with a PM word");
            }
            var partial = Adjust(r => r["end"] = "2026-01-01T00:00:00.012Z");
            var uncertain = Adjust(r => r["timingUncertaintyMs"] = 2.0001);
            check(partial.GetProperty("overlapMs").GetDouble() == 8 && new[] { partial, uncertain }.All(row =>
                !row.GetProperty("contained").GetBoolean() && row.GetProperty("exclusion").GetString() != null &&
                Candidates(row).All(Excluded)), "Suppress pairing for partial overlap or one extra tick of clock error");
            var drift = reference.DeepClone();
            var longer = Reading("pptCurrent", 2);
            longer["end"] = "2026-01-01T00:00:04.009Z";
            drift["readings"] = new JsonArray(longer);
            var shifted = Compare(drift).GetProperty("rows")[0];
            check(shifted.GetProperty("pmRequestMs").GetDouble() == 10 && shifted.GetProperty("pmUtcMs").GetDouble() == 20 &&
                !shifted.GetProperty("contained").GetBoolean() && Candidates(shifted).All(Excluded),
                "A 7 ms observation with ±2 ms uncertainty exceeds the 10 ms monotonic request despite 20 ms UTC coverage");
            var shortUtc = Adjust(r =>
            {
                r["frameIndex"] = 3;
                r["start"] = "2026-01-01T00:00:06.0002Z";
                r["end"] = "2026-01-01T00:00:06.0008Z";
                r["timingUncertaintyMs"] = 0;
            });
            check(shortUtc.GetProperty("marginMs").GetDouble() == 9 && Candidates(shortUtc).All(Excluded),
                "A compressed UTC span cannot make a short direct observation look synchronized");

            var instrument = reference.DeepClone();
            instrument["sourceKind"] = "externalInstrument";
            instrument["readings"] = new JsonArray(Reading("socketPower"), Reading("socMeasuredVoltage"),
                Reading("miscPower"), Reading("vddCurrent"));
            check(Compare(instrument).GetProperty("rows").GetArrayLength() == 4,
                "Allow declared physical socket and rail observations from instruments");

            void Invalid(Action<JsonNode> change, string reason)
            {
                var copy = reference.DeepClone();
                change(copy);
                try { Compare(copy); }
                catch (InvalidDataException) { check(true, reason); return; }
                throw new InvalidOperationException("Accepted invalid probe reference: " + reason);
            }
            void BadRow(Action<JsonNode> change, string reason) => Invalid(r => change(r["readings"]![0]!), reason);
            Invalid(r => r["probeSha256"] = new string('A', 64), "Require the exact original probe");
            Invalid(r => r["disabledMask"] = 3, "Reject a different valid slot mask");
            Invalid(r => r["basis"] = "", "Require a stated basis");
            Invalid(r => r["sourceKind"] = "pmTable", "Reject same-table evidence");
            Invalid(r => r["sourceKind"] = "externalInstrument", "A physical meter cannot declare PPT");
            Invalid(r => { r["sourceKind"] = "externalInstrument"; r["readings"] = new JsonArray(Reading("vddRequestVoltage")); },
                "An instrument cannot read a requested voltage");
            Invalid(r => r["readings"]!.AsArray().Add(Reading("pptCurrent")), "Reject duplicate quantity on a frame");
            BadRow(r => r["frameIndex"] = 1, "Reject an observation paired to the wrong frame");
            BadRow(r => r["frameIndex"] = 16, "Reject an out-of-range frame");
            BadRow(r => r["quantity"] = "packagePower", "Package power is not a socket observation");
            BadRow(r => r["unit"] = "%", "Reject gauge percentages");
            BadRow(r => r["uncertainty"] = 0, "Require positive measurement uncertainty");
            BadRow(r => r["timingUncertaintyMs"] = -0.1, "Reject negative clock uncertainty");
            BadRow(r => r["windowKind"] = "unknown", "Require a known sampling mode");
            BadRow(r => r["start"] = "2026-01-01T00:00:00.002", "Require the time zone");
            BadRow(r => r["end"] = "2026-01-01T00:00:00.002Z", "Reject zero-duration measurements");
            BadRow(r => r["end"] = "2026-01-01T00:00:02.001Z", "Reject a measurement spanning two requests");
            BadRow(r => r["end"] = "2026-01-01T00:00:01.9980001Z", "Clock error alone can cross into the next request");
        }
        finally { File.Delete(path); }
    }
}
