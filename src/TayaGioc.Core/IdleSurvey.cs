using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

public sealed record IdleSample(int Slot, long Start, long End, ProcessorTime[] Processors);
public sealed record ProcessActivity(string Name, bool Observer, long Start, long End, long Before100ns, long After100ns);
public sealed record IdleSurvey(int SchemaVersion, long TickFrequency, int[][] Pairs,
    IdleSample[] Samples, int UnmatchedBefore, int UnmatchedAfter, ProcessActivity[] Sources)
{
    public const int Intervals = 480;
    public const int PerSecond = 4;

    public static IdleReport Open(string path)
    {
        var (json, hash) = PowerReference.Read(path, 2 * 1024 * 1024);
        try
        {
            var survey = JsonSerializer.Deserialize<IdleSurvey>(json, new JsonSerializerOptions
            {
                RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                AllowDuplicateProperties = false, MaxDepth = 12
            }) ?? throw new InvalidDataException("缺少空闲采样。");
            return survey.Analyze() with { SourceSha256 = hash };
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("请检查空闲采样的字段、类型、重复键和必需原码。", ex);
        }
    }

    public void Validate()
    {
        if (SchemaVersion != 1 || TickFrequency is < 1000 or > 10_000_000_000 ||
            Pairs?.Length != 6 || Pairs.Any(x => x?.Length != 2) ||
            !Pairs.SelectMany(x => x).Order().SequenceEqual(Enumerable.Range(0, 12)) ||
            Samples?.Length != Intervals + 1 || Samples[0] is not { Slot: 0, Start: >= 0 } ||
            UnmatchedBefore < 0 || UnmatchedAfter < 0 || Sources == null || Sources.Length > 13)
            throw new InvalidDataException("需要单组六核十二线程的完整空闲记录。");
        long origin = Samples[0].Start, last = origin;
        foreach (var (i, s) in Samples.Index())
        {
            if (s is not { Processors.Length: 12 } || s.Processors.Any(p =>
                p is not { Idle: >= 0, Kernel: >= 0, User: >= 0 } || p.Idle > p.Kernel) ||
                s.Start < last || s.End < s.Start || i > 0 && s.End == last || s.End - origin > 300 * TickFrequency ||
                i > 0 && (s.Slot != (last - origin) * PerSecond / TickFrequency + 1 ||
                s.Start - origin < Due(s.Slot)))
                throw new InvalidDataException("空闲计时缺失、时标逆序或计划时点不符。");
            last = s.End;
        }
        if (Sources.Any(p => p is not { Name.Length: > 0 and <= 256, Start: >= 0, Before100ns: >= 0 } ||
            p.Name.Any(char.IsControl) || p.Start > origin || p.End < last || p.After100ns < p.Before100ns ||
            p.End - p.Start > 360 * TickFrequency) || Sources.Count(p => p.Observer) > 1)
            throw new InvalidDataException("后台进程记录或覆盖时间无效。");
    }

    private long Due(int slot) => (slot * TickFrequency + PerSecond - 1) / PerSecond;
    private double Ms(long ticks) => ticks * 1000d / TickFrequency;

    public IdleReport Analyze()
    {
        Validate();
        long origin = Samples[0].Start;
        var delays = Samples.Skip(1).Select(s => Ms(s.Start - origin - Due(s.Slot))).Order().ToArray();
        var windows = Enumerable.Range(1, Intervals).Select(i => Window(i - 1, i)).ToArray();
        var full = Enumerable.Range(5, Intervals - 4).Select(i => Window(i - 5, i)).ToArray();
        var processors = Pairs.SelectMany(x => new[] { Summarize(x[0], x[1]), Summarize(x[1], x[0]) })
            .OrderBy(x => x.Logical).ToArray();
        return new(null, Ms(Samples[^1].End - origin), Samples[^1].Slot - Intervals,
            new(Rank(50), Rank(95), Rank(99), delays[^1]), windows, processors,
            UnmatchedBefore, UnmatchedAfter, Sources.Select(p => new IdleSource(p.Name, p.Observer,
                Ms(p.End - p.Start), (p.After100ns - p.Before100ns) / 10000d)).OrderByDescending(p => p.CpuMs).ToArray());

        double Rank(int percent) => delays[(delays.Length * percent + 99) / 100 - 1];

        IdleInterval Window(int start, int end)
        {
            var a = Samples[start];
            var b = Samples[end];
            double ms = Ms(b.End - a.End);
            var busy = new double?[12];
            List<string> reasons = [];
            if (b.Slot - a.Slot != end - start || ms < 200 * (end - start) || ms > 300 * (end - start))
                reasons.Add("跳过计划时点或时长偏离超过 20%");
            if (Ms(a.End - a.Start) > 10 || Ms(b.End - b.Start) > 10) reasons.Add("计时读取超过 10 ms");
            for (int lp = 0; lp < 12; lp++)
            {
                busy[lp] = SingleCoreBaseline.Busy(a.Processors[lp], b.Processors[lp], ms, out var error);
                if (error != null) reasons.Add($"LP {lp} {error}");
            }
            return new(end, ms, Ms(b.Start - origin - Due(b.Slot)), busy,
                reasons.Count == 0 ? busy.Sum() : null, reasons.ToArray());
        }

        IdleProcessor Summarize(int lp, int sibling)
        {
            bool Quiet(IdleInterval w) => w.TotalPercent <= 50 && w.Busy[lp] <= 10 && w.Busy[sibling] <= 10;
            double run = 0, longest = 0;
            foreach (var w in windows)
            {
                run = Quiet(w) ? run + w.Milliseconds : 0;
                longest = Math.Max(run, longest);
            }
            // A gate ending at sample i predicts a disjoint interval [i, i+5].
            // Successive predictions overlap. Never count unknown follow-ups as failures.
            IdlePrediction Predict(int length)
            {
                int attempts = 0, known = 0, passed = 0;
                for (int i = length; i <= Intervals - 5; i++)
                {
                    int j = i - length;
                    while (j < i && Quiet(windows[j])) j++;
                    if (j != i) continue;
                    attempts++;
                    if (!full[i].TotalPercent.HasValue) continue;
                    known++;
                    if (Quiet(full[i])) passed++;
                }
                return new(length, attempts, known, passed);
            }
            // Adjacent long windows share one endpoint. Greedy earliest finish gives
            // the largest number of disjoint pairs, without stitching separate runs.
            int candidates = 0, knownPairs = 0, quietPairs = 0, disjoint = 0, available = 0;
            for (int i = 0; i + 5 < full.Length; i++)
            {
                if (!Quiet(full[i])) continue;
                candidates++;
                var next = full[i + 5];
                if (next.TotalPercent == null) continue;
                knownPairs++;
                if (!Quiet(next)) continue;
                quietPairs++;
                if (i < available) continue;
                disjoint++;
                available = next.EndIndex;
            }
            return new(lp, sibling, windows.Count(Quiet), longest, full.Count(w => w.TotalPercent.HasValue),
                full.Count(Quiet), full.Count(w => w.TotalPercent.HasValue && w.Busy[sibling] > 10),
                RepeatMetric.Measure(full.Select(w => w.TotalPercent.HasValue ? w.Busy[lp] : null)),
                [Predict(1), Predict(2), Predict(4)], new(candidates, knownPairs, quietPairs, disjoint));
        }
    }
}

