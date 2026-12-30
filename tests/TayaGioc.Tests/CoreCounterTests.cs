using System.Security.Cryptography;
using System.Text.Json;
using TayaGioc.Core;

internal static class CoreCounterTests
{
    private static readonly int[] Assignment = [3, 5, 1, 4, 0, 2];
    private const ulong Origin = ulong.MaxValue - 1_000_000_000_000UL;

    // Neither device order, APIC numbers, packet order nor SMT membership conveys the answer.
    // 390625000 pWh = 1.40625 J = 93750 candidate units = 92160 units at ESU 16.
    private static CoreCounterCapture Sample(int count, bool esu = false)
    {
        const long hz = 10_000;
        var map = Enumerable.Range(0, 6).Select(i => new CpuCoreMap(0, 2 * i, [i, i + 6],
            [0x40100u + (uint)i, 0x40200u + (uint)i], (i + 2) % 6, 0)).ToArray();
        var session = Guid.NewGuid();
        var rounds = new CoreCounterRound[count];
        for (int i = 0; i < count; i++)
        {
            long tick = 1000 + i * 12000;
            CoreCounterPoint Point(int offset, bool after)
            {
                int lp = (i % 2 == 0) == after ? 11 - offset : offset;
                int k = lp % 6;
                var core = map[k];
                var id = new CpuThreadId(0, lp, core.Apic[lp / 6], core.AmdCore, 0);
                long t = tick + offset + (after ? 188 : 0);
                ulong raw = Origin + (ulong)(i * (k + 1)) * (esu ? 92160UL : 93750UL);
                return new(id, t, raw, t + 1);
            }
            var fields = Enumerable.Range(0, 6).Select(c =>
            {
                int k = Array.IndexOf(Assignment, c);
                return new EmiReading(5 - c, 0, 2, "Test", "EMI", 1, $"RAPL_Package0_Core{c}_CORE",
                    tick + 50 + 2 * c, tick + 51 + 2 * c, Origin + (ulong)(i * (k + 1)) * 390625000UL, (ulong)tick * 1000);
            }).ToArray();
            if (i % 2 == 1) Array.Reverse(fields);
            rounds[i] = new([.. Enumerable.Range(0, 12).Select(k => Point(k, false))],
                new(session, i + 1, hz, fields), [.. Enumerable.Range(0, 12).Select(k => Point(k, true))]);
        }
        Array.Reverse(map);
        return new(hz, new("AuthenticAMD", 26, 68, 0), map, [.. map], [.. Enumerable.Repeat(0xA1000UL, 12)], rounds);
    }

