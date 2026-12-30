using System.Runtime.InteropServices;

namespace TayaGioc.Core;

/// <summary>Offline analysis of one validated CoreTrial. Each LP has one vote across rounds.</summary>
public static class SingleCoreBaseline
{
    public sealed record Report(string Workload, long TickFrequency, Observation[] Pulses, Processor[] Processors,
        Summary All, Summary LowInterference, CoreEmiSource[] EmiSources, string? EmiReason,
        ResponseCounts AllResponses, ResponseCounts LowInterferenceResponses)
    {
        public string ReportType => "TayaGioc.SingleCoreBaseline";
        public int SchemaVersion => 1;
        public int LowInterferencePulseCount => Pulses.Count(p => p.Activity.LowInterference);
        public int LowInterferenceLogicalCount => LowInterference.Count;
        public string Selection => "两侧边界读取各≤10 ms，线程 CPU 时间和每个 LP 的总计时各为工作时长的 95%–105%，" +
            "目标忙时与线程占比相差≤5 个百分点，兄弟 LP 忙时≤10%，其余 LP 合计≤50%。" +
            "频率要求 APERF 与 MPERF 均前进且整窗速率各≤8 GHz。" +
            "EMI 工作窗包围工作时段，单侧额外时长≤10 ms。工作和空闲两窗各自的设备时长相对主机包络容差 1 ms。" +
            "同一通道名下出现多个来源时，该通道全程留空。";
        public string Scope => "吞吐量按工作起止计时，目标 LP 有效频率按两次 APERF 读取间的整窗计时，含空闲。" +
            "Channels 固定按 P0 的 EMI 核心通道 0–5 列示，DeltaWatts 为工作窗减同次前置空闲窗的均功率。" +
            "通道响应不能单独确认目标核心。仅在全局对应通过时填写 Energy。EMI 采用设备时长，" +
            "核心能量涵盖同核其他活动及首尾开销，不能归因于工作线程。" +
            "线程 CPU 时间与逐 LP 忙时均为累计差，无法还原每次抢占。低干扰筛选独立于频率、能量与候选值。" +
            "OrderCheck 将强响应对照 AMD Core ID 的升序位置和推导槽位，低干扰子集不改变全量映射。" +
            "d[64] 仅比较同次高低读数完整且无缓存冲突的记录。v3 起核对独立起点，旧版首个低读数无前序。" +
            "至少两次时比较高减低中位数和高值两两绝对差中位数。" +
            "全局统计按各 LP 的可用中位数等权汇总，缺测不补零。";
    }

    public sealed record Observation(int Round, int Logical, long Start, long Stop, long Iterations, double WorkMs,
        double MillionIterationsPerSecond, Activity Activity, Clock Clock, Energy Energy, Channel[] Channels,
        bool? LowPriorMatchesPrevious, bool HighPriorMatchesPrevious, SmuPowerCell Low64, SmuPowerCell High64,
        ResponseComparison OrderCheck)
    {
        public string? Effect64Reason => LowPriorMatchesPrevious == false || !HighPriorMatchesPrevious
            ? "更新前缓存与前次副本不一致" : Low64.Reason ?? High64.Reason;
        public double? Effect64 => Effect64Reason == null ? (double?)High64.Value - Low64.Value : null;
        public double? CoreJoulesPerMillionIterations => Energy.Joules * 1e6 / Iterations;
    }

    public sealed record ResponseComparison(int AmdRank, int DerivedSlot, int? EmiWinner, int? SmuWinner)
    {
        public bool? EmiAgrees => EmiWinner.HasValue ? EmiWinner == AmdRank : null;
        public bool? SmuAgrees => SmuWinner.HasValue ? SmuWinner == DerivedSlot : null;
    }

    public sealed record ResponseCounts(Votes Emi, Votes Smu);
    public sealed record Votes(int Agree, int Disagree, int Abstain);

    public sealed record Activity(double BeginMs, double FinishMs, double? ThreadPercent, double? TargetPercent,
        int Sibling, double? SiblingPercent, double? OtherSumPercent, string[] Exclusions)
    {
        public bool LowInterference => Exclusions.Length == 0;
    }

