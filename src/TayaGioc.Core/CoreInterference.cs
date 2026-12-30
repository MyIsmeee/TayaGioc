namespace TayaGioc.Core;

public sealed record WorkTrace(int Index, int Logical, int? BusiestOther, double? BusiestPercent,
    double? StartDelayMs, double? ReadMs, double? TailMs, int? SlowDevice, double? SlowCallMs,
    bool? LowCache, bool HighCache);

public sealed record CoreReadiness(int WindowsCore, int[] Logical, int[] Qualified, int[] Synchronized,
    int Needed, int? FirstGap, int? FirstConflict);

public sealed record BackgroundLeader(string Name, int Count, int Example);

/// <summary>Account for work and device latency separately, using the original host clock.</summary>
public sealed record CoreInterference(WorkTrace[] Work, CoreReadiness[] Cores, int OtherBusy, int SiblingBusy,
    int LowConflicts, int HighConflicts, double? TailP95Ms, int? WorstTail)
{
    public int Ready => Cores.Count(c => c.Needed == 0);
    public int Needed => Cores.Sum(c => c.Needed);
    public int LongTails => Work.Count(w => w.TailMs > 10);
    public int Timed => Work.Count(w => w.TailMs != null);

    // Keep names out of the serialized report. A tie between processes has no unique leader.
    public static BackgroundLeader[] Leaders(CoreTrial trial, SingleCoreBaseline.Report baseline)
    {
        List<(int Index, string Name)> leaders = [];
        foreach (var (index, p) in trial.Pulses.Index())
        {
            if (baseline.Pulses[index].Activity.LowInterference || p.Background is not { Length: > 0 } sources) continue;
            long max = sources.Max(s => s.After100ns - s.Before100ns);
            var top = sources.Where(s => s.After100ns - s.Before100ns == max).ToArray();
            if (top.Length == 1) leaders.Add((index, top[0].Name));
        }
        return leaders.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BackgroundLeader(g.Key, g.Count(), g.First().Index))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Example).ToArray();
    }
    public string Scope => "两条同核 LP 各至少两次双窗合格才有核心重复基线。EMI 尾延迟从工作结束到最后一台设备调用结束，" +
        "含等待和串行读取。单次调用也包含被调度出去的时间。最忙的其他 LP 排除目标和同胞，无法识别进程。缓存变化无法确定读取者。";

    internal static CoreInterference Measure(CoreTrial trial, SingleCoreBaseline.Report baseline, CorePulseQuality[] quality)
    {
        double Ms(long ticks) => ticks * 1000d / trial.TickFrequency;
        var work = trial.Pulses.Select((p, i) =>
        {
            var b = baseline.Pulses[i];
            int? busiest = null;
            double? peak = null;
            if (b.Activity.OtherSumPercent.HasValue)
            {
                for (int lp = 0; lp < 12; lp++)
                {
                    if (lp == p.Logical || lp == b.Activity.Sibling) continue;
                    var busy = SingleCoreBaseline.Busy(p.Begin.Processors[lp], p.Finish.Processors[lp], b.WorkMs, out _);
                    if (busy > (peak ?? 0)) { busiest = lp; peak = busy; }
                }
            }
            // Several channels can share a single IOCTL. Never sum per-channel times.
            var calls = p.After.Readings.Where(r => r.Name.Length > 0).DistinctBy(r => r.Device).ToArray();
            var slow = calls.MaxBy(r => r.EndQpc - r.StartQpc);
            long? start = calls.Min(r => (long?)r.StartQpc);
            long? end = calls.Max(r => (long?)r.EndQpc);
            return new WorkTrace(i, p.Logical, busiest, peak, start.HasValue ? Ms(start.Value - p.Stop) : null,
                end.HasValue ? Ms(end.Value - start!.Value) : null, end.HasValue ? Ms(end.Value - p.Stop) : null,
                slow?.Device, slow == null ? null : Ms(slow.EndQpc - slow.StartQpc),
                b.LowPriorMatchesPrevious, b.HighPriorMatchesPrevious);
        }).ToArray();
        var cores = trial.Initial.OrderBy(c => c.WindowsCore).Select(c =>
        {
            var ids = c.Logical.Order().ToArray();
            var counts = ids.Select(lp => quality.Count(p => p.Logical == lp && p.Comparable)).ToArray();
            var sync = ids.Select(lp => quality.Count(p => p.Logical == lp && p.Synchronized)).ToArray();
            var rows = quality.Where(p => ids.Contains(p.Logical)).ToArray();
            int? gap = rows.FirstOrDefault(p => !p.Comparable && counts[Array.IndexOf(ids, p.Logical)] < 2)?.Index;
            int? conflict = rows.FirstOrDefault(p => work[p.Index].LowCache == false || !work[p.Index].HighCache)?.Index;
            return new CoreReadiness(c.WindowsCore, ids, counts, sync, counts.Sum(n => Math.Max(0, 2 - n)), gap, conflict);
        }).ToArray();
        var timed = work.Where(w => w.TailMs.HasValue).OrderBy(w => w.TailMs).ToArray();
        return new(work, cores, baseline.Pulses.Count(p => p.Activity.OtherSumPercent > 50),
            baseline.Pulses.Count(p => p.Activity.SiblingPercent > 10), work.Count(w => w.LowCache == false),
            work.Count(w => !w.HighCache), timed.Length == 0 ? null : timed[(95 * timed.Length - 1) / 100].TailMs,
            timed.LastOrDefault()?.Index);
    }
}
