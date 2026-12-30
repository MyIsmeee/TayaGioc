using TayaGioc.Core;

internal static class SingleCoreBaselineTests
{
    public static void Run(Action<bool, string> check)
    {
        var trial = CoreTrialTests.Sample();
        SingleCoreBaseline.Report Analyze(Func<CorePulse, CorePulse> change) =>
            SingleCoreBaseline.Analyze(trial with { Pulses = trial.Pulses.Select(change).ToArray() });
        var report = SingleCoreBaseline.Analyze(trial);
        check(report.Pulses.Length == 36 && report.Processors.Length == 12 &&
            report.Processors.All(p => p.All.Count == 3 && p.LowInterference.Count == 3) &&
            report.LowInterference.Count == 12, "Count pulses locally and logical processors globally");
        check(report.Pulses.All(p => p.Activity is { ThreadPercent: 100, TargetPercent: 100,
            SiblingPercent: 0, OtherSumPercent: 0, LowInterference: true } &&
            p.Activity.Sibling == (p.Logical ^ 1)), "Separate target, SMT sibling and other LPs");
        check(report.Pulses.All(p => p.Clock is { EffectiveMHz: 5000, Reason: null } &&
            p.MillionIterationsPerSecond == p.Iterations / 1_200_000d), "Compute wall throughput and effective MHz");
        check(report.Pulses.All(p => p.Energy.EmiCore == p.Logical / 2 && p.Energy.DeviceMs == 1200 &&
            p.Energy.Reason == null && Math.Abs(p.Energy.Watts!.Value - 10) < 1e-6 &&
            Math.Abs(p.Energy.Joules!.Value - 12) < 1e-6 &&
            Math.Abs(p.CoreJoulesPerMillionIterations!.Value * p.Iterations / 1e6 - 12) < 1e-6),
            "Attribute EMI by the mapping, retaining device duration and whole-core energy per work unit");

        static CorePulse Busy(CorePulse p, int lp, int percent)
        {
            var a = p.Begin.Processors[lp];
            var counters = p.Finish.Processors.ToArray();
            counters[lp] = new(a.Idle + (100 - percent) * 120_000, a.Kernel + 12_000_000, a.User);
            return p with { Finish = p.Finish with { Processors = counters } };
        }
        var occupancy = Analyze(p => p.Logical switch
        {
            0 => Busy(Busy(Busy(p, 0, 95), 1, 10), 2, 50),
            1 => Busy(p, 0, 11),
            2 => Busy(Busy(p, 0, 26), 1, 25),
            3 => Busy(p, 3, 94),
            4 => p with { Finish = p.Finish with { Kernel = p.Begin.Kernel, User = p.Begin.User + 11_280_000 } },
            5 => p with { Begin = p.Begin with { Kernel = p.Finish.Kernel + 1 } },
            6 => p with { Finish = p.Finish with { Processors = p.Begin.Processors } },
            _ => p
        });
        var activity = occupancy.Pulses.Where(p => p.Round == 0).ToDictionary(p => p.Logical, p => p.Activity);
        check(activity[0].LowInterference && activity[0].OtherSumPercent == 50 &&
            activity[1].SiblingPercent == 11 && activity[2].OtherSumPercent == 51 &&
            activity[3].TargetPercent == 94 && activity[4].ThreadPercent == 94 &&
            activity[5].ThreadPercent == null && activity[6].OtherSumPercent == null &&
            occupancy.All.Count == 12 && occupancy.LowInterference.Count == 6,
            "Include exact interference limits, sum other LPs and retain invalid or noisy pulses outside the subset");

        var missing = Analyze(p => p with { Finish = p.Finish with
        {
            Aperf = p.Logical switch { 0 => null, 1 => p.Begin.Aperf, 2 => p.Begin.Aperf + 12_000_000_000UL,
                _ => p.Finish.Aperf },
            Mperf = p.Logical == 3 ? p.Begin.Mperf : p.Finish.Mperf
        } });
        check(missing.LowInterference is { Count: 12, EffectiveMHz.Count: 8, CoreJoules.Count: 12 } &&
            missing.Pulses.Where(p => p.Logical < 4).All(p => p.Clock is { EffectiveMHz: null, Reason.Length: > 0 }),
            "Do not impute missing, stagnant or implausible counters or discard valid energy");

        var timing = Analyze(p =>
        {
            long delay = p.Logical switch { 0 => 50_000, 1 => 110_000, _ => 0 };
            ulong skew = p.Logical switch { 2 => 10_000, 3 => 10_001, _ => 0 };
            var after = p.After.Readings.Select(r => r with { StartQpc = r.StartQpc + delay,
                EndQpc = r.EndQpc + delay, Time100ns = r.Time100ns + (ulong)delay + skew }).ToArray();
            return p with { Finish = p.Finish with { End = p.Finish.End + delay,
                AperfTick = p.Finish.AperfTick + delay }, After = p.After with { Readings = after } };
        });
        var byLp = timing.Pulses.Where(p => p.Round == 0).ToDictionary(p => p.Logical);
        check(byLp[0].WorkMs == 1200 && byLp[0].Clock.WindowMs == 1205 &&
            byLp[0].Clock.EffectiveMHz == 6_000_000d / 1205 &&
            byLp[0].Energy is { DeviceMs: 1205, Watts: < 10, Reason: null } &&
            byLp[1].Energy.Joules == null && !byLp[1].Activity.LowInterference,
            "Distinguish the APERF and EMI sampling windows from work, and flag excessive boundary overhead");
        check(byLp[2].Energy.Joules != null && byLp[3].Energy is { Joules: null, Watts: null, Reason.Length: > 0 } &&
            byLp[3].Activity.LowInterference, "Apply the inclusive one-ms EMI tolerance independently of occupancy");

        var ambiguous = Analyze(p => p.Logical == 0 ? p with { After = p.After with
        {
            Readings = p.After.Readings.Select(r => r with
            {
                EnergyPWh = p.Before.Readings.Single(b => b.Device == r.Device).EnergyPWh
            }).ToArray()
        } } : p);
        check(ambiguous.All.CoreJoules.Count == 0 && ambiguous.Pulses.All(p => p.Energy is
            { EmiCore: null, Joules: null, Reason.Length: > 0 }) && ambiguous.All.EffectiveMHz.Count == 12,
            "Never substitute an AMD core number or device ordinal for a missing EMI association");
        check(ambiguous.AllResponses.Emi is { Agree: 33, Disagree: 0, Abstain: 3 } &&
            ambiguous.Pulses[0].OrderCheck.EmiAgrees == null, "Missing votes do not contradict the order");
        var contrary = Analyze(p =>
        {
            if (p.Round != 0 || p.Logical != 0) return p;
            uint[] clocks = [.. p.High.Current];
            (clocks[326], clocks[327]) = (clocks[327], clocks[326]);
            return Busy(p, 1, 20) with { High = p.High with { Current = clocks } };
        });
        check(contrary.AllResponses.Smu is { Agree: 35, Disagree: 1, Abstain: 0 } &&
            contrary.LowInterferenceResponses.Smu is { Agree: 35, Disagree: 0, Abstain: 0 } &&
            contrary.Pulses[0].OrderCheck is { SmuAgrees: false, EmiAgrees: true },
            "Count contrary responses by interference without rerunning mapping on a selected subset");
        check(ambiguous.EmiReason != null && ambiguous.EmiSources.Length == 6 &&
            ambiguous.Pulses.All(p => p.Channels.Length == 6 && p.Channels.All(c => c.Work.Joules.HasValue)) &&
            ambiguous.Processors.All(p => p.Channels.All(c => c.All.DeltaWatts.Count == 3)) &&
            ambiguous.Processors[0].Channels[0].All is { Joules.Median: 0, DeltaWatts.Median: < 0 } &&
            ambiguous.Processors[1].Channels[0].All is { Watts.Median: > 9.99, DeltaWatts.Median: > 8.99,
                Joules.MedianAbsoluteDeviation: 0 } && ambiguous.Processors[1].Channels[1].All.DeltaWatts.Median == 0,
            "Preserve six independent EMI channel observations including zero and negative contrasts without a bijection");
        check(occupancy is { LowInterferencePulseCount: 18, LowInterferenceLogicalCount: 6 } &&
            occupancy.Processors[0].Channels.All(c => c.LowInterference.Joules.Count == 3) &&
            occupancy.Processors[1].Channels.All(c => c.LowInterference.Joules.Count == 0 && c.All.Joules.Count == 3),
            "Report quiet pulse and LP coverage and select channel samples using only the pulse activity");
        check(byLp[3].Channels.All(c => c.Work.Reason != null && c.Idle.Watts.HasValue && c.DeltaWatts == null),
            "Do not lose the idle observations when the work window fails the device time check");

        static EmiFrame Alter(EmiFrame frame)
        {
            var package = frame.Readings[0] with { Name = "RAPL_Package0_PKG", Device = 6 };
            return frame with { Readings = [package, .. frame.Readings.Reverse().Select(r =>
                r.Name == "RAPL_Package0_Core2_CORE" ? r with { Revision = 2 } : r)] };
        }
        var changed = Analyze(p => p.Round == 2
            ? p with { Idle = Alter(p.Idle), Before = Alter(p.Before), After = Alter(p.After) } : p);
        check(changed.EmiSources.Length == 7 && changed.EmiSources.All(s => s.Name.EndsWith("_CORE")) &&
            changed.Pulses.All(p => p.Channels[2].Work.Reason != null && p.Energy.Joules == null) &&
            changed.Processors.All(p => p.Channels.All(c => c.All.Watts.Count == (c.EmiCore == 2 ? 0 : 3))) &&
            changed.Processors[0].Channels[0].All.DeltaWatts.Median > 8.99,
            "Exclude an entire channel after an inter-round source change and ignore package and array position");

        var idleSkew = Analyze(p => p.Round != 0 ? p : p with { Idle = p.Idle with
        {
            Readings = p.Idle.Readings.Select(r => r.Name == "RAPL_Package0_Core0_CORE"
                ? r with { Time100ns = r.Time100ns + 20_000UL } : r).ToArray()
        } });
        check(idleSkew.Pulses[0].Channels[0] is { Work.Joules: > 0, Idle.Reason.Length: > 0, DeltaWatts: null } &&
            idleSkew.Processors[0].Channels[0].All is { Joules.Count: 3, IdleWatts.Count: 2, DeltaWatts.Count: 2 },
            "Require both aligned windows for a power contrast, retaining each independently available work reading");

        static CoreCopy Candidate(CoreCopy copy, float value)
        {
            uint[] words = [.. copy.Current];
            words[63] = BitConverter.SingleToUInt32Bits(100);
            words[64] = BitConverter.SingleToUInt32Bits(value);
            return copy with { Current = words };
        }
        uint[]? previous = null;
        var candidates = Analyze(p =>
        {
            float low = p.Round switch { 0 => 15, 1 => 24, _ => 10 };
            float high = p.Round switch { 0 => 24, 1 => 30, _ => 23 };
            if (p.Logical == 0 && p.Round != 0) p = Busy(p, 1, 20);
            if (p.Logical == 1 && p.Round == 2) low = float.NaN;
            if (p.Logical >= 6) high += 10;
            var before = Candidate(p.Low, low) with { Prior = previous ?? p.Low.Prior };
            var after = Candidate(p.High, high) with { Prior = before.Current };
            previous = after.Current;
            return p with { Low = before, High = after };
        });
        check(candidates.Processors[0].All is { Effect64: { Count: 3, Median: 9, MedianAbsoluteDeviation: 3 },
            RepeatError64: { Count: 3, Median: 6 }, EffectExceedsRepeatError64: true },
            "Contrast within-pulse effects with absolute differences between repeated high readings");
        check(candidates.Processors[0].LowInterference is { Count: 1, Effect64.Median: 9,
            RepeatError64.Count: 0, EffectExceedsRepeatError64: null } &&
            candidates.Processors[1].All is { Low64.Count: 2, High64.Count: 2, Effect64.Median: 7.5,
            RepeatError64.Count: 1 } && candidates.LowInterference.Effect64.Median == 14,
            "Require complete pairs and give each LP one vote despite uneven sample counts");

        static CoreCopy ChangedPrior(CoreCopy copy)
        {
            uint[] prior = [.. copy.Prior];
            prior[0] ^= 1;
            return copy with { Prior = prior };
        }
        var stale = Analyze(p => p.Logical != 0 ? p : p.Round switch
        {
            1 => p with { Low = ChangedPrior(p.Low) },
            2 => p with { High = ChangedPrior(p.High) },
            _ => p
        });
        var first = stale.Pulses.Where(p => p.Logical == 0).OrderBy(p => p.Round).ToArray();
        check(stale.Pulses[0].LowPriorMatchesPrevious == null && stale.Pulses[0].Effect64 != null &&
            first[1].LowPriorMatchesPrevious == false && !first[2].HighPriorMatchesPrevious &&
            first.Skip(1).All(p => p.Effect64 == null && p.Effect64Reason != null &&
                p.High64.RawBits == trial.Pulses.Single(t => t.Round == p.Round && t.Logical == 0).High.Current[64]) &&
            stale.Processors[0].All is { Effect64.Count: 1, RepeatError64.Count: 0, CoreJoules.Count: 3 },
            "Keep raw d[64] despite either cache conflict, and retain the first low observation without a predecessor");
    }
}
