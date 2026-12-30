namespace TayaGioc.Core;

/// <summary>Half-open QPC intervals. An instantaneous event has equal endpoints.</summary>
public sealed record PowerSpan(string Kind, string Track, long Start, long End, string Label,
    int? Frame = null, double? Value = null, string? Reason = null, int? Round = null);

public sealed record PowerMarkers(string ProbeSha256, string SourceSha256, IReadOnlyList<PowerSpan> Spans);

public sealed record PowerAttachment(PowerPhases.Review? Phase, EdcAnalysis.Review? Edc)
{
    public PowerMarkers? Markers => Edc?.Markers ?? Phase?.Markers;

    // Select the protocol from the sidecar itself. A plain v2 probe may also contain extra words.
    public static PowerAttachment Open(PowerProbeFile probe, string path) => (PowerAttachment)PowerReference.Validate(() =>
    {
        using var file = File.OpenRead(path);
        var (json, hash) = PowerReference.Read(file, 512 * 1024);
        using var doc = PowerReference.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("slots", out _))
            return new PowerAttachment(null, EdcAnalysis.Attach(EdcFile.Decode(probe, root, hash)));
        if (file.Length > 64 * 1024) throw new InvalidDataException("相位记录超过 64 KiB。");
        return new PowerAttachment(PowerPhases.Attach(PowerPhaseFile.Decode(probe, root, hash)), null);
    });
}

public sealed record PowerTimeline(string ProbeSha256, string? SourceSha256, long Frequency, long Origin, long End,
    IReadOnlyList<PowerSpan> Spans, IReadOnlyList<EmiFrame> EmiFrames, IReadOnlyList<EmiPower[]> EmiIntervals,
    string? EmiFailure)
{
    public string ReportType => "TayaGioc.PowerTimeline";
    public int SchemaVersion => 1;
    public string Scope => "横轴是主机单调时钟。EMI 轨道按相邻读取结束时标绘制，功率只用设备时间差。" +
        "CCX 分窗与请求间覆盖可重叠，勿累加。d[26]、d[64] 为 PM 候选，不能与能量域混用。";

    public static PowerTimeline Open(string probePath, string? phasePath = null)
    {
        var probe = PowerProbeFile.Open(probePath);
        return Create(PowerExperiment.Analyze(probe), phasePath == null ? null : PowerAttachment.Open(probe, phasePath).Markers);
    }

    public static PowerTimeline Create(PowerExperiment experiment, PowerMarkers? markers = null)
    {
        var probe = experiment.Probe;
        var frames = experiment.Frames;
        long start = frames[0].Source.BeforeTick, end = frames[^1].Source.AfterTick;
        List<PowerSpan> spans = [];
        foreach (var f in frames)
        {
            var r = f.Source;
            spans.Add(new("Request", "PM 请求", r.PmStartTick, r.PmEndTick, $"#{r.Index}", r.Index));
            if (r.Split is { } s)
            {
                spans.Add(new("Before", "CCX 分窗", r.BeforeTick, s.PreEndTick, "前窗", f.Index, f.BeforeWatts));
                spans.Add(new("After", "CCX 分窗", s.PostStartTick, r.AfterTick, "后窗", f.Index, f.AfterWatts));
                if (f.Index > 0)
                    spans.Add(new("Interval", "CCX 请求间", frames[f.Index - 1].Source.Split!.PostStartTick,
                        s.PreEndTick, "CCX", f.Index, f.IntervalWatts, f.IntervalReason));
            }
            else spans.Add(new("Bracket", "CCX 整段", r.BeforeTick, r.AfterTick, "整段", f.Index, f.BracketWatts));
            foreach (var index in new[] { 26, 64 })
            {
                var name = $"d[{index}]";
                spans.Add(new("Candidate", name + " 候选", r.PmStartTick, r.PmEndTick, name, f.Index,
                    index == 26 ? f.D26 : f.D64, index == 26 ?
                    r.Evidence!.Cells.Single(c => c.Index == 26).Reason : f.D64Reason));
            }
            if (probe.ExtraWords.Count != 0)
            {
                foreach (int index in new[] { 220, 278 })
                {
                    var word = probe.ExtraWords[f.Index].Decode(index);
                    spans.Add(new("Candidate", $"d[{index}] 候选", r.PmStartTick, r.PmEndTick, $"d[{index}]",
                        f.Index, word.Value, word.Reason));
                }
            }
        }
        if (markers != null)
        {
            if (markers.ProbeSha256 != probe.Sha256 || markers.Spans.Any(s => s.Start < start || s.End < s.Start || s.End > end))
                throw new InvalidDataException("时标与实验摘要或时间范围不符。");
            spans.AddRange(markers.Spans);
        }
        List<EmiPower[]> readings = [];
        EmiFrame? last = null;
        foreach (var frame in probe.EmiFrames)
        {
            var rows = EmiEnergy.Difference(last, frame);
            readings.Add(rows);
            var prior = last?.Readings.ToDictionary(r => (r.Device, r.Channel));
            foreach (var p in rows)
            {
                var r = p.Reading;
                if (r.EndQpc == 0) continue;
                long left = p.Watts.HasValue ? prior![(r.Device, r.Channel)].EndQpc : r.StartQpc;
                string track = p.Package == null ? $"其他 {r.Device}.{r.Channel}" :
                    p.Core == null ? $"封装 {p.Package}" : $"P{p.Package} 核 {p.Core}";
                spans.Add(new("EMI", "EMI " + track, left, r.EndQpc, r.Name, null, p.Watts, p.Reason, readings.Count - 1));
            }
            last = frame;
        }
        return new(probe.Sha256, markers?.SourceSha256, probe.TickFrequency, start, end,
            spans.AsReadOnly(), probe.EmiFrames, readings.AsReadOnly(), probe.EmiFailure);
    }

    public double Milliseconds(long ticks) => ticks * 1000d / Frequency;

    // A nearest request is a navigation target only. Never use proximity to attach energy to a PM frame.
    public int NearestFrame(long tick)
    {
        long t = Math.Clamp(tick, Origin, End);
        return Spans.Where(s => s.Kind == "Request").MinBy(s => Math.Abs(s.Start - t))!.Frame!.Value;
    }

    public long Coverage(long from, long to, params string[] kinds)
    {
        long edge = Math.Max(Origin, from), covered = 0;
        foreach (var span in Spans.Where(s => kinds.Contains(s.Kind) && s.Reason == null).OrderBy(s => s.Start))
        {
            long a = Math.Max(edge, span.Start), b = Math.Min(to, span.End);
            if (b <= a) continue;
            covered += b - a;
            edge = b;
        }
        return covered;
    }
}
