namespace TayaGioc.Core;

/// <summary>Relative performance ceiling for one logical processor at query time.</summary>
public sealed record CppcThreadLimit(uint Apic, int? Maximum, string? Reason);

public static class CppcLimits
{
    public static Dictionary<int, CppcThreadLimit[]> Map(CpuDetails details, string cpuName,
        IReadOnlyDictionary<uint, ulong> cap1ByApic, IReadOnlyDictionary<uint, ulong?> cap2ByApic)
    {
        var capabilities = CppcCapabilities.Map(details, cpuName, cap1ByApic);
        if (capabilities.Count != 6 || details.Signature?.Stepping != 0 ||
            details.Map[0].Die != 0 || cap2ByApic.Count != 12) return [];

        // CAP1 established one die and twelve unique APIC IDs. A missing key
        // invalidates the association. A failed read affects only its thread.
        Dictionary<int, CppcThreadLimit[]> result = [];
        foreach (var core in details.Map)
        {
            uint first = core.Apic[0], second = core.Apic[1];
            if (!cap2ByApic.TryGetValue(first, out var a) || !cap2ByApic.TryGetValue(second, out var b)) return [];
            var caps = capabilities[core.WindowsCore];
            result.Add(core.WindowsCore, [Decode(first, a, caps), Decode(second, b, caps)]);
        }
        return result;
    }

    // AMD PPR 57896, p. 233, MSR C001_02B2[7:0]. Accept only a zero
    // upper dword or an exact mirror, with no other low-dword bits set.
    private static CppcThreadLimit Decode(uint apic, ulong? reading, CppcCapabilities caps)
    {
        if (reading is not ulong raw) return new(apic, null, "CAP2 读取失败");
        ulong low = raw & uint.MaxValue, high = raw >> 32;
        if (low > byte.MaxValue || (high != 0 && high != low)) return new(apic, null, "CAP2 高位异常");
        int level = (int)low;
        if (level == 0) return new(apic, null, "CAP2 等级为零");
        if (level < caps.Lowest || level > caps.Highest) return new(apic, null, "超出 CAP1 等级范围");
        return new(apic, level, null);
    }
}