    public static void Run(Action<bool, string> check)
    {
        void Reject(Action action, string label)
        {
            try { action(); }
            catch (InvalidDataException) { check(true, label); return; }
            check(false, label);
        }
        var full = Sample(129);
        var report = CoreCounters.Analyze(full);
        check(report.Candidate15.Assignment!.SequenceEqual(Assignment) && !report.Esu.Passed &&
            report.Quantization is { Count: 768, MaxPWh: 0, Passed: true } &&
            report.Rounds.All(r => r.Milliseconds == 20) && report.Intervals.All(w => w.Included),
            "All 128 windows qualify exactly at 20 ms with full-width integer deltas");
        check(report.Candidate15.Subsets.Length == 4 && report.Candidate15.Subsets.All(s =>
            s is { Count: 64, Unique: true, MaeJ: 0, SecondMaeJ: > 0, Bounds: { Hits: 384, Misses.Length: 0 } } &&
            s.Rows.All(r => r.Logical == r.WindowsCore / 2 + 6 * s.Side && r.Independent == r.Assigned &&
                r.AllJ[r.Assigned] == 0 && r.NextJ == 1.40625)), "Check each SMT side and independent row choice");
        check(report.Esu.Subsets.All(s => s.Best!.SequenceEqual(Assignment) && s.Bounds == null &&
            s.Rows.All(r => r.MaeJ > .02)), "Identical permutation alone does not satisfy the absolute error gate");
        var esu = CoreCounters.Analyze(Sample(33, true));
        check(esu.Esu.Passed && !esu.Candidate15.Passed && esu.Esu.Subsets.All(s => s.Count == 16 && s.MaeJ == 0),
            "Score the original unit separately on the shorter protocol");

        var sample = Sample(33);
        var first = sample.Rounds[0];
        CoreCounterCapture Edit(Func<int, CoreCounterRound, CoreCounterRound> change) =>
            sample with { Rounds = sample.Rounds.Select((r, i) => change(i, r)).ToArray() };
        CoreCounterCapture Replace(CoreCounterRound replacement) => Edit((i, r) => i == 0 ? replacement : r);
        static CoreCounterRound ChangeEmi(CoreCounterRound r, Func<EmiReading, EmiReading> edit) =>
            r with { Frame = r.Frame with { Readings = r.Frame.Readings.Select(edit).ToArray() } };
        static CoreCounterRound Slow(CoreCounterRound r) =>
            r with { After = [.. r.After[..^1], r.After[^1] with { End = r.After[^1].End + 1 }] };
        var edge = CoreCounters.Analyze(Edit((i, r) => i is 2 or 6 ? Slow(r) : r));
        check(edge.Candidate15.Passed && edge.Candidate15.Subsets[0].Count == 12 &&
            edge.Intervals.Where(w => !w.Included).Select(w => w.Index).SequenceEqual([1, 2, 5, 6]),
            "Each slow endpoint excludes both adjacent windows and twelve windows suffice");
        var shortRun = CoreCounters.Analyze(Edit((i, r) => i is 0 or 2 or 6 ? Slow(r) : r));
        check(!shortRun.Candidate15.Passed && shortRun.Candidate15.Subsets[0] is { Count: 11, Unique: true } &&
            shortRun.Candidate15.Subsets[2].Count == 16 && shortRun.Quantization.Count == 192,
            "Keep the original split and check quantization even in excluded windows");
        var empty = CoreCounters.Analyze(Edit((_, r) => Slow(r)));
        check(empty.Candidate15.Subsets.All(s => s is { Count: 0, Best: null, MaeJ: null, Passed: false }),
            "No assignment from an empty matrix");
        var tied = CoreCounters.Analyze(Edit((i, r) => ChangeEmi(r, t => t with
            { EnergyPWh = Origin + (ulong)i * 390625000UL })));
        check(tied.Candidate15.Assignment == null && tied.Candidate15.Subsets.All(s =>
            s.Unique == false && s.SecondMaeJ == s.MaeJ && s.Rows.All(row => row.Independent == null)),
            "Do not treat the first of 720 equal-cost permutations as an identification");

        CoreCounterReport Skew(ulong delta) => CoreCounters.Analyze(Edit((i, r) => i == 8
            ? ChangeEmi(Slow(r), t => t with { EnergyPWh = t.EnergyPWh + delta }) : r));
        check(Skew(1).Quantization is { Passed: true, MaxPWh: 1 } &&
            Skew(2) is { Quantization: { Passed: false, MaxPWh: 2 }, Candidate15.Passed: false },
            "The one-pWh limit includes equality and applies outside the selected windows");
        CoreCounterReport Offset(ulong counts) => CoreCounters.Analyze(Edit((i, r) => i != 1 ? r : r with
        {
            Before = r.Before.Select(p => p with { Raw = p.Raw + counts }).ToArray(),
            After = r.After.Select(p => p with { Raw = p.Raw + counts }).ToArray()
        }));
        var exact = Offset(2).Candidate15.Subsets[0].Bounds!;
        var beyond = Offset(3).Candidate15;
        check(exact is { Hits: 96, UnexpandedMisses: 12, MaxOutsideCounts: 2 } &&
            beyond.Passed && beyond.Subsets[0].Bounds is { Hits: 84, Misses.Length: 12, MaxOutsideCounts: 3 },
            "Both two-count boundaries are inclusive and misses never reselect an assignment");

        var missing = CoreCounters.Analyze(Replace(first with { Frame = first.Frame with
            { Readings = first.Frame.Readings[1..] } }));
        check(!missing.Candidate15.Passed && missing.Intervals[0].Emi[0] is { DeltaPWh: null, Reason.Length: > 0 } &&
            missing.Quantization.Count == 191, "A missing channel cannot become a zero delta");
        var changed = CoreCounters.Analyze(Edit((i, r) => i < 16 ? r : ChangeEmi(r, t => t with { Revision = 2 })));
        check(!changed.Esu.Passed && !changed.Candidate15.Passed && !changed.Intervals[15].Included &&
            changed.EmiSources.Length == 12, "Keep both channel identities and inhibit cross-source confirmation");
        var rollback = CoreCounters.Analyze(Replace(first with { After = [.. first.After[..^1],
            first.After[^1] with { Raw = ulong.MaxValue - 1 }] }));
        check(rollback.Intervals[0].Counts[0] is { Inner: null, Outer: null, Reason.Length: > 0 } &&
            !rollback.Intervals[0].Included, "Do not infer rollover or underflow on a decreasing MSR");

        Reject(() => CoreCounters.Analyze(sample with { Rounds = sample.Rounds[..^1] }), "Truncated experiment");
        Reject(() => CoreCounters.Analyze(sample with { Units = [0, .. sample.Units[1..]] }), "Inconsistent ESU");
        Reject(() => CoreCounters.Analyze(sample with { Units = [.. Enumerable.Repeat(0xA1010UL, 12)] }), "Reserved bits");
        Reject(() => CoreCounters.Analyze(sample with { Final = [.. sample.Final.Reverse()] }), "Changed topology order");
        Reject(() => CoreCounters.Analyze(Replace(first with { Before = [.. first.Before.Reverse()] })), "Wrong LP order");
        Reject(() => CoreCounters.Analyze(Replace(first with { Frame = first.Frame with { Sequence = 2 } })), "EMI gap");
        Reject(() => CoreCounters.Analyze(Replace(first with { After = [.. first.After[..^1],
            first.After[^1] with { End = long.MaxValue }] })), "Overlapping rounds at large QPC origin");
        Reject(() => CoreCounters.Analyze(Replace(ChangeEmi(first, t => t with { StartQpc = 0 }))), "EMI outside scans");
        Reject(() => CoreCounters.Analyze(Replace(ChangeEmi(first, t => t.Device == 4
            ? t with { StartQpc = first.Frame.Readings[0].StartQpc } : t))), "Overlapping EMI devices");
        var package = first.Frame.Readings[0] with { Channel = 1, Name = "RAPL_Package0_PKG" };
        var shared = Replace(first with { Frame = first.Frame with { Readings = [package, .. first.Frame.Readings] } });
        check(CoreCounters.Analyze(shared).Candidate15.Passed,
            "Multiple channels on one EMI device legitimately share the same host call");

        string path = Path.GetTempFileName();
        try
        {
            Reject(() => CoreCounters.Open(path), "Empty input");
            var json = JsonSerializer.Serialize(sample);
            File.WriteAllText(path, json);
            var loaded = CoreCounters.Open(path);
            check(loaded.Sha256 == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) &&
                loaded.Candidate15.Passed && json.StartsWith("{\"frequency\":", StringComparison.Ordinal) &&
                json.Contains("\"before\":[{\"id\":{\"Group\":"), "Read legacy case-sensitive keys and hash original bytes");
            foreach (var invalid in new[] { json.Insert(1, "\"frequency\":10000,"), json.Insert(1, "\"result\":true,"),
                json.Replace("\"raw\":", "\"Raw\":"), json[..^1], "null" })
            {
                File.WriteAllText(path, invalid);
                Reject(() => CoreCounters.Open(path), "Malformed, duplicate or non-raw input");
            }
        }
        finally { File.Delete(path); }
    }
}
