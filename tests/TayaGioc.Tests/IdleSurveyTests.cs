using System.Text.Json;
using TayaGioc.Core;

internal static class IdleSurveyTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        // Deliberately interleave SMT pairs. LP 6 is the sibling of LP 0.
        int[][] pairs = Enumerable.Range(0, 6).Select(i => new[] { i, i + 6 }).ToArray();
        static IdleSample Sample(int i, int busy = 0)
        {
            long tick = i * 2_500_000L;
            return new(i, tick, tick, Enumerable.Range(0, 12).Select(lp =>
                new ProcessorTime(tick - (lp == 6 ? tick * busy / 100 : 0), tick, 0)).ToArray());
        }
        var samples = Enumerable.Range(0, 481).Select(i => Sample(i, 10)).ToArray();
        var input = new IdleSurvey(1, 10_000_000, pairs, samples, 1, 2, [new("test", true, 0, 1_200_000_000, 5, 12_000_005)]);
        var quiet = input.Analyze();
        check(quiet.Processors[0] is { Sibling: 6, QuietIntervals: 480, LongestQuietMs: 120000, QuietFull: 476 } &&
            quiet.Processors[0].Predictions[0] == new IdlePrediction(1, 475, 475, 475) &&
            quiet.Processors[0].Predictions[2].QuietNext == 472, "Quiet runs include the boundary but no trailing forecasts");
        check(quiet.Sources.Single().SingleLpPercent == 1 && quiet.UnmatchedBefore == 1 &&
            quiet.UnmatchedAfter == 2, "Process time uses one LP and its own interval");
        check(quiet.Processors[0].AfterFull == new IdlePairs(471, 471, 471, 48),
            "Sliding pairs share one endpoint internally and report disjoint coverage separately");
        var busy = (input with { Samples = samples.Select(s => Sample(s.Slot, 11)).ToArray() }).Analyze();
        check(busy.Processors[0] is { QuietFull: 0, SiblingBusyFull: 476 } &&
            busy.Processors[6].QuietIntervals == 0 && busy.Processors[1].QuietIntervals == 480,
            "Target and sibling both matter, independent of LP index order");
        var gap = samples.ToArray();
        for (int i = 240; i < gap.Length; i++)
        {
            gap[i] = Sample(i + 1, 10);
            if (i == 240) gap[i] = gap[i] with { Slot = i };
        }
        var delayed = (input with { Samples = gap, Sources = [] }).Analyze();
        check(delayed.SkippedSlots == 1 && delayed.UnknownIntervals == 2 &&
            delayed.WakeDelayMs is { P99: 0, Maximum: 250 } && delayed.Processors[0].LongestQuietMs == 59750,
            "An overrun breaks the quiet run and skipped dates have no synthetic wake-ups");
        check(delayed.Processors[0].Predictions[0].KnownNext < delayed.Processors[0].Predictions[0].Candidates,
            "Unknown follow-up kept separate from failed gate");
        var paired = delayed.Processors[0].AfterFull;
        check(paired.KnownNext < paired.Candidates && paired.DisjointPairs < 48,
            "Missed deadlines cannot connect two separate sustained periods");
        var missing = samples.ToArray();
        missing[1] = missing[1] with { Processors = samples[0].Processors };
        var absent = (input with { Samples = missing }).Analyze();
        check(absent.UnknownIntervals == 2 && absent.Intervals[0].Reasons.Length == 12 &&
            absent.Intervals[0].TotalPercent == null, "Bad time coverage is not idle");
        void Bad(IdleSurvey invalid) => reject(invalid.Validate, "Invalid survey");
        Bad(input with { Pairs = [pairs[1], .. pairs[1..]] });
        Bad(input with { Samples = samples[..^1] });
        Bad(input with { TickFrequency = long.MaxValue });
        Bad(input with { Samples = [samples[0], null!, .. samples[2..]] });
        Bad(input with { Samples = [samples[0], samples[1] with { Slot = 2 }, .. samples[2..]] });
        Bad(input with { Sources = [input.Sources[0] with { End = 50 }] });
        Bad(input with { Sources = [input.Sources[0] with { After100ns = 0 }] });
        string file = Path.GetTempFileName();
        try
        {
            var json = JsonSerializer.Serialize(input);
            File.WriteAllText(file, json);
            check(IdleSurvey.Open(file).SourceSha256?.Length == 64, "Survey round trip");
            File.WriteAllText(file, json.Insert(1, "\"SchemaVersion\":1,"));
            reject(() => IdleSurvey.Open(file), "Duplicate fields");
        }
        finally { File.Delete(file); }
    }
}
