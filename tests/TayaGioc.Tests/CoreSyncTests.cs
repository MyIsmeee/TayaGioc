using System.Text.Json;
using TayaGioc.Core;

internal static class CoreSyncTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var demo = CoreTrialSample.Create();
        var pulse = demo.Pulses[1];
        var prep = pulse.Preparation!;
        CoreTrial Change(CorePulse other) => demo with { Pulses = [demo.Pulses[0], other, .. demo.Pulses[2..]] };
        void Bad(CorePreparation? bad) => reject(() => CoreTrialFile.Validate(Change(pulse with { Preparation = bad })),
            "Invalid PM reference or guard");
        Bad(null);
        Bad(prep with { Anchor = null! });
        Bad(prep with { Anchor = prep.Anchor with { End = pulse.IdleWindow!.Start + 1 } });
        Bad(prep with { Anchor = prep.Anchor with { Current = pulse.Low.Current } });
        Bad(prep with { Anchor = prep.Anchor with { Prior = [] } });
        Bad(prep with { WaitStart = prep.Anchor.End });
        Bad(prep with { WaitStart = prep.Anchor.Start - 9_999_999 });
        Bad(prep with { WaitStart = demo.Pulses[0].Stop });
        Bad(prep with { SkippedWindows = -1 });
        Bad(prep with { SkippedWindows = 1 });
        Bad(prep with { Before = new(prep.Before.Tick, 680u << 21) });
        Bad(prep with { After = prep.Before });
        Bad(prep with { After = null! });
        reject(() => CoreTrialFile.Validate(demo with { SchemaVersion = 2 }), "Legacy version with PM anchor");

        var quality = CoreQuality.Analyze(demo);
        var q = quality.Pulses[1];
        check(q.Synchronized && q.Timing is { BeforeC: 56.125, AfterC: 63.125, SkippedWindows: 0 } &&
            Math.Abs(q.Timing.Channels[0].IdleSpanErrorMs!.Value - 9.58) < 1e-6 &&
            Math.Abs(q.Timing.Channels[0].WorkSpanErrorMs!.Value + 1.98) < 1e-6, "Compare both signed duration errors");
        check(quality.Synchronized == quality.Comparable && !quality.Pulses[0].Synchronized &&
            quality.Pulses[0].Timing.Aligned, "Interference and alignment are independent");
        var slots = CoreSlots.Analyze(demo);
        check(slots.Windows[2].PreviousEnd == prep.Anchor.End && slots.CacheMismatches == 0,
            "Low copy is relative to this pulse's reference instead of the last high");
        var conflict = Change(pulse with { Low = pulse.Low with { Prior = demo.Pulses[0].High.Current } });
        var failure = CoreQuality.Analyze(conflict, out var baseline).Pulses[1];
        check(failure.Comparable && !failure.Synchronized && baseline.Pulses[1].Effect64 == null &&
            CoreSlots.Analyze(conflict).CacheMismatches == 1, "Reference mismatch excludes d64 and slot but not throughput");

        CorePulseQuality Late(long gap)
        {
            long end = pulse.After.Readings.Max(r => r.EndQpc) - gap;
            return CoreQuality.Analyze(Change(pulse with { High = pulse.High with { Start = end - 2000, End = end } })).Pulses[1];
        }
        check(Late(100000).Synchronized && Late(100001) is { Comparable: true, Synchronized: false },
            "All six endpoints must be within 10 ms inclusive");
        var missing = Change(pulse with { After = pulse.After with { Readings = pulse.After.Readings[1..] } });
        check(CoreQuality.Analyze(missing).Pulses[1] is { Synchronized: false, Timing.WorstWorkMs: null, Comparable: true },
            "A missing device does not produce a partial maximum");
        var gap = demo with
        {
            Pulses = demo.Pulses.Select((p, i) => p with
            {
                Preparation = i == 0 ? p.Preparation! with { WaitStart = 0, SkippedWindows = 1 } : p.Preparation,
                Idle = p.Idle with { Sequence = p.Idle.Sequence + 1 },
                Before = p.Before with { Sequence = p.Before.Sequence + 1 },
                After = p.After with { Sequence = p.After.Sequence + 1 }
            }).ToArray()
        };
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, JsonSerializer.Serialize(gap));
            var read = CoreTrialFile.Open(file);
            check(CoreQuality.Analyze(read.Trial).Pulses[0].Timing.SkippedWindows == 1,
                "Only declared discarded idle frames may precede the reference");
        }
        finally { File.Delete(file); }
        var old = CoreQuality.Analyze(CoreTrialTests.WithIdle(CoreTrialTests.Sample()));
        check(old is { Synchronized: 0, RepeatedProcessors: 12 } && old.Pulses[0].Timing.IdlePmMs == null &&
            old.Pulses[1].Timing.WorstIdleMs > 500 && old.Processors.All(x => x.Needed == 0 &&
                x.RepeatError.EffectiveMHz == 0 && x.RepeatError.CoreJoules == 0 && x.RepeatError.BeforeC == null),
            "Expose legacy mismatch without altering previous quality criteria");
        check(quality.Processors.Any(p => p.Needed > 0 && p.RepeatError.EffectiveMHz == null) &&
            quality.Processors.Any(p => p.Repeated && p.RepeatError.EffectiveMHz > 0 &&
                p.RepeatError.Iterations > 0 && p.RepeatError.CoreJoules == null), "Errors require two valid values per metric");
    }
}
