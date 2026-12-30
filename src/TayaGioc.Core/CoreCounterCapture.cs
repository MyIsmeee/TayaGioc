using System.Text.Json.Serialization;

namespace TayaGioc.Core;

// The original two capture formats use lowercase outer keys and the existing
// PascalCase CPU and EMI records. Do not change the serializer's global policy.
public sealed record CoreCounterPoint(
    [property: JsonPropertyName("id")] CpuThreadId Id,
    [property: JsonPropertyName("start")] long Start,
    [property: JsonPropertyName("raw")] ulong Raw,
    [property: JsonPropertyName("end")] long End);

public sealed record CoreCounterRound(
    [property: JsonPropertyName("before")] CoreCounterPoint[] Before,
    [property: JsonPropertyName("frame")] EmiFrame Frame,
    [property: JsonPropertyName("after")] CoreCounterPoint[] After);

public sealed record CoreCounterCapture(
    [property: JsonPropertyName("frequency")] long Frequency,
    [property: JsonPropertyName("signature")] CpuSignature Signature,
    [property: JsonPropertyName("initial")] CpuCoreMap[] Initial,
    [property: JsonPropertyName("final")] CpuCoreMap[] Final,
    [property: JsonPropertyName("units")] ulong[] Units,
    [property: JsonPropertyName("rounds")] CoreCounterRound[] Rounds);

public sealed record CoreCounterReport(string? Sha256, CpuSignature Signature, long Frequency, CpuCoreMap[] Cores,
    ulong Unit, int Exponent, CoreEmiSource[] EmiSources, CoreCounterEnvelope[] Rounds, CoreCounterInterval[] Intervals,
    CoreCounterQuantization Quantization, CoreCounterScale Esu, CoreCounterScale Candidate15)
{
    public string ReportType => "TayaGioc.CoreCounters";
    public int SchemaVersion => 1;
    public string Selection => "每个相邻窗两端读取各≤20 ms，计数连续且六个 EMI 核心通道完整。" +
        "前后半各至少 12 窗，两侧 SMT 分开。四组各比较 720 种排列，最优须唯一且相同。" +
        "各核单独选择须与排列一致，平均绝对差≤0.02 J 且不超过该行次名的一半。" +
        "15 µJ 假设另要求全部相邻窗的六通道能量增量距该尺度的整数倍≤1 pWh。" +
        "内外界各放宽 2 个计数，仅作诊断。";
    public string Scope => "行按 Windows 核心编号排序，列按 EMI P0 核心通道 0–5 排序。两条 SMT 线程共享核心计数，" +
        "相邻窗共享端点。ESU 取自 C001_0299，15 µJ 仅为 EMI 报告尺度假设，33 轮结果仅供探索。" +
        "不校准物理能量，不证明来源独立，也不回填其他会话、SMU 槽位或线程能耗。";
}

public sealed record CoreCounterEnvelope(int Index, long Start, long End, double Milliseconds, string[] Exclusions);
public sealed record CoreCounterRange(int Logical, ulong? Inner, ulong? Outer, string? Reason);
public sealed record CoreCounterDelta(int EmiCore, ulong? DeltaPWh, ulong? Delta100ns, double? DistancePWh, string? Reason);
public sealed record CoreCounterInterval(int Index, int Half, CoreCounterRange[] Counts, CoreCounterDelta[] Emi,
    string[] Exclusions)
{
    public bool Included => Exclusions.Length == 0;
}

public sealed record CoreCounterQuantization(int Expected, int Count, double? MaxPWh, bool Passed, string? Reason);
public sealed record CoreCounterScale(double JoulesPerCount, CoreCounterSubset[] Subsets, int[]? Assignment,
    string[] Exclusions)
{
    public bool Passed => Assignment != null;
}

public sealed record CoreCounterSubset(int Half, int Side, int Count, int[]? Best, int[]? Second, bool? Unique,
    double? MaeJ, double? SecondMaeJ, CoreCounterRow[] Rows, CoreCounterBounds? Bounds, string[] Exclusions)
{
    public bool Passed => Exclusions.Length == 0;
}

public sealed record CoreCounterRow(int WindowsCore, int Logical, int Assigned, int? Independent, double MaeJ,
    double NextJ, double[] AllJ, string[] Exclusions);
public sealed record CoreCounterBounds(int Hits, int UnexpandedMisses, double MaxOutsideCounts, CoreCounterMiss[] Misses);
public sealed record CoreCounterMiss(int Interval, int Logical, int EmiCore, ulong Inner, ulong Outer, ulong DeltaPWh);
