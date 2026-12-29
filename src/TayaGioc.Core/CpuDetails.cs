using System.Buffers.Binary;
using System.Globalization;

namespace TayaGioc.Core;

public sealed record CpuSignature(string Vendor, int Family, int Model, int Stepping)
{
    public static CpuSignature Decode(string vendor, int eax)
    {
        int family = (eax >> 8) & 15;
        int model = (eax >> 4) & 15;
        if (family is 6 or 15) model |= (eax >> 12) & 0xf0;
        if (family == 15) family += (eax >> 20) & 255;
        return new(vendor, family, model, eax & 15);
    }

    // Product data must never be inferred from the CPUID family alone.
    public bool Matches9600X(string name) => Vendor == "AuthenticAMD" && Family == 0x1a && Model == 0x44 &&
        name.Trim() is "AMD Ryzen 5 9600X" or "AMD Ryzen 5 9600X 6-Core Processor";
}

public sealed record CpuCache(int Level, int Type, uint Bytes, int LineBytes);
public sealed record CpuThreadId(int Group, int Logical, uint Apic, int? AmdCore, uint? Die);
public sealed record CpuCoreMap(int Group, int WindowsCore, int[] Logical, uint[] Apic, int? AmdCore, uint? Die);

public sealed record CpuDetails(CpuSignature? Signature, string[] Extensions, CpuCache[] Caches, CpuCoreMap[] Map)
{
    // LHM 0.9.6 Amd17Cpu numbers cores in ascending CPUID 8000001E.EBX[7:0]
    // order, compressing gaps. A derived association only, gated to the known SKU.
    public Dictionary<int, int> SensorOrder(string cpuName, IEnumerable<int> sensors)
    {
        if (Signature?.Matches9600X(cpuName) != true || Map.Length != 6 ||
            Map.Any(c => c.Group != 0 || c.AmdCore is null) || Map.DistinctBy(c => c.AmdCore).Count() != 6 ||
            Map.DistinctBy(c => c.WindowsCore).Count() != 6 ||
            !sensors.Order().SequenceEqual(Enumerable.Range(1, 6))) return [];
        return Map.OrderBy(c => c.AmdCore).Select((c, i) => (c.WindowsCore, Number: i + 1))
            .ToDictionary(t => t.WindowsCore, t => t.Number);
    }

    public static double? TotalCoreWatts(int expected, IEnumerable<(int Number, double? Watts)> readings)
    {
        if (expected <= 0) return null;
        HashSet<int> numbers = [];
        double sum = 0;
        foreach (var (number, watts) in readings)
        {
            if (number < 1 || number > expected || !numbers.Add(number) || watts is not (>= 0 and <= 1000))
                return null;
            sum += watts.Value;
        }
        return numbers.Count == expected ? sum : null;
    }

    public static Dictionary<int, double> CcdReadings(IEnumerable<(string Name, double? Value)> readings)
    {
        Dictionary<int, double> result = [];
        HashSet<int> seen = [];
        const string suffix = " (Tdie)";
        foreach (var (name, value) in readings)
        {
            // Match only individual dies. LHM also returns aggregate CCDs Max/Average.
            if (name.Length <= 3 + suffix.Length || !name.StartsWith("CCD", StringComparison.Ordinal) ||
                !name.EndsWith(suffix, StringComparison.Ordinal) ||
                !int.TryParse(name.AsSpan(3, name.Length - 3 - suffix.Length), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int id) || id is < 1 or > 256) continue;
            if (!seen.Add(id)) result.Remove(id);
            else if (value is > 0 and <= 150) result[id] = value.Value;
        }
        return result;
    }

    // x64 SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX (RelationCache = 2).
    // The trailing GROUP_AFFINITY array has variable length. Count each cache once.
    public static CpuCache[] ParseCaches(ReadOnlySpan<byte> data)
    {
        List<CpuCache> result = [];
        while (!data.IsEmpty)
        {
            if (data.Length < 56 || BinaryPrimitives.ReadInt32LittleEndian(data) != 2) return [];
            int size = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
            int groups = BinaryPrimitives.ReadUInt16LittleEndian(data[38..]);
            if (size < 40 + 16 * Math.Max(1, groups) || size > data.Length) return [];
            int level = data[8];
            int line = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
            uint bytes = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
            int type = BinaryPrimitives.ReadInt32LittleEndian(data[16..]);
            if (level is >= 1 and <= 3 && type is >= 0 and <= 2 && bytes > 0)
                result.Add(new(level, type, bytes, line));
            data = data[size..];
        }
        return result.ToArray();
    }

    public static CpuCoreMap[] MapThreads(IReadOnlyList<CoreRow> cores, IEnumerable<CpuThreadId> observations)
    {
        Dictionary<(int, int), CpuThreadId> threads = [];
        HashSet<uint> apics = [];
        foreach (var thread in observations)
            if (!apics.Add(thread.Apic) || !threads.TryAdd((thread.Group, thread.Logical), thread)) return [];
        List<CpuCoreMap> mapped = [];
        foreach (var core in cores)
        {
            List<CpuThreadId> siblings = [];
            foreach (int logical in core.LogicalProcessors)
            {
                if (!threads.Remove((core.Group, logical), out var thread)) return [];
                siblings.Add(thread);
            }
            if (siblings.Count == 0 || siblings.Any(t => t.AmdCore != siblings[0].AmdCore || t.Die != siblings[0].Die))
                return [];
            mapped.Add(new(core.Group, core.WindowsCore, [.. core.LogicalProcessors],
                siblings.Select(t => t.Apic).ToArray(), siblings[0].AmdCore, siblings[0].Die));
        }
        return threads.Count == 0 ? mapped.ToArray() : [];
    }
}
