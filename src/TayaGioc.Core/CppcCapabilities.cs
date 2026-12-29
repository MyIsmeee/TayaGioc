namespace TayaGioc.Core;

/// <summary>CPPC performance levels are unitless capabilities, not measured frequencies.</summary>
public sealed record CppcCapabilities(int Highest, int Nominal, int LowestNonlinear, int Lowest)
{
    // The reader checks CPUID Fn8000_0008.EBX[27] before collecting CAP1.
    // Require one complete, unambiguous set before comparing cores.
    public static Dictionary<int, CppcCapabilities> Map(CpuDetails details, string cpuName,
        IReadOnlyDictionary<uint, ulong> byApic)
    {
        if (string.IsNullOrWhiteSpace(cpuName) || details.Signature?.Matches9600X(cpuName) != true ||
            details.Map is not { Length: 6 } || byApic.Count != 12 || details.Map[0]?.Die is not uint die) return [];

        HashSet<int> logical = [], amdCores = [];
        HashSet<uint> apics = [];
        Dictionary<int, CppcCapabilities> result = [];
        foreach (var core in details.Map)
        {
            if (core is null || core.Group != 0 || core.Die != die || core.WindowsCore is < 0 or > byte.MaxValue ||
                core.AmdCore is not int id || id is < 0 or > byte.MaxValue || !amdCores.Add(id)) return [];
            if (core.Logical is not { Length: 2 } || core.Apic is not [var first, var second] ||
                !apics.Add(first) || !apics.Add(second)) return [];
            foreach (int thread in core.Logical)
                if (thread is < 0 or >= 64 || !logical.Add(thread)) return [];
            if (!byApic.TryGetValue(first, out ulong raw) || !byApic.TryGetValue(second, out ulong other) ||
                Decode(raw) is not { } caps || Decode(other) != caps || !result.TryAdd(core.WindowsCore, caps))
                return [];
        }
        return result;
    }

    // AMD64 APM vol. 2 §17.6, CPPC_CAPABILITY_1 (MSR C001_02B0).
    // The four levels occupy only the low word. On some SMT siblings the
    // upper 32 bits repeat the low 32 bits. Reject any other nonzero pattern.
    private static CppcCapabilities? Decode(ulong raw)
    {
        if ((raw >> 32) != 0 && (raw >> 32) != (raw & uint.MaxValue)) return null;
        int highest = (int)(raw >> 24 & 255);
        int nominal = (int)(raw >> 16 & 255);
        int nonlinear = (int)(raw >> 8 & 255);
        int lowest = (int)(raw & 255);
        return highest >= nominal && nominal > nonlinear && nonlinear >= lowest && lowest > 0
            ? new(highest, nominal, nonlinear, lowest) : null;
    }
}
