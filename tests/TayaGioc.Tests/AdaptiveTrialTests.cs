using System.Text.Json;
using TayaGioc.Core;

internal static class AdaptiveTrialTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var trial = CoreTrialSample.Create(adaptive: true);
        var report = CoreQuality.Analyze(trial, out var baseline);
        check(trial.SchemaVersion == 4 && trial.Pulses.Length is >= 24 and <= 60 &&
            trial.Pulses.Max(p => p.Round) == 4, "Adaptive schedule reaches its final pass");
        check(report.Processors.All(p => p.Comparable <= 2 && (p.Repeated ||
            baseline.Processors[p.Logical].All.Count == 5)), "A full session exhausts each LP or reaches two");
        check(report.Pulses.All(q => q.Comparable == CoreQuality.Qualifies(trial.Pulses[q.Index],
            baseline.Pulses[q.Index].Activity.Sibling, trial.TickFrequency)), "Identical selection during playback");
        var slots = CoreSlots.Analyze(trial);
        check(slots.Training.Total == 48 && slots.Check.Total == 2 * (trial.Pulses.Length - 24),
            "Check set consists only of later observations");
        var p = trial.Pulses[0];
        void Invalid(CorePulse changed) => reject(() => CoreTrialFile.Validate(trial with
            { Pulses = [changed, .. trial.Pulses[1..]] }), "Adaptive record validation");
        Invalid(p with { Background = null });
        Invalid(p with { Background = [null!] });
        var source = p.Background!.Single();
        var leaders = CoreInterference.Leaders(trial, baseline);
        check(leaders.Single().Count == trial.Pulses.Length - baseline.LowInterferencePulseCount &&
            leaders[0].Example == 0, "Only failed work windows count towards background activity");
        var tie = trial with { Pulses = [p with { Background = [source, source with { Name = "second" }] }, .. trial.Pulses[1..]] };
        check(CoreInterference.Leaders(tie, baseline).Single().Count == leaders[0].Count - 1 &&
            !JsonSerializer.Serialize(report).Contains(JsonSerializer.Serialize(source.Name)), "Omit ties and process names in reports");
        Invalid(p with { Background = [source with { Start = p.Start + 1 }] });
        Invalid(p with { Background = [source with { End = p.Stop - 1 }] });
        Invalid(p with { Background = [source with { Observer = true }] });
        Invalid(p with { Background = [source with { After100ns = 0 }] });
        Invalid(p with { Background = [source with { After100ns = 200_000_000 }] });
        Invalid(p with { Background = [source with { Name = "x\ny" }] });
        Invalid(p with { Background = Enumerable.Repeat(source, 6).ToArray() });
        reject(() => CoreTrialFile.Validate(trial with { Pulses = trial.Pulses[..^1] }), "Truncated adaptive run");
        reject(() => CoreTrialFile.Validate(trial with { Pulses = [.. trial.Pulses, trial.Pulses[^1]] }), "Excess work");
        reject(() => CoreTrialFile.Validate(trial with { SchemaVersion = 3 }), "No adaptive legacy input");
        reject(() => CoreTrialFile.Validate(trial with { Pulses = [.. trial.Pulses[..24], .. trial.Pulses[25..]] }),
            "Cannot omit an unqualified LP");
        var shortest = trial with { Pulses = trial.Pulses.Take(24).Select(x =>
        {
            var idle = x.IdleWindow!;
            var times = x.Begin.Processors.Select((a, lp) => lp == x.Logical
                ? a with { User = a.User + 12_000_000 }
                : a with { Kernel = a.Kernel + 12_000_000, Idle = a.Idle + 12_000_000 }).ToArray();
            return x with
            {
                IdleWindow = idle with { After = idle.Before.Select(a => a with
                    { Idle = a.Idle + 11_900_000, Kernel = a.Kernel + 11_900_000 }).ToArray() },
                Finish = x.Finish with { Processors = times, Aperf = 6_001_000_000 }
            };
        }).ToArray() };
        check(CoreQuality.Analyze(shortest).Interference is { Needed: 0, Ready: 6 } &&
            CoreSlots.Analyze(shortest).Check.Total == 0, "Stop after two passes if all LPs qualify");
        reject(() => CoreTrialFile.Validate(shortest with { Pulses = [.. shortest.Pulses, trial.Pulses[24]] }),
            "No additional sample when the coverage target is met");
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, JsonSerializer.Serialize(trial));
            var copy = CoreTrialFile.Open(file);
            check(copy.Trial.Pulses[0].Background!.Single() == source, "Strict process counter round trip");
        }
        finally { File.Delete(file); }
    }
}
