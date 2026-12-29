namespace TayaGioc.Core;

/// <summary>External work and time matched to package telemetry in one recording.</summary>
public sealed record WorkloadRun
{
    public WorkloadResult Result { get; }
    public double Seconds => (Result.End - Result.Start).TotalSeconds;
    public double Throughput => (double)Result.Completed / Seconds;
    public double CoveredSeconds { get; }
    public int PowerSampleTimes { get; }
    public bool SparsePower => EnergyJoules != null && PowerSampleTimes < 2;
    public double? EnergyJoules { get; }
    public double? JoulesPerUnit { get; }
    public Snapshot? Configuration { get; private init; }
    public string? SnapshotSha256 { get; private init; }
    private readonly (int Group, int Core)[] _cores;

    private WorkloadRun(WorkloadResult result, TimeSpan covered, int powerSampleTimes, double joules, (int, int)[] cores)
    {
        _cores = cores;
        Result = result;
        CoveredSeconds = covered.TotalSeconds;
        PowerSampleTimes = powerSampleTimes;
        if (covered > TimeSpan.Zero) EnergyJoules = joules;
        if (covered == result.End - result.Start) JoulesPerUnit = joules / (double)result.Completed;
    }

    public WorkloadRun WithConfiguration(Snapshot snapshot) => WithConfiguration(snapshot, null);

    public WorkloadRun WithConfigurationFile(string path, CancellationToken token = default)
    {
        var (snapshot, digest) = SnapshotCodec.Open(path, token);
        return WithConfiguration(snapshot, digest);
    }

    internal WorkloadRun WithConfiguration(Snapshot snapshot, string? digest)
    {
        SnapshotCodec.Validate(snapshot);
        if (_cores.Length != 0 && snapshot.Cores.Count != 0 &&
            !_cores.SequenceEqual(snapshot.Cores.Select(c => (c.Group, c.WindowsCore)).Order()))
            throw new InvalidDataException("快照的处理器组或 Windows 核心索引与 CSV 不符。");
        return this with { Configuration = snapshot, SnapshotSha256 = digest };
    }

    internal string? MissingConfiguration()
    {
        if (Configuration is not { } s) return "尚未关联快照";
        if (_cores.Length == 0 || s.Cores.Count == 0) return "缺少可核对的核心拓扑";
        if (!WorkloadResult.Visible(s.CpuName) || !WorkloadResult.Visible(s.Board) ||
            !WorkloadResult.Visible(s.Bios)) return "缺少处理器、主板或 BIOS";
        if (!WorkloadResult.Visible(s.Os) || !WorkloadResult.Visible(s.ActivePowerPlan))
            return "缺少系统或活动电源计划";
        if (s.Dimms.Count == 0 || s.Dimms.Any(d => d.CapacityBytes <= 0 || d.ConfiguredSpeed is not > 0))
            return "缺少内存容量或配置速度";
        return null;
    }

    public string? DifferenceFrom(WorkloadRun reference)
    {
        var a = reference.Result;
        if (Result.Platform != a.Platform) return "平台标识不同";
        if (Result.Workload != a.Workload) return "负载名称不同";
        if (Result.Version != a.Version) return "负载版本不同";
        if (Result.Scenario != a.Scenario) return "工况不同";
        if (Result.Unit != a.Unit) return "完成量单位不同";
        if (Result.Completed != a.Completed) return "完成量不同";
        if (reference.MissingConfiguration() is string missingA) return "A " + missingA;
        if (MissingConfiguration() is string missingB) return "B " + missingB;
        if (ReferenceEquals(reference.Configuration, Configuration)) return null;
        var differences = SnapshotComparison.Compare(reference.Configuration!, Configuration!);
        if (differences.Count == 0) return null;
        string field = differences[0].Field;
        if (field.StartsWith("内存 ", StringComparison.Ordinal)) field = "内存配置";
        return differences.Count == 1 ? $"{field} 不同" : $"{field} 等 {differences.Count} 项不同";
    }

    public static WorkloadRun Match(MetricHistory.Replay replay, WorkloadResult result, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (replay.CsvSha256 != result.CsvSha256)
            throw new InvalidDataException("结果中的 SHA-256 与所选 CSV 不符，请核对原始文件。");
        if (result.Start < replay.Start || result.End > replay.End || result.Start >= result.End)
            throw new InvalidDataException("负载时段必须完整落在 CSV 的起止时间内。");
        if (result.Completed <= 0) throw new InvalidDataException("完成量必须为正数。");

        TimeSpan covered = default;
        double joules = 0;
        int sampleTimes = 0;
        DateTimeOffset? lastValid = null;
        // Find the first sample at or after the start. Keep the preceding
        // frame for interpolation, but never count it as an in-run reading.
        int lo = 0, hi = replay.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (replay.TimeAt(mid) < result.Start) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo; i < replay.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var right = replay.TimeAt(i);
            var power = replay.ValueAt(i, ReplayMetric.PackagePower);
            if (right <= result.End && right != lastValid && power.HasValue)
            {
                lastValid = right;
                sampleTimes++;
            }
            if (i == 0 || right == result.Start) continue;
            var left = replay.TimeAt(i - 1);
            if (right == left) continue;
            if (left >= result.End) break;
            if (right - left > replay.GapThreshold || power is not double p1 ||
                replay.ValueAt(i - 1, ReplayMetric.PackagePower) is not double p0) continue;

            // Clip only after testing the original interval. A short overlap
            // with a gap must not turn a missing span into a valid reading.
            var start = left < result.Start ? result.Start : left;
            var end = right > result.End ? result.End : right;
            double At(DateTimeOffset time) => time == left ? p0 : time == right ? p1 :
                (p0 * (right - time).Ticks + p1 * (time - left).Ticks) / (right - left).Ticks;
            covered += end - start;
            joules += (At(start) + At(end)) * .5 * (end - start).TotalSeconds;
        }
        return new(result, covered, sampleTimes, joules, Enumerable.Range(0, replay.CoreCount).Select(replay.CoreId).Order().ToArray());
    }
}
