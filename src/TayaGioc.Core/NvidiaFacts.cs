using System.Globalization;

namespace TayaGioc.Core;

// NVAPI exposes bus and slot, but no PCI domain through these queries.
public readonly record struct NvidiaPciAddress(uint Bus, uint Slot, uint DeviceId, uint SubsystemId);

/// <summary>Published desktop specifications. Never used to fill missing telemetry.</summary>
public sealed record NvidiaReference(string Memory, int BandwidthGBps, int TensorGeneration, int RayTracingGeneration,
    string GraphicsApis, bool ResizableBarSupport)
{
    // https://www.nvidia.com/en-us/geforce/graphics-cards/compare/
    // https://download.nvidia.com/XFree86/Linux-x86_64/615.78.08/README/supportedchips.html
    public static NvidiaReference? Find(string? name, string? pciId, int? cores, int? width)
    {
        static NvidiaReference Desktop50(string memory, int bandwidth) =>
            new(memory, bandwidth, 5, 4, "DirectX 12 Ultimate · Vulkan 1.4 · OpenGL 4.6", true);
        return (name, pciId, cores, width) switch
        {
            ("NVIDIA GeForce RTX 5090", "10DE:2B85", 21760, 512) => Desktop50("32 GB GDDR7", 1792),
            ("NVIDIA GeForce RTX 5080", "10DE:2C02", 10752, 256) => Desktop50("16 GB GDDR7", 960),
            ("NVIDIA GeForce RTX 5070 Ti", "10DE:2C05", 8960, 256) => Desktop50("16 GB GDDR7", 896),
            ("NVIDIA GeForce RTX 5070", "10DE:2F04" or "10DE:2C09", 6144, 192) => Desktop50("12 GB GDDR7", 672),
            ("NVIDIA GeForce RTX 5060 Ti", "10DE:2D04", 4608, 128) => Desktop50("8 / 16 GB GDDR7", 448),
            ("NVIDIA GeForce RTX 5060", "10DE:2D05" or "10DE:2F06", 3840, 128) => Desktop50("8 GB GDDR7", 448),
            ("NVIDIA GeForce RTX 5050", "10DE:2D83", 2560, 128) => Desktop50("8 GB GDDR6", 320),
            _ => null
        };
    }
}

/// <summary>Conversions for NVML values. Missing queries must stay distinct from a successful zero.</summary>
public static class NvidiaFacts
{
    // Both NVML PCI IDs have vendor in the low word and device in the high word.
    public static string? PciId(uint packed)
    {
        uint vendor = packed & 0xffff;
        return vendor is 0 or 0xffff ? null : $"{vendor:X4}:{packed >> 16:X4}";
    }

    public static string? CudaVersion(int version) =>
        version >= 1000 && version % 10 == 0 ? $"{version / 1000}.{version % 1000 / 10}" : null;

    public static int? PerformanceState(int? state) => state is >= 0 and <= 15 ? state : null;

    public static int? MatchAdapter(uint domain, NvidiaPciAddress target, IReadOnlyList<NvidiaPciAddress> candidates)
    {
        if (domain != 0 || target.Bus > 255 || target.Slot > 31 ||
            PciId(target.DeviceId) is null || PciId(target.SubsystemId) is null) return null;
        int? result = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (target != candidates[i]) continue;
            if (result.HasValue) return null;
            result = i;
        }
        return result;
    }

    // CurrentClockFreqs contains a single performance level. Never substitute
    // memclock, memtransferratemax or a guessed multiplier when the key is absent.
    public static int? TransferRate(string? frequencies)
    {
        if (string.IsNullOrWhiteSpace(frequencies)) return null;
        int? rate = null;
        foreach (var token in frequencies.Trim().TrimEnd(';').Split(','))
        {
            int split = token.IndexOf('=');
            if (split < 0 || !token.AsSpan(0, split).Trim().SequenceEqual("memtransferrate")) continue;
            if (rate.HasValue || !int.TryParse(token.AsSpan(split + 1).Trim(), NumberStyles.None,
                CultureInfo.InvariantCulture, out int value) || value <= 0) return null;
            rate = value;
        }
        return rate;
    }

    public static double? TheoreticalGBps(int? rate, int? widthBits) =>
        rate is > 0 && widthBits is > 0 && widthBits % 8 == 0
            ? rate.Value * (double)widthBits.Value / 8000 : null;

    // nvmlClocksEventReason* plus the older hardware flags. Unknown bits may
    // be meaningful on newer drivers and must not look like an inactive mask.
    private static readonly (ulong Bit, string Label)[] Events =
    [
        (0x001, "空闲"), (0x002, "应用时钟"), (0x004, "软件功耗限制"),
        (0x008, "硬件降频"), (0x010, "同步加速"), (0x020, "软件温控"),
        (0x040, "硬件温控"), (0x080, "外部供电制动"), (0x100, "显示时钟"),
        (0x200, "板卡限制"), (0x400, "可靠性策略")
    ];

    public static string? ClockEvents(ulong? mask)
    {
        if (mask is not ulong remaining) return null;
        if (remaining == 0) return "无活动事件";
        var active = new List<string>();
        foreach (var (bit, label) in Events)
        {
            if ((remaining & bit) == 0) continue;
            active.Add(label);
            remaining &= ~bit;
        }
        if (remaining != 0) active.Add($"未知位 0x{remaining:X}");
        return string.Join(" · ", active);
    }
}
