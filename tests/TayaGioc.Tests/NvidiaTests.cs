using TayaGioc.Core;

internal static class NvidiaTests
{
    public static void Run(Action<bool, string> check)
    {
        check(NvidiaFacts.PciId(0x000B10DE) == "10DE:000B", "PCI vendor and device words");
        check(NvidiaFacts.PciId(0xABCD00EF) == "00EF:ABCD", "PCI subsystem ID ordering");
        check(NvidiaFacts.PciId(0) is null && NvidiaFacts.PciId(uint.MaxValue) is null, "Unavailable PCI IDs");
        var target = new NvidiaPciAddress(1, 0, 0x000B10DE, 0xABCD00EF);
        var twin = target with { Bus = 2 };
        check(NvidiaFacts.MatchAdapter(0, target, [twin, target]) == 1, "Match PCI address across provider order");
        check(NvidiaFacts.MatchAdapter(0, target, [target, target]) is null &&
            NvidiaFacts.MatchAdapter(1, target, [target]) is null, "Reject duplicate and ambiguous PCI domain");
        check(NvidiaFacts.MatchAdapter(0, target, [twin, target with { Slot = 1 },
            target with { DeviceId = 0x00AB10DE }, target with { SubsystemId = 0 }]) is null,
            "No NVAPI match with incomplete identifiers or wrong bus, slot or device");
        const string desktop = "NVIDIA GeForce RTX 5070";
        check(NvidiaReference.Find(desktop, "10DE:2F04", 6144, 192) is { BandwidthGBps: 672, Memory: "12 GB GDDR7" },
            "Desktop reference specification lookup");
        check(NvidiaReference.Find(desktop + " Laptop GPU", "10DE:2F04", 6144, 192) is null &&
            NvidiaReference.Find(desktop, "10DE:2D18", 6144, 192) is null &&
            NvidiaReference.Find(desktop, "10DE:2F04", null, 192) is null &&
            NvidiaReference.Find(desktop, "10DE:2F04", 6144, 128) is null,
            "No desktop specification for mismatched or incomplete device identity");
        check(NvidiaFacts.CudaVersion(12080) == "12.8" && NvidiaFacts.CudaVersion(13000) == "13.0",
            "CUDA driver API version encoding");
        check(NvidiaFacts.CudaVersion(-1) is null && NvidiaFacts.CudaVersion(12001) is null, "Invalid CUDA version");
        check(NvidiaFacts.PerformanceState(0) == 0 && NvidiaFacts.PerformanceState(15) == 15 &&
            NvidiaFacts.PerformanceState(32) is null && NvidiaFacts.PerformanceState(null) is null, "P-state bounds");
        check(NvidiaFacts.ClockEvents(null) is null && NvidiaFacts.ClockEvents(0) == "无活动事件",
            "Unsupported clock query differs from inactive events");
        check(NvidiaFacts.ClockEvents(0x044) == "软件功耗限制 · 硬件温控", "Combined clock event flags");
        check(NvidiaFacts.ClockEvents(0x8000000000000001) == "空闲 · 未知位 0x8000000000000000",
            "Unknown high clock event bits");
        check(NvidiaFacts.TransferRate("memclock=900, memtransferratemax=18000, memtransferrate = 1800 ;") == 1800,
            "Explicit memory transfer rate");
        check(NvidiaFacts.TransferRate("memclock=900,memtransferratemax=18000") is null &&
            NvidiaFacts.TransferRate("memtransferrate=0") is null &&
            NvidiaFacts.TransferRate("memtransferrate=1,memtransferrate=1") is null,
            "No inferred, zero or duplicate memory transfer rates");
        check(NvidiaFacts.TheoreticalGBps(16000, 128) == 256 && NvidiaFacts.TheoreticalGBps(null, 128) is null &&
            NvidiaFacts.TheoreticalGBps(16000, 0) is null, "Decimal bandwidth only with valid rate and width");
    }
}
