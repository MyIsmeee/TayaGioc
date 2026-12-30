using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerProbeFileTests
{
    internal static JsonNode Sample(bool split = false)
    {
        var prefix = new float[SmuLayout.PrefixBytes / sizeof(float)];
        Array.Fill(prefix, 1.25f);
        prefix[3] = 40;
        prefix[7] = 0;
        prefix[26] = 41;
        prefix[277] = 42;
        prefix[64] = float.NaN;
        var evidence = SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, prefix);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        const ulong unit = 0x1000;
        var frames = Enumerable.Range(0, PowerProbeSeries.Limit).Select(i =>
        {
            long tick = 300 + 2000 * i;
            var time = start.AddSeconds(2 * i);
            ulong count = 0x1234_5678_0000_0001UL + 131072UL * (ulong)i;
            return new PowerProbeFrame(i, tick - 200, tick, tick + 10, tick + 210, time, time.AddMilliseconds(10),
                $"0x{count:X16}", $"0x{count + 65536:X16}", CcxEnergy.Measure(unit, count, count + 65536, 410),
                evidence, null)
            {
                Split = split ? PowerProbeSplit.Measure(unit, count, count + 32768, count + 32768, count + 65536,
                    tick - 200, tick, tick + 10, tick + 210, 1000) : null
            };
        });
        return JsonSerializer.SerializeToNode(new
        {
            ReportType = "TayaGioc.PowerProbe", SchemaVersion = split ? 2 : 1, Complete = true, CpuName = "AMD Ryzen 5 9600X",
            Signature = new CpuSignature("AuthenticAMD", 0x1A, 0x44, 0), SmuVersion = 0x00620102u,
            SmuLayout.TableVersion, DisabledMask = 0xC0, UnitRaw = $"0x{unit:X16}", TickFrequency = 1000,
            Frames = frames, StopReason = (string?)null
        })!;
    }

    public static void Run(Action<bool, string> check)
    {
        string path = Path.GetTempFileName();
        try
        {
            var report = Sample();
            var frame = report["Frames"]![0]!;
            var evidence = frame["Evidence"]!;
            frame["Energy"]!["AverageWatts"] = 999;
            frame["PmEnd"] = "2026-01-01T08:00:00.010+08:00";
            evidence["Power"]!["Cells"]![1]!["Value"] = 999;
            evidence["Cells"]![6]!["Value"] = 999;
            evidence["D26Minus277"] = 999;
            File.WriteAllText(path, report.ToJsonString(), Encoding.UTF8);
            var file = PowerProbeFile.Open(path);
            var first = file.Frames[0];
            var decoded = first.Evidence!;
            check(file.Sha256 == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) &&
                file.Frames.Count == 16 && file.TickFrequency == 1000 && file.DisabledMask == 0xC0 &&
                (first.PmEnd - first.PmStart).TotalMilliseconds == 10,
                "Bind probe bytes including BOM and parse explicit UTC offsets");
            check(first.Energy is { Joules: 1, DeltaCounts: 65536 } && first.Energy.AverageWatts == 1000d / 410 &&
                decoded.D3Minus26 == -1 && decoded.D26Minus277 == -1 && decoded.Power.Cells[2].Value == 0 &&
                decoded.Power.Cells[6] is { Value: null, Reason: not null },
                "Rebuild interval energy and PM evidence from original words, ignoring cached values");

            void Reject(string why)
            {
                try { PowerProbeFile.Open(path); }
                catch (InvalidDataException) { check(true, why); return; }
                throw new InvalidOperationException("Accepted invalid probe: " + why);
            }
            void Invalid(Action<JsonNode> change, string why)
            {
                var copy = report.DeepClone();
                change(copy);
                File.WriteAllText(path, copy.ToJsonString());
                Reject(why);
            }
            void BadFrame(Action<JsonNode> change, string why) =>
                Invalid(r => change(r["Frames"]![1]!), why);

            Invalid(r => r["ReportType"] = "other", "Require a power probe");
            Invalid(r => r["SchemaVersion"] = 3, "Reject unknown probe schema");
            Invalid(r => r["SchemaVersion"] = 2, "Require split words on every v2 frame");
            Invalid(r => r["Complete"] = false, "Reject incomplete probe");
            Invalid(r => r["Frames"]!.AsArray().RemoveAt(15), "Recount frames despite completion flag");
            Invalid(r => r["CpuName"] = "AMD Ryzen 7", "Require the exact SKU");
            Invalid(r => r["Signature"]!.AsObject().Remove("Stepping"), "Never assume B0 for an absent stepping");
            Invalid(r => r["SmuVersion"] = 1, "Require Granite Ridge firmware");
            Invalid(r => r["TableVersion"] = 1, "Reject wrong PM table version");
            Invalid(r => r["DisabledMask"] = 0, "Require exactly six active slots");
            Invalid(r => r["TickFrequency"] = 0, "Reject nonpositive clock frequency");
            Invalid(r => r["UnitRaw"] = "0x0000000000000000", "Recheck the energy unit exponent");
            BadFrame(f => f["Index"] = 2, "Require ordered frame indices");
            BadFrame(f => f["PmStart"] = "2026-01-01T00:00:02", "Require an explicit time zone");
            BadFrame(f => f["PmStart"] = "2026-01-01T00:00:00Z", "Reject UTC rollback between requests");
            BadFrame(f => f["PmEndTick"] = 2299, "Reject negative request duration");
            BadFrame(f => { f["BeforeTick"] = 1109; f["PmStartTick"] = 1309; f["PmEndTick"] = 1319; f["AfterTick"] = 1519; },
                "Reject a 999 ms end-to-start gap between requests");
            BadFrame(f => f["AfterRaw"] = "0x0000000000000001", "Reject backwards counters in a window");
            BadFrame(f => f["BeforeRaw"] = "0x123456780000FFFF", "Reject counter rollback between valid intervals");
            BadFrame(f => f["BeforeRaw"] = "0x1234", "Require full-width counter words");
            BadFrame(f => f["Evidence"]!["Cells"]![6]!.AsObject().Remove("RawBits"), "Never fill missing PM words");
            BadFrame(f => f["Evidence"]!["Power"]!["Cells"]![1]!["Index"] = 2, "Reject duplicate candidate offsets");
            BadFrame(f => f["Evidence"]!["Cells"]!.AsArray().RemoveAt(10), "Require all supplemental offsets");
            File.WriteAllText(path, report.ToJsonString().Insert(1, "\"Complete\":true,"));
            Reject("Reject duplicate JSON fields");
            File.WriteAllBytes(path, [0xFF]);
            Reject("Require UTF-8");
            File.WriteAllBytes(path, new byte[1024 * 1024 + 1]);
            Reject("Bound probe file size");

            report = Sample(split: true);
            report["Frames"]![1]!["Split"]!["BeforeRequest"]!["Joules"] = 999;
            File.WriteAllText(path, report.ToJsonString());
            check(PowerProbeFile.Open(path).Frames.All(f => f.Split is
                { BeforeRequest.Joules: 0.5, AfterRequest.Joules: 0.5 }),
                "Rebuild both windows and allow equal counters across the excluded request");
            Invalid(r => r["SchemaVersion"] = 1, "Reject a split report relabelled as v1");
            BadFrame(f => f["Split"] = null, "Never mix bracket-only and split frames");
            BadFrame(f => f["Split"]!["PreEndTick"] = 2301, "First window cannot include the request");
            BadFrame(f => f["Split"]!["PostStartTick"] = 2309, "Second window cannot include the request");
            BadFrame(f => f["Split"]!["PreEndTick"] = 2199, "Recheck minimum duration on each window");
            BadFrame(f => f["Split"]!["PostStartRaw"] = "0x1234567800028000",
                "Reject counter rollback across the excluded request even when each window is valid");
            BadFrame(f => f["Split"]!["PostStartRaw"] = f["AfterRaw"]!.DeepClone(),
                "A non-increasing second window cannot supply a valid energy difference");
        }
        finally { File.Delete(path); }
    }
}
