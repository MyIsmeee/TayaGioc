namespace TayaGioc.Core;

public sealed record ProcessorTime(long Idle, long Kernel, long User);

public sealed record CoreBoundary(long Start, CpuThreadId Identity, ProcessorTime[] Processors,
    long Kernel, long User, ulong? Aperf, long AperfTick, ulong? Mperf, long End);

public sealed record CoreCopy(long Start, long End, uint Ccd, uint Fuse, uint[] Prior, uint[] Current);

public sealed record CorePulse(int Round, int Logical, EmiFrame Idle, CoreCopy Low, EmiFrame Before,
    CoreBoundary Begin, long Start, CoreCopy High, long Stop, CoreBoundary Finish,
    EmiFrame After, long Iterations, uint Checksum);

public sealed record CoreTrial(int SchemaVersion, string Workload, string CpuName, CpuSignature Signature,
    uint SmuVersion, uint TableVersion, long TickFrequency, CpuCoreMap[] Initial, CpuCoreMap[] Final,
    CorePulse[] Pulses);