public sealed record IdleInterval(int EndIndex, double Milliseconds, double LateMs, double?[] Busy,
    double? TotalPercent, string[] Reasons);
public sealed record IdlePrediction(int Consecutive, int Candidates, int KnownNext, int QuietNext);
public sealed record IdlePairs(int Candidates, int KnownNext, int QuietNext, int DisjointPairs);
public sealed record IdleProcessor(int Logical, int Sibling, int QuietIntervals, double LongestQuietMs,
    int KnownFull, int QuietFull, int SiblingBusyFull, RepeatMetric BusyPercent, IdlePrediction[] Predictions,
    IdlePairs AfterFull);
public sealed record IdleDelay(double P50, double P95, double P99, double Maximum);
public sealed record IdleSource(string Name, bool Observer, double Milliseconds, double CpuMs)
{
    public double SingleLpPercent => CpuMs * 100 / Milliseconds;
}
public sealed record IdleReport(string? SourceSha256, double ElapsedMs, int SkippedSlots, IdleDelay WakeDelayMs,
    IdleInterval[] Intervals, IdleProcessor[] Processors, int UnmatchedBefore, int UnmatchedAfter, IdleSource[] Sources)
{
    public string ReportType => "TayaGioc.IdleSurvey";
    public int UnknownIntervals => Intervals.Count(w => w.TotalPercent == null);
    public string Scope => "唤醒延迟按主机计划时点计算，含定时器和调度开销。相邻预测重叠，缺测打断连续安静。" +
        "AfterFull 按两个相邻的五周期窗判断安静能否延续。自然活动不能预测工作时的调度。" +
        "进程 CPU 时间按各自首尾计数计算，不能定位到某条 LP 或归因于某次唤醒。";
}