    public sealed record Clock(long Start, long Stop, double WindowMs, ulong? DeltaAperf, ulong? DeltaMperf,
        double? EffectiveMHz, string? Reason);
    public sealed record Energy(int? EmiCore, double? HostMinMs, double? HostMaxMs, double? DeviceMs,
        double? Watts, double? Joules, string? Reason);
    public sealed record Channel(int EmiCore, Energy Work, Energy Idle)
    {
        public double? DeltaWatts => Work.Watts - Idle.Watts;
    }
    public sealed record Processor(int Logical, int WindowsCore, Summary All, Summary LowInterference,
        ChannelSeries[] Channels);
    public sealed record ChannelSeries(int EmiCore, ChannelSummary All, ChannelSummary LowInterference);
    public sealed record ChannelSummary(RepeatMetric Joules, RepeatMetric Watts, RepeatMetric IdleWatts,
        RepeatMetric DeltaWatts);
    public sealed record Summary(int Count, RepeatMetric MillionIterationsPerSecond, RepeatMetric EffectiveMHz,
        RepeatMetric CoreWatts, RepeatMetric CoreJoules, RepeatMetric CoreJoulesPerMillionIterations,
        RepeatMetric Low64, RepeatMetric High64, RepeatMetric Effect64, RepeatMetric RepeatError64,
        bool? EffectExceedsRepeatError64);

    public static Report Analyze(CoreTrial trial)
    {
        var mapping = CoreMapping.Analyze(trial);
        var sources = mapping.EmiSources.ToLookup(s => s.Core);
        var rows = trial.Pulses.Select((p, index) =>
        {
            var prior = mapping.Pulses[index];
            var core = mapping.Cores.Single(c => c.Logical.Contains(p.Logical));
            int sibling = core.Logical.Single(lp => lp != p.Logical);
            int rank = mapping.Cores.Count(c => c.AmdCore < core.AmdCore);
            var channels = Channels(p, sources);
            var energy = core.EmiCore is int id ? channels[id].Work :
                new Energy(null, null, null, null, null, null, mapping.EmiReason ?? "EMI 核心对应关系未确认");
            long hz = trial.TickFrequency;
            double workMs = (p.Stop - p.Start) * 1000d / hz;
            SmuPowerCell Candidate(CoreCopy copy) =>
                SmuPower.Decode(trial.TableVersion, MemoryMarshal.Cast<uint, float>(copy.Current.AsSpan()))!
                    .Cells.Single(c => c.Index == 64);
            return new Observation(p.Round, p.Logical, p.Start, p.Stop, p.Iterations, workMs,
                p.Iterations / (1000 * workMs), Occupancy(p, sibling, hz, workMs), Frequency(p, hz),
                energy, channels, prior.LowPriorMatchesPrevious, prior.HighPriorMatchesPrevious,
                Candidate(p.Low), Candidate(p.High),
                new(rank, core.DerivedSlot, prior.EmiWatts.Winner, prior.SmuGHz.Winner));
        }).ToArray();
        var processors = rows.GroupBy(r => r.Logical).OrderBy(g => g.Key).Select(g =>
        {
            var all = g.ToArray();
            var quiet = all.Where(r => r.Activity.LowInterference).ToArray();
            var channels = Enumerable.Range(0, 6).Select(i =>
                new ChannelSeries(i, MeasureChannel(all, i), MeasureChannel(quiet, i))).ToArray();
            return new Processor(g.Key, trial.Initial.Single(c => c.Logical.Contains(g.Key)).WindowsCore,
                Measure(all), Measure(quiet), channels);
        }).ToArray();
        return new(trial.Workload, trial.TickFrequency, rows, processors,
            ByProcessor(processors.Select(p => p.All)), ByProcessor(processors.Select(p => p.LowInterference)),
            mapping.EmiSources, mapping.EmiReason, CountResponses(rows),
            CountResponses(rows.Where(p => p.Activity.LowInterference).ToArray()));
    }

