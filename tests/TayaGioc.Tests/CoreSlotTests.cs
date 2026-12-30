using System.Text.Json;
using TayaGioc.Core;

internal static class CoreSlotTests
{
    public static void Run(Action<bool, string> check)
    {
        var sample = Sample();
        var report = CoreSlots.Analyze(sample);
        check(report is { Windows.Length: 32, Training.Used: 16, Check.Used: 16, CacheMismatches: 0,
            Low: null, High: null, Sources.Length: 6 } && report.Windows.All(w => w.PriorMatchesPrevious == true),
            "First natural copy is the baseline, then 32 windows in equal halves");
        check(report.All.Direct is { BestSlots: [1, 2, 3, 4, 5, 6], Ties: 1, Fixed.Mae: < 1e-12,
            RunnerUpMae: > .3, TrainingWins: true } direct &&
            direct.ByCore.All(c => c.BestSlot == c.Core + 1 && c.MaeBySlot.Length == 6),
            "Use EMI names, not device order, for unrestricted and one-to-one comparisons");
        check(report.All is { Improved: 0, Worsened: 192, WorstRegression.Core: 5 } &&
            Math.Abs(report.All.Scaled!.Fixed.Mae - 3.5 * (1 - .98304)) < 1e-12,
            "Fixed-order scale comparisons retain counterexamples");
        check(report.Windows[0].Channels[0] is { Core: 0, Slot: 1, Index: 302, DeltaPWh: 350_000_000,
            Delta100ns: 12_600_000, HostMs: 1260, DeviceMs: 1260, DelayMs: 100 },
            "Retain measurement time, device deltas and delay from PM end");

        static void Set(uint[] buffer, int slot, float x) => buffer[301 + slot] = BitConverter.SingleToUInt32Bits(x);
        var midpoint = Sample();
        foreach (var (i, r) in midpoint.Rounds.Index())
        {
            Set(r.Copy.Current, 2, 0);
            r.Frame.Readings[0] = r.Frame.Readings[0] with
            {
                Time100ns = 100_000_000UL + (ulong)i * 11_999_925UL,
                EnergyPWh = (ulong)i * 330_504_601UL
            };
        }
        check(CoreSlots.Analyze(midpoint).All is { Improved: 0, Unchanged: 64, Worsened: 128 },
            "Exactly 0.99152 W lies halfway between 1 and 0.98304, and scaling zero never changes an error");
        var endpoint = midpoint.Rounds[1].Frame.Readings;
        endpoint[0] = endpoint[0] with { EnergyPWh = endpoint[0].EnergyPWh + 1UL };
        check(CoreSlots.Analyze(midpoint).All is { Improved: 1, Unchanged: 62, Worsened: 129 },
            "One pWh on either side of the midpoint separates the adjacent intervals without an epsilon");
        var tied = Sample();
        foreach (var r in tied.Rounds)
            for (int slot = 1; slot <= 6; slot++) Set(r.Copy.Current, slot, 10 + slot);
        var plateau = CoreSlots.Analyze(tied);
        check(plateau.All.Direct is { Ties: 720, BestSlots.Length: 0, RunnerUpSlots.Length: 0 } &&
            plateau.Check.Direct?.TrainingWins == null, "Exact MAE cancellation with distinct columns is ambiguous");
        var scaled = Sample();
        foreach (var r in scaled.Rounds)
            for (int slot = 1; slot <= 6; slot++) Set(r.Copy.Current, slot, (float)(slot / .98304));
        check(CoreSlots.Analyze(scaled).All is { Improved: 192, Worsened: 0, WorstRegression: null,
            Scaled.Fixed.MaximumAbsolute: < .000001 }, "Scale the PM number only, leaving EMI units unchanged");

        var trial = CoreTrialTests.Sample();
        uint[] previous = trial.Pulses[0].Low.Prior;
        foreach (var p in trial.Pulses)
        foreach (var copy in new[] { p.Low, p.High })
        {
            previous.CopyTo(copy.Prior, 0);
            int target = p.Logical / 2;
            if (p.Round < 2 && target < 2) target ^= 1;
            for (int c = 0; c < 6; c++) Set(copy.Current, 1 + c, copy == p.High && c == target ? 10 : 1);
            previous = copy.Current;
        }
        var mixed = CoreSlots.Analyze(trial);
        check(mixed is { Low.Used: 36, High.Used: 36, Training.Used: 48, Check.Used: 24, CacheMismatches: 0 } &&
            mixed.Windows[0].PriorMatchesPrevious == null && mixed.Splits.Select(s => s.Used).SequenceEqual([24,12,24,12]),
            "Keep the first low reading without inventing a predecessor, and partition before filtering");
        check(mixed.Training.Direct is { BestSlots: [2, 1, 3, 4, 5, 6], BestMae: < .000001 } &&
            mixed.Check.Direct is { BestSlots: [1, 2, 3, 4, 5, 6], TrainingSlots: [2, 1, 3, 4, 5, 6],
                TrainingMae: > .49 and < .51, TrainingWins: false } && mixed.Low!.Direct!.Ties == 720,
            "Do not reselect the training order on a contrary third round or use the LP to break ties");
        var absent = CoreSlots.Analyze(CoreTrialTests.Sample());
        check(absent.All is { Used: 0, Omitted: 72, Direct: null, Scaled: null } &&
            absent.Windows.All(w => w.Reason != null), "All-zero blocks supply no slot evidence");

        var one = sample.Rounds[1];
        CoreSlotCapture Change(CoreSlotRound r) => sample with { Rounds = [sample.Rounds[0], r, .. sample.Rounds[2..]] };
        var stale = CoreSlots.Analyze(Change(one with { Copy = one.Copy with
        {
            Prior = [123u, .. one.Copy.Prior[1..]]
        } }));
        check(stale is { CacheMismatches: 1, All.Used: 31, Training.Used: 15, Check.Used: 16 } &&
            stale.Windows[0].Reason != null, "Cache mismatch omits that window without repartitioning the run");
        var invalid = Sample();
        Set(invalid.Rounds[1].Copy.Current, 0, 2);
        Set(invalid.Rounds[2].Copy.Current, 6, float.NaN);
        Set(invalid.Rounds[3].Copy.Current, 2, -1);
        var screened = CoreSlots.Analyze(invalid);
        check(screened.All.Used == 29 && screened.Windows[1].Channels[5] is { Raw: null, Reason: not null },
            "Invalid active or disabled lanes cannot enter any permutation");
        var missing = CoreSlots.Analyze(Change(one with { Frame = one.Frame with
        {
            Readings = one.Frame.Readings[1..]
        } }));
        check(missing.All.Omitted == 2 && missing.Windows[0].Reason != null && missing.Windows[1].Reason != null,
            "A missing shared endpoint invalidates both intervals without bridging");
        var skew = CoreSlots.Analyze(Change(one with { Frame = one.Frame with
        {
            Readings = one.Frame.Readings.Select(r => r with { Time100ns = r.Time100ns + 630001UL }).ToArray()
        } }));
        check(skew.All.Omitted == 2 && skew.Windows[0].Channels[2].Reason?.Contains("5%") == true,
            "Device duration over 5% from host duration stays visible without a vote");

        void Reject(Action read, string message)
        {
            try { read(); }
            catch (InvalidDataException) { check(true, message); return; }
            check(false, message);
        }
        void Bad(CoreSlotRound row, string message) => Reject(() => CoreSlots.Analyze(Change(row)), message);
        Reject(() => CoreSlots.Analyze(sample with { Rounds = sample.Rounds[..^1] }), "Require 33 rounds");
        Reject(() => CoreSlots.Analyze(sample with { TableVersion = 0x620205 }), "Reject dual CCD offsets");
        Reject(() => CoreSlots.Analyze(sample with { Signature = sample.Signature with { Stepping = 1 } }), "Require B0");
        Bad(null!, "Null round");
        Bad(one with { Copy = one.Copy with { Prior = one.Copy.Prior[..^1] } }, "Truncated prior");
        Bad(one with { Copy = one.Copy with { Current = one.Copy.Prior } }, "No PM update");
        Bad(one with { Copy = one.Copy with { Fuse = 0x24 } }, "Unknown disabled mask");
        Bad(one with { Copy = one.Copy with { Start = sample.Rounds[0].Copy.End + 9_999_999 } }, "Short request gap");
        Bad(one with { Frame = one.Frame with { Sequence = 3 } }, "Missing EMI sequence");
        Bad(one with { Frame = one.Frame with { SessionId = Guid.NewGuid() } }, "Mixed EMI session");
        Bad(one with { Frame = one.Frame with { Readings = one.Frame.Readings.Select(r =>
            r with { Revision = 4 }).ToArray() } }, "Channel identity drift");
        Bad(one with { Frame = one.Frame with { Readings = one.Frame.Readings.Select(r =>
            r with { StartQpc = one.Copy.End - 1 }).ToArray() } }, "EMI before update");
        Bad(one with { Frame = one.Frame with { Readings = one.Frame.Readings.Select(r =>
            r with { StartQpc = one.Copy.End + 5_000_001, EndQpc = one.Copy.End + 5_000_001 }).ToArray() } },
            "EMI after 500 ms");
        string path = Path.GetTempFileName();
        try
        {
            string json = JsonSerializer.Serialize(sample);
            File.WriteAllText(path, json);
            check(CoreSlots.Open(path) is { Sha256.Length: 64, All.Used: 32 }, "Read a complete natural capture");
            File.WriteAllText(path, json.Insert(1, "\"SchemaVersion\":1,"));
            Reject(() => CoreSlots.Open(path), "Duplicate property");
            File.WriteAllText(path, JsonSerializer.Serialize(report));
            Reject(() => CoreSlots.Open(path), "Do not import a derived slot report as raw evidence");
        }
        finally { File.Delete(path); }
    }

