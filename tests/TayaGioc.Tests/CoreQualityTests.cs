using System.Text.Json;
using TayaGioc.Core;

internal static class CoreQualityTests
{
    public static void Run(Action<bool, string> check)
    {
        var sample = CoreTrialTests.Sample();
        var old = CoreQuality.Analyze(sample);
        check(old.IdleKnown == 0 && old.Comparable == 0 && old.Pulses.All(p =>
            p.IdleQuiet == null && p.Reasons.Length > 0), "v1 cannot supply pre-work activity");
        var quiet = CoreTrialTests.WithIdle(sample);
        var quality = CoreQuality.Analyze(quiet);
        check(quality.Interference is { Ready: 6, Needed: 0, TailP95Ms: 0, Timed: 36, OtherBusy: 0 },
            "Two repeats are required per sibling");
        var firstPulse = quiet.Pulses[0];
        var late = firstPulse with { After = firstPulse.After with
            { Readings = firstPulse.After.Readings.Select((r, i) => i == 5 ? r with
                { EndQpc = r.EndQpc + 120000 } : r).ToArray() } };
        var tail = CoreQuality.Analyze(quiet with { Pulses = [late, .. quiet.Pulses[1..]] }).Interference;
        check(tail is { WorstTail: 0, LongTails: 1, TailP95Ms: 0 } &&
            tail.Work[0] is { TailMs: 12, ReadMs: 12, SlowCallMs: 12, SlowDevice: 0 }, "Slow last device and nearest rank");
        var missingFrame = firstPulse with { After = firstPulse.After with { Readings = [], Reason = "未读取" } };
        var absent = CoreQuality.Analyze(quiet with { Pulses = [missingFrame, .. quiet.Pulses[1..]] }).Interference;
        check(absent.Timed == 35 && absent.Work[0].TailMs == null, "Missing calls have no latency");
        check(quality.IdleQuiet == 36 && quality.Comparable == 36 && quality.RepeatedProcessors == 12 &&
            quality.Processors.All(p => p is { EffectiveMHz.Median: 5000, EnergyWindows: 18 }),
            "Count work, pre-work and EMI coverage independently");
        CorePulseQuality Evaluate(int target, int sibling, int others, bool missing = false)
        {
            var pulse = quiet.Pulses[0];
            var idle = pulse.IdleWindow!;
            var after = idle.After.ToArray();
            foreach (var (index, busy) in new[] { target, sibling, others }.Index())
                after[index] = after[index] with { Idle = 119000L * (100 - busy) };
            if (missing) after[4] = idle.Before[4];
            var first = pulse with { IdleWindow = idle with { After = after } };
            return CoreQuality.Analyze(quiet with { Pulses = [first, .. quiet.Pulses[1..]] }).Pulses[0];
        }
        check(Evaluate(10, 10, 30) is { Comparable: true, IdleTotalPercent: 50 } &&
            !Evaluate(10, 10, 31).Comparable && !Evaluate(11, 0, 0).Comparable && !Evaluate(0, 11, 0).Comparable,
            "Include both idle limits and exclude target, sibling and aggregate violations");
        check(Evaluate(0, 0, 0, true) is { IdleQuiet: null, IdleTargetPercent: 0, Comparable: false, Reasons.Length: > 0 },
            "Unmeasured idle time cannot be treated as quiet");
        var demo = CoreTrialSample.Create();
        var result = CoreQuality.Analyze(demo);
        check(result.Interference.Needed == result.Processors.Sum(p => p.Needed) &&
            result.Interference.Work[0].BusiestOther == 4 && result.Interference.OtherBusy > 0,
            "Identify competing LP without counting the worker or its sibling");
        check(result.IdleKnown == 36 && result.Comparable is > 0 and < 36 &&
            result.Processors.Sum(p => p.ValidClocks) == 35 && !result.Pulses[11].Comparable,
            "Synthetic example includes interference and a missing performance counter");
        check(CoreSlots.Analyze(demo).All.Used == 72 && CoreMapping.Analyze(demo).EmiReason != null,
            "Synthetic channel observations do not silently fill an ambiguous mapping");
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, JsonSerializer.Serialize(quiet));
            var copy = CoreTrialFile.Open(file).Trial;
            check(CoreQuality.Analyze(copy).Comparable == quality.Comparable &&
                copy.Pulses.All(p => p.IdleWindow != null), "v2 JSON retains idle windows");
        }
        finally { File.Delete(file); }
    }
}