    private static ResponseCounts CountResponses(Observation[] rows)
    {
        Votes Count(Func<ResponseComparison, bool?> select)
        {
            int agree = rows.Count(p => select(p.OrderCheck) == true);
            int disagree = rows.Count(p => select(p.OrderCheck) == false);
            return new(agree, disagree, rows.Length - agree - disagree);
        }
        return new(Count(c => c.EmiAgrees), Count(c => c.SmuAgrees));
    }

    internal static double? Busy(ProcessorTime first, ProcessorTime last, double elapsedMs, out string? error)
    {
        long idle = last.Idle - first.Idle, kernel = last.Kernel - first.Kernel, user = last.User - first.User;
        // The Windows kernel counter already includes idle time.
        double total = (double)kernel + user;
        error = idle < 0 || kernel < 0 || user < 0 || idle > total ? "计数回退或空闲时间无效" :
            total / (100 * elapsedMs) is < 95 or > 105 ? "计时覆盖超出 95%–105%" : null;
        return error == null ? 100 * (total - idle) / total : null;
    }

    internal static Activity Occupancy(CorePulse p, int sibling, long hz, double workMs)
    {
        var a = p.Begin;
        var b = p.Finish;
        List<string> reasons = [];
        double begin = (a.End - a.Start) * 1000d / hz, finish = (b.End - b.Start) * 1000d / hz;
        if (begin > 10 || finish > 10) reasons.Add("边界读取超过 10 ms");
        double? thread = null;
        if (b.Kernel < a.Kernel || b.User < a.User) reasons.Add("线程 CPU 时间回退");
        else
        {
            thread = ((double)(b.Kernel - a.Kernel) + (b.User - a.User)) / (100 * workMs);
            if (thread is < 95 or > 105) reasons.Add("线程 CPU 时间占比超出 95%–105%");
        }

        double? target = null, partner = null, other = 0;
        for (int i = 0; i < a.Processors.Length; i++)
        {
            double? busy = Busy(a.Processors[i], b.Processors[i], workMs, out string? error);
            if (error != null) reasons.Add($"LP {i} {error}");
            if (i == p.Logical) target = busy;
            else if (i == sibling) partner = busy;
            else other += busy;
        }
        if (target - thread is < -5 or > 5) reasons.Add("目标忙时与线程占比相差超过 5 个百分点");
        if (partner > 10) reasons.Add("同核另一 LP 占用超过 10%");
        if (other > 50) reasons.Add("其余 LP 占用合计超过一个 LP 的 50%");
        return new(begin, finish, thread, target, sibling, partner, other, reasons.ToArray());
    }

    internal static Clock Frequency(CorePulse p, long hz)
    {
        var a = p.Begin;
        var b = p.Finish;
        double ms = (b.AperfTick - a.AperfTick) * 1000d / hz;
        static ulong? Delta(ulong? x, ulong? y) => y > x ? y - x : null;
        ulong? aperf = Delta(a.Aperf, b.Aperf), mperf = Delta(a.Mperf, b.Mperf);
        string? reason = a.Aperf == null || b.Aperf == null || a.Mperf == null || b.Mperf == null
            ? "缺少 APERF 或 MPERF 计数" : aperf == null || mperf == null ? "APERF 或 MPERF 未前进" :
            ms <= 0 || aperf > 8e6 * ms || mperf > 8e6 * ms ? "计时无效或计数速率超过 8 GHz" : null;
        return new(a.AperfTick, b.AperfTick, ms, aperf, mperf, reason == null ? aperf / (1000 * ms) : null, reason);
    }

    private static Channel[] Channels(CorePulse p, ILookup<int, CoreEmiSource> sources)
    {
        var idle = EmiEnergy.Difference(p.Idle, p.Before);
        var work = EmiEnergy.Difference(p.Before, p.After);
        return Enumerable.Range(0, 6).Select(i =>
        {
            // CoreMapping collected all distinct device, slot and metadata identities across the trial.
            if (sources[i].Count() != 1)
            {
                var missing = new Energy(i, null, null, null, null, null,
                    sources.Contains(i) ? "EMI 通道来源改变或有歧义" : "没有对应的 EMI 通道");
                return new Channel(i, missing, missing);
            }
            return new Channel(i, Window(i, p.Before, work, p), Window(i, p.Idle, idle, null));
        }).ToArray();
    }

