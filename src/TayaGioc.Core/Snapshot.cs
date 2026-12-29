namespace TayaGioc.Core;

public sealed record Snapshot(
    string CapturedOn, string CpuName, string Socket, int PhysicalCores, int LogicalCount,
    string Board, string Bios, string Os, string Gpu,
    IReadOnlyList<CoreRow> Cores, IReadOnlyList<DimmRow> Dimms,
    int? PowerPlans, string ActivePowerPlan, bool? WheaAvailable, bool? AmdAcpiActive,
    IReadOnlyList<string> Warnings);

// Both WindowsCore and the logical processor indices are relative to Group.
public sealed record CoreRow(int Group, int WindowsCore, int[] LogicalProcessors, int CacheIndex);

public sealed record DimmRow(
    string Bank, string Locator, string Manufacturer, string PartNumber,
    long CapacityBytes, int? MemoryType, int? ConfiguredSpeed, int? ConfiguredVoltageMv);
