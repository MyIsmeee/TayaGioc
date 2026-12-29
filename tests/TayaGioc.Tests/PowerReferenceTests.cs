using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerReferenceTests
{
    public static void Run(Action<bool, string> check)
    {
        string folder = Directory.CreateTempSubdirectory("TayaGioc-power-").FullName;
        try
        {
            string report = Path.Combine(folder, "verification.json"), snapshot = Path.Combine(folder, "snapshot.json");
            string reference = Path.Combine(folder, "reference.json");
            var map = Enumerable.Range(0, 6).Select(i => new CpuCoreMap(0, i, [i, i + 6],
                [(uint)(2 * i), (uint)(2 * i + 1)], i, 0)).ToArray();
            var machine = new Snapshot("2025-03-02T01:02:00Z", "AMD Ryzen 5 9600X", "AM5", 6, 12,
                "Synthetic Board", "Test BIOS", "Test OS", "", map.Select(m => new CoreRow(0, m.WindowsCore,
                    m.Logical, 0)).ToArray(), [], 1, "", null, null, []);
            File.WriteAllText(snapshot, SnapshotCodec.Serialize(machine), Encoding.UTF8);
            var prefix = new float[SmuLayout.PrefixBytes / sizeof(float)];
            Array.Fill(prefix, 1.25f);
            prefix[2] = 100;
            prefix[3] = 40;
            prefix[7] = 0;
            prefix[64] = float.NaN;
            var layout = new SmuLayout(0xC0, [0, 1, 2, 3, 4, 5], 3000)
            {
                PowerCandidates = SmuPower.Decode(SmuLayout.TableVersion, prefix)
            };
            var data = JsonSerializer.SerializeToNode(new
            {
                machine.CpuName, machine.PhysicalCores, machine.LogicalCount, Dimms = 0, machine.PowerPlans,
                monitoring = new
                {
                    CpuDetails = new CpuDetails(new("AuthenticAMD", 0x1A, 0x44, 0), [], [], map),
                    Platform = new
                    {
                        SmuVersion = 123u, SmuLayout.TableVersion, Layout = layout,
                        SmuSlots = map.ToDictionary(m => m.WindowsCore, m => m.WindowsCore),
                        SmuQueryStart = "2025-03-02T09:02:03.001+08:00", SmuQueryEnd = "2025-03-02T09:02:03.006+08:00",
                        Time = "2025-03-02T09:02:03.008+08:00"
                    }
                }
            })!;
            var platform = data["monitoring"]!["Platform"]!;
            var cells = platform["Layout"]!["PowerCandidates"]!["Cells"]!;
            cells[1]!["Value"] = 99;
            cells[6]!["Value"] = 10;
            File.WriteAllText(report, data.ToJsonString(), Encoding.UTF8);

            object Template() => PowerReference.Template(report, snapshot);
            var draft = JsonSerializer.SerializeToNode(Template())!;
            var readings = draft["readings"]!.AsArray();
            static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            check(draft["snapshotSha256"]!.GetValue<string>() == Digest(snapshot) &&
                draft["verificationSha256"]!.GetValue<string>() == Digest(report) &&
                draft["smuVersion"]!.GetValue<string>() == "0x0000007B" &&
                new[] { "sourceKind", "source", "basis", "start", "end" }.All(key => draft[key]!.GetValue<string>() == "") &&
                readings.Count == 18 && readings.All(r => r!["value"] == null && r["uncertainty"] == null),
                "Bind raw files including BOM and never seed evidence from the PM candidates");

            object Compare() => PowerReference.Compare(report, snapshot, reference);
            void Reject(Func<object> read, string reason)
            {
                try { read(); }
                catch (InvalidDataException) { check(true, reason); return; }
                throw new InvalidOperationException("Accepted invalid power reference: " + reason);
            }
            File.WriteAllText(reference, draft.ToJsonString());
            Reject(Compare, "An unfilled reference template is not a reading");
            draft["sourceKind"] = "documentedReadback";
            draft["source"] = "Synthetic reader v1";
            draft["basis"] = "Synthetic test path";
            draft["start"] = "2025-03-02T01:02:03.001Z";
            draft["end"] = "2025-03-02T01:02:03.006Z";
            foreach (var row in readings)
            {
                row!["value"] = row["unit"]!.GetValue<string>() == "V" ? 1.2 : 39;
                row["uncertainty"] = 0.01;
            }
            File.WriteAllText(reference, draft.ToJsonString());
            var output = JsonSerializer.SerializeToElement(Compare());
            check(draft["snapshotBinding"]!.GetValue<string>() == "legacyTimeAndFields" &&
                output.GetProperty("snapshotBinding").GetString() == "legacyTimeAndFields",
                "Explicitly distinguish legacy time and field checks from report digests");
            var rows = output.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("index").GetInt32());
            check(rows.Count == 19 && rows[3].GetProperty("candidateMinusReference").GetDouble() == 1 &&
                rows[7].GetProperty("candidateMinusReference").GetDouble() == -39 &&
                rows[64].GetProperty("candidateMinusReference").ValueKind == JsonValueKind.Null &&
                rows[64].GetProperty("reason").GetString() != null && output.GetProperty("referenceMs").GetDouble() == 5,
                "One PPT reading covers both candidates across UTC offsets, preserving raw zero and invalid words");
            check(rows[9].GetProperty("quantity").GetString() == "tdcCurrent" &&
                rows[58].GetProperty("quantity").GetString() == "miscRequestVoltage" &&
                rows[54].GetProperty("quantity").GetString() == "socMeasuredVoltage" &&
                rows[52].GetProperty("unit").GetString() == "°C", "Keep rail, request, measurement and temperature distinct");
            check(rows[64].GetProperty("withinDeclaredUncertainty").ValueKind == JsonValueKind.Null &&
                output.GetProperty("pptComparison").GetString()!.Contains("均超出"),
                "Missing candidate has no agreement result and two mismatches do not nominate a winner");
            foreach (var (value, error, expected) in new[] { (39d, 1d, "仅 d[3]"), (0d, 0.25, "仅 d[7]"), (20d, 20d, "无法区分") })
            {
                var pair = draft.DeepClone();
                pair["readings"]![1]!["value"] = value;
                pair["readings"]![1]!["uncertainty"] = error;
                File.WriteAllText(reference, pair.ToJsonString());
                check(JsonSerializer.SerializeToElement(Compare()).GetProperty("pptComparison").GetString()!.Contains(expected),
                    "Apply the same inclusive uncertainty to both raw PPT candidates");
            }

            void Invalid(Action<JsonNode> change, string reason)
            {
                var copy = draft.DeepClone();
                change(copy);
                File.WriteAllText(reference, copy.ToJsonString());
                Reject(Compare, reason);
            }
            foreach (string field in new[] { "snapshotSha256", "verificationSha256", "cpuName", "board", "bios",
                "smuVersion", "tableVersion", "basis", "source" })
                Invalid(d => d[field] = "", "Reject a missing or mismatched " + field);
            foreach (string source in new[] { "unknown", "pmTable", "externalInstrument" })
                Invalid(d => d["sourceKind"] = source, "Reject incompatible PPT source " + source);
            Invalid(d => d["snapshotBinding"] = "reportDigest", "A legacy report cannot claim digest binding");
            Invalid(d => d["readings"]![0]!["quantity"] = "packagePower", "Package watts cannot supply PPT");
            Invalid(d => d["readings"]![1]!["unit"] = "%", "A gauge percentage is not a current value");
            Invalid(d => d["readings"]![1]!["uncertainty"] = 0, "Require an explicit positive absolute error");
            foreach (var (unit, min, max) in new[] { ("W", 0d, 2000d), ("A", 0d, 2000d),
                ("V", 0d, 2.5d), ("°C", -50d, 200d) })
            {
                JsonNode First(JsonNode node) => node["readings"]!.AsArray().First(r => r!["unit"]!.GetValue<string>() == unit)!;
                Invalid(d => First(d)["value"] = min - 0.01, $"Reject low {unit} values");
                Invalid(d => First(d)["value"] = unit == "V" ? 1025 : max + 0.01, $"Reject high {unit} values");
                Invalid(d => First(d)["uncertainty"] = max - min + 0.01, $"Reject absolute errors above the {unit} span");
                var bounds = draft.DeepClone();
                var selected = bounds["readings"]!.AsArray().Where(r => r!["unit"]!.GetValue<string>() == unit).ToArray();
                selected[0]!["value"] = min;
                selected[1]!["value"] = max;
                selected[0]!["uncertainty"] = max - min;
                File.WriteAllText(reference, bounds.ToJsonString());
                check(JsonSerializer.SerializeToElement(Compare()).GetProperty("rows").GetArrayLength() == 19,
                    $"Accept inclusive {unit} bounds and full-span absolute error");
            }
            Invalid(d => d["readings"]![0]!["quantity"] = "pptCurrent", "Reject duplicate physical quantities");
            Invalid(d => d["start"] = "2025-03-02T01:02:03.0009999Z", "Reject even partial overlap outside the query");
            Invalid(d => d["end"] = "2025-03-02T01:02:03.007Z", "Platform completion is not the SMU end");
            Invalid(d => d["end"] = "2025-03-02T01:02:03.003", "Require explicit time zone");
            Invalid(d => d["end"] = d["start"]!.DeepClone(), "Reject empty measurement intervals");
            File.WriteAllText(reference, draft.ToJsonString().Insert(1, "\"schemaVersion\":1,"));
            Reject(Compare, "Reject duplicate keys");
            File.WriteAllBytes(reference, [0xFF, 0xFE]);
            Reject(Compare, "Reject invalid UTF-8");
            File.WriteAllBytes(reference, new byte[32 * 1024 + 1]);
            Reject(Compare, "Bound external evidence size");

            draft["sourceKind"] = "externalInstrument";
            draft["readings"] = new JsonArray(readings.Single(r =>
                r!["quantity"]!.GetValue<string>() == "socMeasuredVoltage")!.DeepClone());
            File.WriteAllText(reference, draft.ToJsonString());
            check(JsonSerializer.SerializeToElement(Compare()).GetProperty("rows")[0].GetProperty("index").GetInt32() == 54,
                "Accept a single direct rail measurement without inventing the other rows");
            File.AppendAllText(report, " ");
            Reject(Compare, "Binding includes source whitespace");
            void SaveSnapshot(string time) =>
                File.WriteAllText(snapshot, SnapshotCodec.Serialize(machine with { CapturedOn = time }), Encoding.UTF8);
            SaveSnapshot("2025-03-02T01:00:03.001Z");
            check(JsonSerializer.SerializeToElement(Template()).GetProperty("snapshotBinding").GetString() == "legacyTimeAndFields",
                "Accept a legacy snapshot exactly 120 seconds before the query");
            SaveSnapshot("2025-03-02T01:00:03.0009999Z");
            Reject(Template, "Reject an older legacy snapshot even when hardware fields agree");
            SaveSnapshot("2025-03-02T01:02:03.0010001Z");
            Reject(Template, "Reject a snapshot captured after the query started");
            SaveSnapshot(machine.CapturedOn);
            data["SnapshotSha256"] = null;
            File.WriteAllText(report, data.ToJsonString());
            Reject(Template, "An explicit null digest cannot fall back to legacy matching");
            data["SnapshotSha256"] = new string('A', 64);
            File.WriteAllText(report, data.ToJsonString());
            Reject(Template, "A wrong report digest cannot fall back to legacy matching");
            data["SnapshotSha256"] = Digest(snapshot);
            File.WriteAllText(report, data.ToJsonString());
            draft["verificationSha256"] = Digest(report);
            draft["snapshotBinding"] = "reportDigest";
            File.WriteAllText(reference, draft.ToJsonString());
            check(JsonSerializer.SerializeToElement(Template()).GetProperty("snapshotBinding").GetString() == "reportDigest" &&
                JsonSerializer.SerializeToElement(Compare()).GetProperty("snapshotBinding").GetString() == "reportDigest",
                "Matching report digest binds the original snapshot for both template and comparison");
            platform["TableVersion"] = 1;
            File.WriteAllText(report, data.ToJsonString());
            Reject(Template, "Do not assign offsets to a different table");
            platform["TableVersion"] = SmuLayout.TableVersion;
            platform["SmuSlots"]!["0"] = 5;
            File.WriteAllText(report, data.ToJsonString());
            Reject(Template, "Reject disagreement between the report slot map and the derived order");
            platform["SmuSlots"]!["0"] = 0;
            cells[0]!.AsObject().Remove("RawBits");
            File.WriteAllText(report, data.ToJsonString());
            Reject(Template, "Never substitute cached values for a missing raw word");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
