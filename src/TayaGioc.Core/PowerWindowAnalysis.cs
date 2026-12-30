using System.Text.Json;

namespace TayaGioc.Core;

/// <summary>Keep temporal association with CCX counters separate from same-table arithmetic.</summary>
public static class PowerWindowAnalysis
{
    public static object Analyze(PowerProbeFile probe)
    {
        double Ms(long ticks) => ticks * 1000d / probe.TickFrequency;
        var samples = probe.Frames.Select(f => f.Evidence!).ToArray();
        var frames = probe.Frames.Select(f =>
        {
            var e = f.Evidence!;
            var split = f.Split;
            return new
            {
                f.Index, f.PmStart, f.PmEnd,
                RequestMs = Ms(f.PmEndTick - f.PmStartTick),
                RequestUtcMs = (f.PmEnd - f.PmStart).TotalMilliseconds,
                BracketMs = Ms(f.AfterTick - f.BeforeTick),
                BracketWatts = f.Energy.AverageWatts,
                BeforeMs = split == null ? (double?)null : Ms(split.PreEndTick - f.BeforeTick),
                BeforeWatts = split?.BeforeRequest.AverageWatts,
                ExcludedMs = split == null ? (double?)null : Ms(split.PostStartTick - split.PreEndTick),
                AfterMs = split == null ? (double?)null : Ms(f.AfterTick - split.PostStartTick),
                AfterWatts = split?.AfterRequest.AverageWatts,
                D3 = (double?)e.Power.Cells.Single(c => c.Index == 3).Value,
                D26 = (double?)e.Cells.Single(c => c.Index == 26).Value,
                D277 = (double?)e.Cells.Single(c => c.Index == 277).Value
            };
        }).ToArray();
        var common = frames.Where(f => f.D3 > 0 && f.D26 > 0 && f.D277 > 0).ToArray();
        var d3 = common.Select(f => f.D3!.Value).ToArray();
        var d26 = common.Select(f => f.D26!.Value).ToArray();
        var d277 = common.Select(f => f.D277!.Value).ToArray();
        object? Correlations(IEnumerable<double?> readings)
        {
            var watts = readings.OfType<double>().ToArray();
            if (watts.Length != common.Length || watts.Length == 0) return null;
            return new
            {
                Count = watts.Length,
                D3 = PowerRelations.Pearson(d3, watts),
                D26 = PowerRelations.Pearson(d26, watts),
                D277 = PowerRelations.Pearson(d277, watts)
            };
        }

        var result = new
        {
            ReportType = "TayaGioc.PowerWindowAnalysis", SchemaVersion = 1,
            ProbeSha256 = probe.Sha256, probe.CpuName, probe.SmuVersion, probe.TableVersion, probe.DisabledMask,
            Scope = "整段与前后窗功率均来自 L3 CCX 能量差分。分窗排除两次内部计数之间的时段，不能与整段相加。" +
                "相关系数只用三个候选均为正的共同帧，至少三帧且双方有变化。不能据此确定固件采样时刻、窗口长度或计量域。",
            Frames = frames,
            CcxPearsonR = new
            {
                Bracket = Correlations(common.Select(f => f.BracketWatts)),
                Before = Correlations(common.Select(f => f.BeforeWatts)),
                After = Correlations(common.Select(f => f.AfterWatts))
            },
            Comparison = PowerComparison.Analyze(samples),
            Relations = PowerRelations.Analyze(samples),
            Joint = PowerJointAnalysis.Analyze(samples),
            Exceptions = PowerExceptions.Analyze(samples),
            Intervals = PowerRequestIntervals.Analyze([probe]),
            Peak = PowerPeakAnalysis.Analyze(probe)
        };
        if (probe.ExtraWords.Count == 0) return result;
        var extended = JsonSerializer.SerializeToNode(result)!.AsObject();
        extended["Extended"] = JsonSerializer.SerializeToNode(probe.ExtraWords.Select(w =>
            new { w.Index, D220 = w.Decode(220), D278 = w.Decode(278) }));
        return extended;
    }
}
