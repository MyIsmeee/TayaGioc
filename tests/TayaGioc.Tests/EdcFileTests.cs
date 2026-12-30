using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class EdcFileTests
{
    public static (string Probe, string Edc) Sample(string folder, int group, bool idealPeak = false, bool unmatched = false)
    {
        int[] lags = [2400, 300, 1900, 800, 300, 2400, 800, 1900];
        string[] orders = ["SCDR", "CRSD", "CRSD", "SCDR", "DSRC", "RDCS", "RDCS", "DSRC"];
        int lagMs = lags[group];
        long originTick = 1000 + group * 30000L;
        var probe = PowerProbeFileTests.Sample(true);
        List<object> pulses = [], slots = [], extra = [];
        string[] previous = Enumerable.Repeat("0x3F800000", 334).ToArray();
        ulong Raw(long tick)
        {
            // Leave room for all four pulse increments before the next independent group.
            ulong total = 0x1234_5678_0000_0001UL + (ulong)tick * 2048 + (ulong)group * 12_000_000;
            if (!idealPeak) return total;
            // Integrate a rectangular load exactly, including intervals that skip the midpoint.
            for (int arm = 0; arm < 4; arm++)
            {
                long rise = originTick + (5 + arm * 4) * 1600 - lagMs - 500;
                ulong rate = unmatched && orders[group][arm] == 'S' ? 8192UL : 4096UL;
                total += (ulong)Math.Clamp(tick - rise, 0, 500) * rate;
            }
            return total;
        }
        string Hex(long tick) => $"0x{Raw(tick):X16}";
        long previousPost = 0;
        for (int i = 0; i < 18; i++)
        {
            long q = originTick + 1600 * i, first = q - 240, finish = q + 3, last = q + 240;
            int role = i < 2 ? -1 : (i - 2) % 4;
            string kind = role == -1 ? "B" : orders[group][(i - 2) / 4].ToString();
            if (role == 3)
            {
                long fallTick = q - lagMs + 2, riseTick = q - lagMs - 500;
                pulses.Add(new
                {
                    group, kind, startTicks = new[] { riseTick, riseTick + 1 },
                    stopTicks = new[] { fallTick - 2, fallTick - 1 },
                    iterations = new[] { 16384, 16384 }, sums = new uint[] { 1847214081, 3255517186 },
                    riseTick, riseRaw = Hex(riseTick), fallTick, fallRaw = Hex(fallTick)
                });
            }
            bool skip = role == 2 && kind is "C" or "S";
            int? frame = skip ? null : extra.Count;
            string[]? prior = skip && kind == "S" ? null : previous, current = null;
            if (frame is int index)
            {
                var f = probe["Frames"]![index]!;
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
                var prefix = Enumerable.Repeat(1.25f, 334).ToArray();
                prefix[3] = prefix[26] = prefix[220] = prefix[277] = 31.25f;
                prefix[7] = 0;
                prefix[64] = 20 + i;
                prefix[278] = 32;
                if (idealPeak)
                {
                    prefix[0] = i + 1;
                    prefix[9] = prefix[26] = previousPost == 0 ? 31.25f :
                        (float)((Raw(q) - Raw(previousPost)) * 1000d / (65536 * (q - previousPost)));
                    prefix[64] = role switch
                    {
                        1 => lagMs switch { 300 => 20, 800 => 22, 1900 => 24, _ => 26 },
                        2 => lagMs > 1600 ? 50 : 20,
                        3 when kind == "S" && unmatched => 40,
                        3 when kind is "S" or "C" => 50,
                        3 => lagMs > 1600 ? 20 : 50,
                        _ => 20
                    };
                    previousPost = finish;
                }
                f["Evidence"] = JsonSerializer.SerializeToNode(SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, prefix));
                extra.Add(new { Index = index, D220 = BitConverter.SingleToUInt32Bits(prefix[220]),
                    D278 = BitConverter.SingleToUInt32Bits(prefix[278]) });
                current = previous = prefix.Select(x => $"0x{BitConverter.SingleToUInt32Bits(x):X8}").ToArray();
            }
            slots.Add(new { slot = i, kind, frame, first, pre = q, q, finish, post = finish, last,
                a = Hex(first), b = Hex(q), c = Hex(finish), d = Hex(last), prior, current,
                updateStart = skip ? (long?)null : q + 1, updateEnd = skip ? (long?)null : q + 2 });
        }
        probe["ExtraWords"] = JsonSerializer.SerializeToNode(extra);
        probe["EmiFrames"] = new JsonArray();
        probe["EmiFailure"] = "模拟数据无 EMI 通道";
        string probePath = Path.Combine(folder, $"probe{group}.json"), edcPath = Path.Combine(folder, $"edc{group}.json");
        File.WriteAllText(probePath, probe.ToJsonString());
        File.WriteAllText(edcPath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, experimentId = "synthetic", workload = "Integer-LCG-v1 2 workers", workers = 2, group,
            probeSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(probePath))),
            tickFrequency = 1000, originTick, spacingMs = 1600, lagMs, pulses, slots
        }));
        return (probePath, edcPath);
    }

    public static void Run(Action<bool, string> check)
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            for (int group = 0; group < 8; group++)
            {
                var sample = Sample(folder, group);
                var run = EdcFile.Open(PowerProbeFile.Open(sample.Probe), sample.Edc);
                check(run.Group == group && run.Slots.Count == 18 && run.Pulses.Count == 4 &&
                    run.Slots.Count(x => x.Frame == null && x.Kind is "S" or "C") == 2 &&
                    run.Slots[0].PriorMatchesPrevious == null &&
                    run.Slots.Count(x => x.PriorMatchesPrevious == true) == 16,
                    $"Bind all EDC markers and compare prior copies in group {group}");
            }

            var (probePath, edcPath) = Sample(folder, 0);
            var probe = PowerProbeFile.Open(probePath);
            var original = JsonNode.Parse(File.ReadAllText(edcPath))!;
            void Reject(Action<JsonNode> change, string why, PowerProbeFile? source = null)
            {
                var data = original.DeepClone();
                if (source != null) data["probeSha256"] = source.Sha256;
                change(data);
                File.WriteAllText(edcPath, data.ToJsonString());
                try { EdcFile.Open(source ?? probe, edcPath); }
                catch (InvalidDataException) { check(true, why); return; }
                throw new InvalidOperationException("Accepted invalid EDC record: " + why);
            }
            static JsonNode Slot(JsonNode root, int i) => root["slots"]![i]!;
            static JsonNode Pulse(JsonNode root) => root["pulses"]![0]!;
            Reject(x => x["probeSha256"] = "other", "Bind exact probe bytes");
            Reject(x => x["workload"] = "other", "Reject an incompatible pulse workload");
            Reject(x => x["originTick"] = long.MaxValue, "Detect overflow in grid arithmetic");
            Reject(x => x["tickFrequency"] = 1001, "Share the probe clock");
            Reject(x => x["lagMs"] = 1900, "Require the assigned lag for the group");
            Reject(x => x["unexpected"] = 1, "Reject extra EDC root fields");
            Reject(x => x["slots"]!.AsArray().RemoveAt(17), "Require a complete grid");
            Reject(x => Slot(x, 0)["prior"] = null, "Even the first request has a prior copy");
            Reject(x => Slot(x, 1)["frame"] = 2, "Bind ordered actual frames");
            Reject(x => Slot(x, 2)["extra"] = true, "Reject extra EDC slot fields");
            Reject(x => Slot(x, 3)["kind"] = "C", "Keep each arm on its assigned slots");
            Reject(x => Slot(x, 4)["prior"] = Slot(x, 3)["current"]!.DeepClone(), "Shams have no copy");
            Reject(x => Slot(x, 4)["post"] = 7401, "Bracket the sham action with real counter times");
            Reject(x => Slot(x, 4)["q"] = 7411, "Enforce the ten millisecond action deadline");
            Reject(x => Slot(x, 4)["first"] = 7181, "Late outer sham counter");
            Reject(x => Slot(x, 8)["last"] = 14061, "Late outer cache counter");
            Reject(x => Slot(x, 4)["b"] = "0x0000000100000001", "Reject mirrored counters");
            Reject(x => Slot(x, 4)["a"] = Slot(x, 3)["a"]!.DeepClone(), "Reject a backward sham counter");
            Reject(x => Slot(x, 8)["prior"] = null, "Cache read must supply the physical copy");
            Reject(x => Slot(x, 8)["updateStart"] = 13801, "Cache reads must not include an update");
            Reject(x => Slot(x, 8)["current"] = Slot(x, 7)["current"]!.DeepClone(), "No transfer on cache reads");
            Reject(x => Slot(x, 12)["updateEnd"] = 20204, "Require the update within the PM callback");
            Reject(x => Slot(x, 12)["updateStart"] = null, "Both update times are required");
            Reject(x => Slot(x, 16)["prior"] = Slot(x, 16)["current"]!.DeepClone(), "Reject stale transfers");
            Reject(x => Slot(x, 16)["current"]![220] = "0x00000000", "Compare additional words exactly");
            Reject(x => Slot(x, 17)["current"]![64] = "0x00000000", "Compare EDC raw bits exactly");
            Reject(x => Slot(x, 17)["current"]!.AsArray().RemoveAt(333), "Check prefix length");
            Reject(x => Slot(x, 17)["current"]![333] = "0x0000000\0", "Forbid hidden NULs in hexadecimal words");
            Reject(x => Pulse(x)["startTicks"]![1] = 6111, "Reject late workers");
            Reject(x => Pulse(x)["iterations"]![0] = 32768, "Recheck the integer checksum");
            Reject(x => Pulse(x)["unexpected"] = false, "Reject extra pulse fields");
            Reject(x => Pulse(x)["riseTick"] = 6101, "Read the rise counter before both workers start");
            Reject(x => Pulse(x)["fallTick"] = 6600, "Read the fall counter after both workers stop");
            Reject(x => Pulse(x)["fallRaw"] = Pulse(x)["riseRaw"]!.DeepClone(), "Require positive pulse energy");

            var changed = original.DeepClone();
            Slot(changed, 8)["prior"]![333] = "0x80000000";
            File.WriteAllText(edcPath, changed.ToJsonString());
            var disturbed = EdcFile.Open(probe, edcPath);
            check(disturbed.Slots[8].PriorMatchesPrevious == false &&
                disturbed.Slots[9].PriorMatchesPrevious == true && disturbed.Slots[4].PriorMatchesPrevious == null,
                "Diagnose a changed prior, compare the next request to the previous refresh and leave shams unknown");

            var report = JsonNode.Parse(File.ReadAllText(probePath))!;
            PowerProbeFile WithEmi(long start)
            {
                var reading = new EmiReading(0, 0, 2, "OEM", "MODEL", 1, "RAPL_Package0_PKG", start, start + 1, 1, 1);
                report["EmiFrames"] = JsonSerializer.SerializeToNode(new[] { new EmiFrame(Guid.NewGuid(), 23, 1000, [reading]) });
                return PowerProbeFile.Parse(JsonSerializer.SerializeToUtf8Bytes(report));
            }
            Reject(_ => { }, "Require EMI after the scheduled delay", WithEmi(1099));
            Reject(_ => { }, "Keep EMI within the slot", WithEmi(1240));
            var partial = WithEmi(1100);
            original["probeSha256"] = partial.Sha256;
            File.WriteAllText(edcPath, original.ToJsonString());
            check(EdcFile.Open(partial, edcPath).Probe.EmiFrames.Count == 1, "Keep partial EMI with a failure reason");
        }
        finally { Directory.Delete(folder, true); }
    }
}
