using System.Management;
using TayaGioc.Core;

namespace TayaGioc.Windows;

/// <summary>
/// Synchronous inventory read under the CPU reader lease. Use only the two
/// capability tables, their Current-value queries and the cached RMP profile.
/// No address access, command execution, bus enumeration or firmware initialization.
/// </summary>
internal static class DdrFirmwareReader
{
    // IDs other than MEMCLK are firmware-specific. Require the matching name and
    // property kind as well as a unique ID, then verify the returned ID and range.
    private static readonly (int Id, string Label, string Key)[] Fields =
    [
        (131073, "Mem Clock", "MCLK"), (131125, "FCLK Frequency", "FCLK"), (131140, "UCLK DIV1", "UCLK"),
        (131074, "Tcl", "tCL"), (131131, "Trcd", "tRCD"), (131078, "Trp", "tRP"),
        (131077, "Tras", "tRAS"), (131081, "Trc", "tRC"),
        (131086, "TrrdS", "tRRDS"), (131087, "TrrdL", "tRRDL"), (131085, "Tfaw", "tFAW"),
        (131088, "Twr", "tWR"), (131093, "Trtp", "tRTP"),
        (131089, "TwtrS", "tWTRS"), (131090, "TwtrL", "tWTRL"), (131132, "Trfc1", "tRFC"),
        (131083, "Trfc2", "tRFC2"), (131133, "TrfcSb", "tRFCsb"),
        (131095, "TrdrdScL", "tRDRDSCL"), (131094, "TrdrdSc", "tRDRDSC"),
        (131096, "TrdrdSd", "tRDRDSD"), (131097, "TrdrdDd", "tRDRDDD"), (131102, "Trdwr", "tRDWR"),
        (131099, "TwrwrScL", "tWRWRSCL"), (131098, "TwrwrSc", "tWRWRSC"),
        (131100, "TwrwrSd", "tWRWRSD"), (131101, "TwrwrDd", "tWRWRDD"), (131103, "Twrrd", "tWRRD"),
        (131107, "RttWr", "RttWr"), (131108, "RttPark", "RttPark"), (131134, "RttNomWr", "RttNomWr"),
        (131135, "RttNomRd", "RttNomRd"), (131136, "RttParkDqs", "RttParkDqs")
    ];

    public static DdrFirmware Read()
    {
        using var lease = CpuTelemetryLease.TryAcquire();
        if (lease is null) return DdrFirmware.Missing("硬件读取通道正忙，已跳过 AMD 固件查询。");
        using var search = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM AMD_ACPI WHERE Active=TRUE");
        using var rows = search.Get();
        using var items = rows.GetEnumerator();
        if (rows.Count != 1 || !items.MoveNext()) return DdrFirmware.Missing("未找到唯一活动的 AMD_ACPI 提供方。");
        using var instance = (ManagementObject)items.Current;
        var notes = new List<string>();
        var capabilities = new Dictionary<int, (string Label, int Property)>();
        foreach (string table in new[] { "GetObjectID", "GetObjectID2" })
        {
            try
            {
                using var package = ReadPackage(instance, table);
                int count = Number(package, "Length");
                var ids = Numbers(package, "ID");
                var kinds = Numbers(package, "property");
                if (package["IDstring"] is not string[] labels || count is < 1 or > 64 ||
                    ids.Length < count || kinds.Length < count || labels.Length < count)
                    throw new InvalidDataException();
                for (int i = 0; i < count; i++)
                    if (!capabilities.TryAdd(ids[i], (labels[i]?.Trim() ?? "", kinds[i])))
                        capabilities[ids[i]] = ("", -1);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                notes.Add($"{table} 不可用（0x{ex.HResult:X8}）。");
            }
        }

        var timings = new Dictionary<string, int>();
        var codes = new Dictionary<string, int>();
        int? mclk = null, fclk = null, div1 = null;
        foreach (var (id, label, key) in Fields)
        {
            bool discrete = key is "MCLK" or "FCLK" or "UCLK";
            bool rtt = key.StartsWith("Rtt", StringComparison.Ordinal);
            if (!capabilities.TryGetValue(id, out var feature) || feature.Property != (discrete ? 0 : 1) ||
                !string.Equals(feature.Label, "Set " + label, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var package = ReadPackage(instance, discrete ? "Getdvalues" : "GetMinMaxSteppingValues", id);
                int N(string field) => Number(package, field);
                int? reading = discrete
                    ? DdrFirmware.Discrete(id, N("ID"), N("Current"), N("Length"), Numbers(package, "DValuesBuffer"))
                    : DdrFirmware.Linear(id, N("Value"), N("Current"), N("Min"), N("Max"), N("Stepping"), rtt);
                if (!reading.HasValue) continue;
                switch (key)
                {
                    case "MCLK": mclk = reading; break;
                    case "FCLK": fclk = reading; break;
                    case "UCLK": div1 = reading; break;
                    default: (rtt ? codes : timings).Add(key, reading.Value); break;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                notes.Add($"{key} 查询中断（0x{ex.HResult:X8}）。");
                break;
            }
        }
        if (mclk is null) notes.Add("固件未返回有效的 MCLK。");
        if (div1 is null) notes.Add("固件未报告有效的 UCLK DIV1 值。");
        if (timings.Count < 25) notes.Add("缺失的时序未列入固件表或未通过范围校验。");
        var profiles = new List<DdrExpo>();
        try
        {
            using var package = ReadPackage(instance, "GetRmpData");
            if (Number(package, "IsRmpAvailable") == 1 && Number(package, "NumberOfProfiles") is 1 or 2)
            {
                int count = Number(package, "NumberOfProfiles");
                var enabled = Numbers(package, "IsProfileEnable");
                var clocks = Numbers(package, "MemoryClock");
                var cas = Numbers(package, "CASLatency");
                if (package["Data"] is not byte[] block || enabled.Length < 2 || clocks.Length < 2 || cas.Length < 2)
                    throw new InvalidDataException();
                for (int i = 0; i < 2 && profiles.Count < count; i++)
                    if (enabled[i] == 1 && DdrExpo.Read(block, i, clocks[i], cas[i]) is { } profile)
                        profiles.Add(profile);
                if (profiles.Count != count) notes.Add("部分 EXPO 档案未通过 CRC 或档案字段核对。");
            }
            else notes.Add("固件未提供可用的 EXPO 档案。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            notes.Add($"RMP 档案不可用（0x{ex.HResult:X8}）。");
        }
        return new(mclk, fclk, div1, timings, codes, profiles, string.Join(" ", notes));
    }

    // WMI uses unsigned integers. A 0xFFFFFFFF placeholder (including in unused
    // array slots) must not abort subsequent, unrelated queries or become zero.
    private static int Decode(object? raw) => raw switch
    {
        uint n when n <= int.MaxValue => (int)n,
        int n when n >= 0 => n,
        short n when n >= 0 => n,
        ushort n => n,
        byte n => n,
        _ => -1
    };

    private static int Number(ManagementBaseObject package, string field) => Decode(package[field]);

    private static int[] Numbers(ManagementBaseObject package, string field) =>
        package[field] is Array values ? values.Cast<object>().Select(Decode).ToArray() : [];

    private static ManagementBaseObject ReadPackage(ManagementObject instance, string method, int? id = null)
    {
        using var input = id == null ? null : instance.GetMethodParameters(method);
        if (id.HasValue) input!["ID"] = (uint)id.Value;
        using var output = instance.InvokeMethod(method, input, null);
        return output?["pack"] as ManagementBaseObject ?? throw new InvalidDataException();
    }
}
