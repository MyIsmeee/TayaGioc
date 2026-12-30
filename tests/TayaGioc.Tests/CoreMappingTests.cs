using TayaGioc.Core;

static class CoreMappingTests
{
    public static void Run(Action<bool, string> check)
    {
        var sample = CoreTrialTests.Sample();
        CoreTrial Change(Func<CorePulse, CorePulse> edit) =>
            sample with { Pulses = sample.Pulses.Select(edit).ToArray() };
        CoreTrial First(Func<CorePulse, CorePulse> edit) =>
            sample with { Pulses = [edit(sample.Pulses[0]), .. sample.Pulses[1..]] };
        void Reject(CoreTrial trial, string reason)
        {
            try { CoreMapping.Analyze(trial); }
            catch (InvalidDataException) { check(true, reason); return; }
            check(false, reason);
        }

        var report = CoreMapping.Analyze(sample);
        check(report is { DisabledMask: 0x81, Cores.Length: 6, Pulses.Length: 36, EmiReason: null, SmuReason: null } &&
            report.Cores.All(c => c.EmiCore == c.WindowsCore / 2 && c.EmiCore == c.AmdCore &&
                c.SmuSlot == c.DerivedSlot && c.SmuSlot == c.AmdCore + 1 &&
                c.Emi.VotesByLogical is [3, 3] && c.Smu.VotesByLogical is [3, 3]),
            "Two independent six-core bijections require both SMT siblings");
        check(report.Pulses[0].LowPriorMatchesPrevious == null &&
            report.Pulses.All(p => p.EmiWatts is { Changes.Length: 6, Peak: >= 2, Margin: >= 1 } &&
                p.SmuGHz is { Changes.Length: 6, Peak: >= .2, Margin: >= .1 }),
            "Report both sets of six differences, margins and no predecessor on the first request");

        var first = sample.Initial[0];
        CoreTrial WithCore(CpuCoreMap row) => sample with { Initial = [row, .. sample.Initial[1..]] };
        Reject(sample with { CpuName = "AMD Ryzen 5 9600X3D" }, "Require the supported CPU name");
        Reject(sample with { Signature = sample.Signature with { Stepping = 1 } }, "Require B0");
        Reject(sample with { SmuVersion = 0x610000 }, "Reject a different SMU family");
        Reject(sample with { TableVersion = sample.TableVersion + 1 }, "Require the exact PM table");
        Reject(WithCore(first with { Group = 1 }), "Single group only");
        Reject(WithCore(first with { WindowsCore = sample.Initial[1].WindowsCore }), "Duplicate Windows index");
        Reject(WithCore(first with { Logical = [0, 12] }), "LP outside the processor time array");
        Reject(WithCore(first with { Apic = [0, 0] }), "Duplicate APIC");
        Reject(WithCore(first with { Apic = [0] }), "Incomplete SMT pair");
        Reject(WithCore(first with { AmdCore = null }), "Do not guess an AMD ID");
        Reject(WithCore(first with { Die = null }), "Do not assume a die");
        Reject(sample with { Final = [first with { Apic = [first.Apic[1], first.Apic[0]] }, .. sample.Initial[1..]] },
            "Matching sets are insufficient if LP to APIC pairing changed");
        Reject(First(p => p with { Begin = p.Begin with { Identity = p.Begin.Identity with { Logical = p.Logical ^ 1 } } }),
            "Even an SMT sibling is a different start LP");
        Reject(First(p => p with { Finish = p.Finish with { Identity = p.Finish.Identity with { Apic = 999 } } }),
            "Finish APIC must match the bound LP");

        static CoreBoundary Shift(CoreBoundary b) => b with { Identity = b.Identity with { Apic = b.Identity.Apic + 256 } };
        var shifted = sample.Initial.Select(c => c with { Apic = c.Apic.Select(a => a + 256).ToArray() }).ToArray();
        var reordered = CoreMapping.Analyze(Change(p => p with { Begin = Shift(p.Begin), Finish = Shift(p.Finish) }) with
        {
            Initial = shifted,
            Final = shifted.AsEnumerable().Reverse().Select(c => c with
            {
                Apic = [c.Apic[1], c.Apic[0]], Logical = [c.Logical[1], c.Logical[0]]
            }).ToArray()
        });
        check(reordered.Cores.All(c => c.Apic.Min() >= 256 && c.EmiCore == c.AmdCore),
            "Full-width APIC, arbitrary map order, paired LP and APIC reordering");

        Reject(First(p => p with { Low = p.Low with { Prior = p.Low.Prior[..^1] } }), "Reject an odd prior length");
        Reject(First(p => p with { High = p.High with { Current = [.. p.High.Current, 0] } }), "Reject extra words");
        Reject(First(p => p with { Low = p.Low with { Prior = p.Low.Current } }), "Reject stale PM");
        Reject(First(p => p with { High = p.High with { Fuse = p.High.Fuse ^ 0x100u } }),
            "Confirm the full fuse word across copies");
        Reject(First(p => Clock(p, 0, 3)), "Disabled clock lanes must stay at zero");
        Reject(First(p => Clock(p, 6, float.NaN)), "Active clock lanes must be finite");
        var changed = CoreMapping.Analyze(First(p => p with { High = p.High with
        {
            Prior = [p.Low.Current[0] ^ 1u, .. p.Low.Current[1..]]
        } }));
        check(!changed.Pulses[0].HighPriorMatchesPrevious && changed.SmuReason == null,
            "Prior mismatch is evidence of a changed copy, not a replacement measurement");

        var swapped = CoreMapping.Analyze(Change(p => SwapSlots(p) with
        {
            Idle = SwapNames(p.Idle), Before = SwapNames(p.Before), After = SwapNames(p.After)
        }));
        check(swapped.Cores[0] is { DerivedSlot: 1, SmuSlot: 2, EmiCore: 1 } &&
            swapped.Cores[1] is { DerivedSlot: 2, SmuSlot: 1, EmiCore: 0 },
            "Do not score against predicted slot, EMI device order or AMD rank");
        var conflict = CoreMapping.Analyze(First(SwapTarget));
        check(conflict.Cores.All(c => c.SmuSlot == null && c.EmiCore != null) &&
            conflict.Cores.Count(c => c.Smu.Reason != null) == 1,
            "A single strong contrary response defeats a five-vote majority");
        var collision = CoreMapping.Analyze(Change(p => p.Logical < 2 ? SwapSlots(p) : p));
        check(collision.Cores.All(c => c.Smu.Candidate != null && c.SmuSlot == null && c.EmiCore != null),
            "Consistent local winners can still name the same slot");
        var tied = CoreMapping.Analyze(Change(p => p.Logical == 0 ? Tie(p) : p));
        check(tied.Cores[0].Smu.VotesByLogical is [0, 3] &&
            tied.Pulses.Where(p => p.Logical == 0).All(p => p.SmuGHz is { Margin: 0, Winner: null }),
            "Ties abstain and one sibling alone cannot certify a core");

        static CorePulse Missing(CorePulse p) => p with { After = p.After with
        {
            Readings = p.After.Readings.Where(r => !r.Name.Contains("_Core0_")).ToArray()
        } };
        var partial = CoreMapping.Analyze(First(Missing));
        check(partial.Pulses[0].EmiWatts is { Winner: null, Reason: not null } && partial.EmiReason == null,
            "A missing channel omits the whole vote but allows two other replicates");
        var missing = CoreMapping.Analyze(Change(p => p.Logical == 0 ? Missing(p) : p));
        check(missing.Cores.All(c => c.EmiCore == null && c.SmuSlot != null) &&
            missing.Cores[0].Emi.VotesByLogical is [0, 3], "Insufficient EMI replicates leave clocks intact");
        var drift = CoreMapping.Analyze(First(p => p with { After = p.After with
        {
            Readings = p.After.Readings.Select(r => r with { Revision = r.Revision ^ 1 }).ToArray()
        } }));
        check(drift.Cores.All(c => c.EmiCore == null && c.SmuSlot != null) && drift.EmiSources.Length == 12,
            "A changed channel source blocks a global EMI association");
        CoreMappingPulse Skew(ulong ticks) => CoreMapping.Analyze(First(p => p with { After = p.After with
        {
            Readings = p.After.Readings.Select(r => r with { Time100ns = r.Time100ns + ticks }).ToArray()
        } })).Pulses[0];
        check(Skew(600_000).EmiWatts.Winner != null, "Accept exactly 5% EMI duration skew");
        var skew = Skew(600_001);
        check(skew.EmiWatts.Winner == null && skew.SmuGHz.Winner != null &&
            skew.EmiWatts.Changes.All(c => c.Reason?.Contains("5%") == true && c.Delta != null),
            "Retain differences with excessive device time skew but exclude their vote");
        var weak = CoreMapping.Analyze(First(p => Clock(p, p.Logical / 2 + 1, 3.125f) with
        {
            After = p.After with
            {
                Readings = p.After.Readings.Select(r => r with
                {
                    EnergyPWh = p.Before.Readings.Single(b => b.Device == r.Device).EnergyPWh +
                        (r.Name.Contains($"_Core{p.Logical / 2}_") ? 900_000_000UL : 333_333_333UL)
                }).ToArray()
            }
        })).Pulses[0];
        check(weak.EmiWatts is { Winner: null, Peak: < 2, Margin: > 1 } &&
            weak.SmuGHz is { Winner: null, Peak: .125, Margin: .125 },
            "A separated response below the minimum on either axis still abstains");
    }