    private static CoreSlotCapture Sample()
    {
        var session = Guid.NewGuid();
        var rounds = new CoreSlotRound[33];
        uint[] previous = new uint[334];
        for (int i = 0; i < rounds.Length; i++)
        {
            long end = 100_000_000 + i * 12_600_000L;
            uint[] words = new uint[334];
            words[0] = (uint)i + 1;
            var reads = new EmiReading[6];
            for (int c = 0; c < 6; c++)
            {
                words[326 + c] = BitConverter.SingleToUInt32Bits(4);
                words[302 + c] = BitConverter.SingleToUInt32Bits(c + 1);
                reads[c] = new(5 - c, 0, 2, "AMD", "RAPL", 1, $"RAPL_Package0_Core{c}_CORE",
                    end + 1_000_000, end + 1_000_000, (ulong)(c + 1) * (ulong)i * 350_000_000UL, (ulong)end);
            }
            rounds[i] = new(new(end - 100, end, 1 << 22, 0x81, previous, words),
                new(session, i + 1, 10_000_000, reads));
            previous = words;
        }
        return new(1, "AMD Ryzen 5 9600X", new("AuthenticAMD", 0x1a, 0x44, 0),
            0x00625700, SmuLayout.TableVersion, 10_000_000, rounds);
    }
}
