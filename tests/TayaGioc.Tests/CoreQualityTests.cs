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