    private static CorePulse Clock(CorePulse p, int slot, float ghz)
    {
        uint[] words = [.. p.High.Current];
        words[325 + slot] = BitConverter.SingleToUInt32Bits(ghz);
        return p with { High = p.High with { Current = words } };
    }

    private static CorePulse Tie(CorePulse p)
    {
        uint[] words = [.. p.Low.Current];
        for (int slot = 1; slot <= 6; slot++) words[325 + slot] = BitConverter.SingleToUInt32Bits(3);
        return Clock(Clock(p with { Low = p.Low with { Current = words } }, 1, 6), 2, 6);
    }

    private static CorePulse SwapTarget(CorePulse p) => SwapSlots(p, p.Logical / 2 + 1, (p.Logical / 2 + 1) % 6 + 1);

    private static CorePulse SwapSlots(CorePulse p, int a = 1, int b = 2)
    {
        CoreCopy Swap(CoreCopy copy)
        {
            uint[] words = [.. copy.Current];
            (words[325 + a], words[325 + b]) = (words[325 + b], words[325 + a]);
            return copy with { Current = words };
        }
        return p with { Low = Swap(p.Low), High = Swap(p.High) };
    }

    private static EmiFrame SwapNames(EmiFrame frame) => frame with
    {
        Readings = frame.Readings.Select(r => r with
        {
            Name = r.Name.Contains("_Core0_") ? r.Name.Replace("_Core0_", "_Core1_") :
                r.Name.Replace("_Core1_", "_Core0_")
        }).ToArray()
    };
}
