using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerPhaseFileTests
{
    public static (string Probe, string Phase) Sample(string folder, int group)
    {
        (int, int)[] phases = [(30, 95), (70, 170), (95, 70), (170, 30), (30, 170), (70, 95), (170, 70), (95, 30)];
        string[] orders = ["ER ES LS LR", "ES LR ER LS", "LR LS ES ER", "LS ER LR ES"];
        var order = orders[group % 4].Split(' ');
        var probe = PowerProbeFileTests.Sample(true);
        long originTick = 1000 + group * 24000L;
        List<object> pulses = [], boundary = [], shams = [];
        void Pulse(string kind, int targetMs, long first, int duration)
        {
            long last = first + duration;
            pulses.Add(new
            {
                group, kind, targetMs, startTicks = new[] { first, first + 1 }, stopTicks = new[] { last, last + 1 },
                iterations = new[] { 16384, 16384 }, sums = new uint[] { 1847214081, 3255517186 }
            });
        }
        var (a, b) = phases[group];
        Pulse("P", a, originTick + 1200 - a, 2400);
        Pulse("P", b, originTick + 7200 - b, 2400);
        static ulong Raw(long tick) => 0x1234_5678_0000_0001UL + (ulong)tick * 1024;
        static string Hex(long tick) => $"0x{Raw(tick):X16}";
        int frame = 0;
        for (int slot = 0; slot < 18; slot++)
        {
            long q = originTick + slot * 1200, first = q - 240, finish = q + 1, last = q + 240;
            if (slot < 10)
            {
                foreach (int leadMs in new[] { 400, 320, 200, 160, 120, 100, 80, 60, 40, 20 })
                    boundary.Add(new { frame, leadMs, tick = q - leadMs, raw = Hex(q - leadMs) });
            }
            else if (slot % 2 == 0)
            {
                string kind = order[(slot - 10) / 2];
                Pulse(kind, 0, q - 850 + (kind[0] == 'L' ? 1200 : 0), 500);
                if (kind[1] == 'S')
                {
                    shams.Add(new { kind, first, pre = q, q, finish, post = finish, last,
                        a = Raw(first), b = Raw(q), c = Raw(finish), d = Raw(last) });
                    continue;
                }
            }
            var f = probe["Frames"]![frame++]!;
            var split = f["Split"]!;
            f["BeforeTick"] = first;
            f["PmStartTick"] = q;
            split["PreEndTick"] = q;
            f["PmEndTick"] = finish;
            split["PostStartTick"] = finish;
            f["AfterTick"] = last;
            f["PmStart"] = DateTimeOffset.UnixEpoch.AddMilliseconds(q);
            f["PmEnd"] = DateTimeOffset.UnixEpoch.AddMilliseconds(finish);
            f["BeforeRaw"] = Hex(first);
            split["PreEndRaw"] = Hex(q);
            split["PostStartRaw"] = Hex(finish);
            f["AfterRaw"] = Hex(last);
            f["Evidence"]!["Power"]!["Cells"]![6]!["RawBits"] = BitConverter.SingleToUInt32Bits(slot + 20);
        }
        string probePath = Path.Combine(folder, $"probe{group}.json"), phasePath = Path.Combine(folder, $"phase{group}.json");
        File.WriteAllText(probePath, probe.ToJsonString());
        File.WriteAllText(phasePath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, experimentId = "synthetic", workload = "Integer-LCG-v1 2 workers", workers = 2, group,
            probeSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(probePath))),
            tickFrequency = 1000, originTick, spacingMs = 1200, pulses, boundary, shams
        }));
        return (probePath, phasePath);
    }

    public static void Run(Action<bool, string> check)
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var (probe, phase) = Sample(folder, 0);
            var clean = JsonNode.Parse(File.ReadAllText(phase))!;
            var paths = new[] { probe, phase };
            check(PowerPhases.Analyze(paths) != null, "Read two phase transitions and four early/late peak arms");
            void Reject(Action<JsonNode> change, string why, string? expected = null)
            {
                var input = clean.DeepClone();
                change(input);
                File.WriteAllText(phase, input.ToJsonString());
                try { PowerPhases.Analyze(paths); }
                catch (InvalidDataException e) when (expected == null || e.Message.Contains(expected)) { check(true, why); return; }
                throw new InvalidOperationException("Accepted invalid phase file: " + why);
            }
            Reject(x => x["probeSha256"] = "other", "Require the exact probe bytes");
            Reject(x => x["originTick"] = long.MaxValue, "Reject a grid overflowing the signed clock");
            Reject(x => x["spacingMs"] = 1201, "Reject a different request grid");
            Reject(x => x["pulses"]![1]!["targetMs"] = 170, "Reject a target assigned to another group");
            Reject(x => x["pulses"]![0]!["startTicks"]![1] = 2181, "Reject a worker starting eleven ms late");
            Reject(x => x["pulses"]![3]!["iterations"]![1] = 32768, "Recompute the affine checksum after work changes");
            Reject(x => x["pulses"]![4]!["kind"] = "ES", "Keep each peak on its scheduled side of the marker");
            Reject(x => x["boundary"]![0]!["tick"] = 599, "Reject early boundary reads");
            Reject(x => x["boundary"]![65]!["tick"] = 8106, "Preserve count order around a 95 ms transition");
            Reject(x => x["boundary"]![1]!["raw"] = "0x1234567800000001", "Reject backward short counters");
            Reject(x => x["boundary"]![2]!["leadMs"] = 240, "Use the probe itself for the 240 ms count");
            Reject(x => x["boundary"]!.AsArray().RemoveAt(99), "Require all one hundred auxiliary readings");
            Reject(x => x["shams"]![0]!["c"] = 0, "Never accept missing intermediate counters");
            Reject(x => x["shams"]![0]!["q"] = 15411, "Reject a late sham marker");
            Reject(x => x["shams"]![1]!["unexpected"] = true, "Reject unexpected sham fields");
            Reject(x =>
            {
                // A jump only inside ES: preserve all split deltas, every later interval and the file binding.
                const ulong jump = 66_000_000;
                var shams = x["shams"]!;
                foreach (string key in new[] { "a", "b", "c", "d" })
                {
                    if (key is "c" or "d") shams[0]![key] = shams[0]![key]!.GetValue<ulong>() + jump;
                    shams[1]![key] = shams[1]![key]!.GetValue<ulong>() + jump;
                }
                var report = JsonNode.Parse(File.ReadAllText(probe))!;
                foreach (var frame in report["Frames"]!.AsArray().Skip(12))
                {
                    foreach (string key in new[] { "BeforeRaw", "AfterRaw", "PreEndRaw", "PostStartRaw" })
                    {
                        var node = key is "BeforeRaw" or "AfterRaw" ? frame! : frame!["Split"]!;
                        ulong raw = Convert.ToUInt64(node[key]!.GetValue<string>(), 16);
                        node[key] = $"0x{raw + jump:X16}";
                    }
                }
                File.WriteAllText(probe, report.ToJsonString());
                x["probeSha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(probe)));
            }, "Reject an impossible full sham interval despite valid halves", "空读整段");
        }
        finally { Directory.Delete(folder, true); }
    }
}
