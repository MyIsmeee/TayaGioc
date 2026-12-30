namespace TayaGioc.Core;

/// <summary>Analyze four-arm, repeat-pulse files. No device access, fitting or offset correction.</summary>
public static class EdcAnalysis
{
    private static readonly int[] Indices = [3, 26, 277, 220, 278];

    public sealed record Review(EdcFile Run, PowerMarkers Markers, object Report);
    private sealed record Window(int Group, int Frame, string Kind, string? Omitted, double? HalfW,
        double? CcxW, double PreW, double D26, Dictionary<int, SmuPowerEvidence.Word> Words)
    {
        public double? RealAE => CcxW.HasValue ? Math.Abs(D26 - CcxW.Value) : null;
        public double? NominalAE => HalfW.HasValue ? Math.Abs(D26 - HalfW.Value) : null;
    }

    public static Review Attach(PowerProbeFile probe, string path) => Attach(EdcFile.Open(probe, path));

    internal static Review Attach(EdcFile run)
    {
        var spans = new List<PowerSpan>();
        foreach (var s in run.Slots)
        {
            if (s.UpdateStart.HasValue)
                spans.Add(new("Update", "SMU 更新", s.UpdateStart.Value, s.UpdateEnd!.Value, s.Kind, s.Frame,
                    Reason: s.PriorMatchesPrevious == false ? "更新前缓存与上次副本不符" : null));
            else if (s.Kind == "C")
                spans.Add(new("Cache", "仅看缓存", s.Q, s.Finish, "C", Reason:
                    s.PriorMatchesPrevious == true ? null : "缓存与前次副本不同"));
            else spans.Add(new("Sham", "中途空等", s.Q, s.Finish, "S"));
        }
        foreach (var pulse in run.Pulses)
            for (int i = 0; i < 2; i++)
                spans.Add(new("Worker", $"负载线程 {i + 1}", pulse.StartTicks[i], pulse.StopTicks[i], pulse.Kind));
        return new(run, new(run.Probe.Sha256, run.Sha256, spans.AsReadOnly()), AnalyzeRuns([run]));
    }

    public static object Analyze(IReadOnlyList<string> paths)
    {
        if (paths.Count is < 2 or > 16 || paths.Count % 2 != 0)
            throw new InvalidDataException("请按采集顺序提供 1–8 对分窗报告和 EDC 实验记录。");
        List<EdcFile> runs = [];
        for (int i = 0; i < paths.Count; i += 2)
        {
            var run = EdcFile.Open(PowerProbeFile.Open(paths[i]), paths[i + 1]);
            if (runs.Count > 0)
            {
                var previous = runs[^1];
                if (run.Group <= previous.Group || !run.Probe.Follows(previous.Probe) ||
                    run.ExperimentId != previous.ExperimentId || run.Workload != previous.Workload)
                    throw new InvalidDataException("实验标识、负载、平台或组间时序不符。");
            }
            runs.Add(run);
        }
        return AnalyzeRuns(runs);
    }

    private static IEnumerable<Window> Windows(EdcFile run)
    {
        foreach (var s in run.Slots.Where(s => s.Frame.HasValue))
        {
            int frame = s.Frame!.Value;
            var f = run.Probe.Frames[frame];
            var e = f.Evidence!;
            var d3 = e.Power.Cells.Single(c => c.Index == 3);
            var words = e.Cells.Where(c => c.Index is 26 or 277).ToDictionary(c => c.Index);
            words.Add(3, new(3, d3.RawBits, d3.Value, d3.Reason));
            foreach (int i in new[] { 220, 278 }) words.Add(i, run.Probe.ExtraWords[frame].Decode(i));
            double? actual = frame == 0 ? null : PowerRequestIntervals.Measure(run.Probe, frame).Energy.AverageWatts;
            string? omitted = null;
            double? alternative = null;
            if (s.Slot > 0 && run.Slots[s.Slot - 1] is { Frame: null } mid)
            {
                omitted = mid.Kind;
                alternative = CcxEnergy.BetweenRequests(run.Probe.EnergyUnit, mid.C, s.B,
                    (s.Pre - mid.Post) * 1000d / run.Probe.TickFrequency).AverageWatts;
            }
            yield return new(run.Group, frame, s.Kind, omitted, alternative, actual,
                f.Split!.BeforeRequest.AverageWatts!.Value, words[26].Value!.Value, words);
        }
    }

