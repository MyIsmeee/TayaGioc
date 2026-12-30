namespace TayaGioc.Core;

public sealed record ProcessorTime(long Idle, long Kernel, long User);

public sealed record CoreBoundary(long Start, CpuThreadId Identity, ProcessorTime[] Processors,
    long Kernel, long User, ulong? Aperf, long AperfTick, ulong? Mperf, long End);

public sealed record CoreCopy(long Start, long End, uint Ccd, uint Fuse, uint[] Prior, uint[] Current);

public sealed record CoreIdleWindow(long Start, ProcessorTime[] Before, long End, ProcessorTime[] After);

public sealed record CoreThermal(long Tick, uint Raw)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public double Celsius => (Raw >> 21) * .125 - ((Raw & 0x80000) != 0 ? 49 : 0);
}

public sealed record CorePreparation(long WaitStart, int SkippedWindows, CoreCopy Anchor,
    CoreThermal Before, CoreThermal After);

public sealed record CorePulse(int Round, int Logical, EmiFrame Idle, CoreCopy Low, EmiFrame Before,
    CoreBoundary Begin, long Start, CoreCopy High, long Stop, CoreBoundary Finish,
    EmiFrame After, long Iterations, uint Checksum)
{
    // v1 contains no processor times for the interval preceding the work.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CoreIdleWindow? IdleWindow { get; init; }

    // v4 stores only the leading background processes over the work envelope.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProcessActivity[]? Background { get; init; }

    // v3 resets the PM reference after waiting. Each skipped idle window consumed one EMI frame.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CorePreparation? Preparation { get; init; }
}

public sealed record CoreTrial(int SchemaVersion, string Workload, string CpuName, CpuSignature Signature,
    uint SmuVersion, uint TableVersion, long TickFrequency, CpuCoreMap[] Initial, CpuCoreMap[] Final,
    CorePulse[] Pulses);