    private static Energy Window(int core, EmiFrame prior, EmiPower[] readings, CorePulse? work)
    {
        var matches = readings.Where(r => r.Package == 0 && r.Core == core).ToArray();
        if (matches.Length != 1) return new(core, null, null, null, null, null, "缺少唯一的 EMI 通道");
        var power = matches[0];
        if (power.Reason != null) return new(core, null, null, null, null, null, power.Reason);
        var end = power.Reading;
        var start = prior.Readings.Single(r => r.Device == end.Device && r.Channel == end.Channel);
        double Ms(long ticks) => ticks * 1000d / prior.Frequency;
        double min = Ms(end.StartQpc - start.EndQpc), max = Ms(end.EndQpc - start.StartQpc);
        double? device = power.Delta100ns / 10000d;
        string? reason = device < min - 1 || device > max + 1 ? "EMI 设备时长偏离主机包络超过 1 ms" :
            work != null && (start.EndQpc > work.Start || end.StartQpc < work.Stop ||
            Ms(work.Start - start.StartQpc) > 10 || Ms(end.EndQpc - work.Stop) > 10)
            ? "EMI 未包围工作时段或单侧多出超过 10 ms" : null;
        return new(core, min, max, device, reason == null ? power.Watts : null,
            reason == null ? power.DeltaPWh * 3.6e-9 : null, reason);
    }

    private static ChannelSummary MeasureChannel(Observation[] rows, int index)
    {
        RepeatMetric Metric(Func<Channel, double?> read) =>
            RepeatMetric.Measure(rows.Select(r => read(r.Channels[index])));
        return new(Metric(c => c.Work.Joules), Metric(c => c.Work.Watts),
            Metric(c => c.Idle.Watts), Metric(c => c.DeltaWatts));
    }

    private static Summary Measure(Observation[] rows)
    {
        var pairs = rows.Where(r => r.Effect64.HasValue).ToArray();
        var effect = RepeatMetric.Measure(pairs.Select(r => r.Effect64));
        var repeat = RepeatMetric.Measure(pairs.SelectMany((x, i) => pairs.Skip(i + 1)
            .Select(y => (double?)Math.Abs((double)x.High64.Value!.Value - y.High64.Value!.Value))));
        return new(rows.Length, RepeatMetric.Measure(rows.Select(r => (double?)r.MillionIterationsPerSecond)),
            RepeatMetric.Measure(rows.Select(r => r.Clock.EffectiveMHz)), RepeatMetric.Measure(rows.Select(r => r.Energy.Watts)),
            RepeatMetric.Measure(rows.Select(r => r.Energy.Joules)), RepeatMetric.Measure(rows.Select(r => r.CoreJoulesPerMillionIterations)),
            RepeatMetric.Measure(pairs.Select(r => (double?)r.Low64.Value)), RepeatMetric.Measure(pairs.Select(r => (double?)r.High64.Value)),
            effect, repeat, repeat.Count == 0 ? null : effect.Median > repeat.Median);
    }

    private static Summary ByProcessor(IEnumerable<Summary> summaries)
    {
        var used = summaries.Where(s => s.Count > 0).ToArray();
        RepeatMetric Medians(Func<Summary, RepeatMetric> read) => RepeatMetric.Measure(used.Select(s => read(s).Median));
        return new(used.Length, Medians(s => s.MillionIterationsPerSecond), Medians(s => s.EffectiveMHz),
            Medians(s => s.CoreWatts), Medians(s => s.CoreJoules), Medians(s => s.CoreJoulesPerMillionIterations),
            Medians(s => s.Low64), Medians(s => s.High64), Medians(s => s.Effect64), Medians(s => s.RepeatError64), null);
    }
}