    private static object Candidate(int index, IReadOnlyList<EdcFile> runs, Window[] frames, bool quality)
    {
        double? Value(Window w) => w.Words[index].Value;
        var intervals = frames.Where(w => w.Frame != 0).ToArray();
        RepeatMetric Error(Func<Window, double?> reference) => RepeatMetric.Measure(intervals.Select(w =>
            Value(w) - reference(w) is double diff ? (double?)Math.Abs(diff) : null));
        var errors = Error(w => w.CcxW);
        int within = intervals.Count(w => Value(w) - w.CcxW is double d && Math.Abs(d) <= 1);
        var contrast = runs.SelectMany(run => run.Slots.Where(s => s.Slot >= 2 && (s.Slot - 2) % 4 == 2 &&
            s.Kind is "R" or "D").Select(s =>
        {
            var mid = frames.Single(w => w.Group == run.Group && w.Frame == s.Frame);
            var end = frames.Single(w => w.Group == run.Group && w.Frame == run.Slots[s.Slot + 1].Frame);
            double sign = run.LagMs > 1600 ? 1 : -1;
            var delta = sign * (Value(mid) - Value(end));
            var reference = sign * (mid.CcxW - end.CcxW);
            return new
            {
                run.Group, s.Kind, Difference = delta, CcxDifference = reference,
                SameDirection = delta * reference > 0,
                AE = delta - reference is double d ? (double?)Math.Abs(d) : null
            };
        })).ToArray();
        var amplitude = RepeatMetric.Measure(contrast.Select(x => x.AE));
        int agree = contrast.Count(x => x.SameDirection);
        return new
        {
            Values = RepeatMetric.Measure(frames.Select(Value)),
            UniqueRaw = frames.Select(w => w.Words[index].RawBits).Distinct().Count(),
            SameRaw26 = frames.Count(w => w.Words[index].RawBits == w.Words[26].RawBits),
            AbsVs26 = Error(w => w.D26), AbsVsPre = Error(w => w.PreW),
            AbsVsCCX = errors, Within1 = within,
            Compatible = errors.Count == 120 && quality ? within >= 108 && errors.Median <= .5 : (bool?)null,
            Contrast = contrast, ContrastAE = amplitude, Agree = agree,
            ContrastCompatible = amplitude.Count == 16 && quality ? agree >= 12 && amplitude.Median <= 1 : (bool?)null
        };
    }

    private static object AnalyzeRuns(IReadOnlyList<EdcFile> runs)
    {
        var windows = runs.SelectMany(Windows).ToArray();
        var files = runs.Select(run => new
        {
            run.Group, run.LagMs, ProbeSha256 = run.Probe.Sha256, EdcSha256 = run.Sha256,
            PriorChanged = run.Slots.Where(s => s.PriorMatchesPrevious == false).Select(s => s.Slot).ToArray(),
            Copies = run.Slots.Select(s => new { s.Slot, s.Frame, s.Kind, s.Q, s.Finish, s.UpdateStart,
                s.UpdateEnd, s.PriorMatchesPrevious }).ToArray()
        }).ToArray();
        var boundary = RepeatMetric.Measure(windows.Select(w => w.RealAE));
        var omitted = new[] { "S", "C" }.ToDictionary(k => k, k =>
        {
            var rows = windows.Where(w => w.Omitted == k).ToArray();
            return new { Real = RepeatMetric.Measure(rows.Select(w => w.RealAE)),
                Nominal = RepeatMetric.Measure(rows.Select(w => w.NominalAE)),
                Wins = rows.Count(w => w.RealAE < w.NominalAE) };
        });
        bool quality = files.All(f => f.PriorChanged.Length == 0) && boundary.Count == runs.Count * 15;
        bool control = boundary.Count == 120 && boundary.Median <= .5 && omitted.Values.All(x => x.Wins >= 6);
        return new
        {
            ReportType = "TayaGioc.EdcAnalysis", SchemaVersion = 1, runs[0].ExperimentId, runs[0].Workload,
            Scope = "所有候选按原尺度核对同组相邻实读的 CCX 均功率。匹配不证明计量域或来源独立。" +
                "缓存与空等不产生新帧。额外候选缺测会保留原码及原因。组数不足或资料不全时相应判据为空。",
            Runs = files, Quality = quality, Windows = windows,
            Boundaries = new { AllAE = boundary, Omitted = omitted, PassControl = runs.Count == 8 ? (bool?)control : null },
            Candidates = Indices.ToDictionary(i => i, i => Candidate(i, runs, windows, quality)),
            Peak = EdcPeak.Analyze(runs, control, quality)
        };
    }
}
