using System.Globalization;
using System.Runtime.InteropServices;
using TayaGioc.Core;
using TayaGioc.Probes;

namespace TayaGioc.Windows;

/// <summary>One local, read-only inventory. Call on a worker thread, never per chart tick.</summary>
public static class MachineReader
{
    public static Snapshot Capture()
    {
        var warnings = new List<string>();
        Row[] Query(string label, string table, string fields, string scope = @"root\cimv2")
        {
            try
            {
                var rows = ReadRows(scope, table, fields.Split(','));
                if (rows.Length == 0) warnings.Add($"{label}未返回数据。");
                return rows;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                warnings.Add($"{label}读取失败（0x{ex.HResult:X8}）。");
                return [];
            }
        }

        var cpus = Query("处理器", "Win32_Processor",
            "Name,SocketDesignation,NumberOfCores,NumberOfLogicalProcessors");
        var cpu = cpus.FirstOrDefault() ?? new Row();
        var physical = cpus.Sum(c => c.Number("NumberOfCores") ?? 0);
        var logical = cpus.Sum(c => c.Number("NumberOfLogicalProcessors") ?? 0);
        CoreRow[] cores = [];
        try
        {
            var topology = CpuTopology.Read();
            var threads = topology.Sum(c => c.LogicalProcessors.Length);
            if ((physical > 0 && physical != topology.Length) || (logical > 0 && logical != threads))
                warnings.Add("核心拓扑与系统计数不一致，已隐藏分核映射。");
            else
            {
                physical = topology.Length;
                logical = threads;
                cores = topology.OrderBy(c => c.Group).ThenBy(c => c.WindowsCore)
                    .Select(c => new CoreRow(c.Group, c.WindowsCore, c.LogicalProcessors, c.CacheIndex))
                    .ToArray();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warnings.Add($"核心映射不可用（0x{ex.HResult:X8}）。");
        }
        if (physical == 0 || logical < physical)
            throw new InvalidDataException("未能确认处理器核心数和线程数，请检查 Windows 硬件信息服务。");

        var board = Query("主板", "Win32_BaseBoard", "Manufacturer,Product").FirstOrDefault() ?? new Row();
        var bios = Query("固件", "Win32_BIOS", "SMBIOSBIOSVersion").FirstOrDefault();
        var os = Query("系统", "Win32_OperatingSystem", "Caption,BuildNumber").FirstOrDefault() ?? new Row();
        var gpus = Query("显卡", "Win32_VideoController", "Name").Select(row => row.Text("Name"))
            .Where(IsHardwareDisplay).Distinct(StringComparer.OrdinalIgnoreCase);

        var dimms = new List<DimmRow>();
        foreach (var row in Query("内存", "Win32_PhysicalMemory",
            "BankLabel,DeviceLocator,Manufacturer,PartNumber,Capacity,SMBIOSMemoryType,ConfiguredClockSpeed,ConfiguredVoltage"))
        {
            if (!long.TryParse(row.Text("Capacity"), out var bytes) || bytes <= 0)
            {
                warnings.Add("有内存条未报告容量，已跳过该记录。");
                continue;
            }
            dimms.Add(new DimmRow(row.Text("BankLabel"), row.Text("DeviceLocator"),
                row.Text("Manufacturer"), row.Text("PartNumber"), bytes, row.Number("SMBIOSMemoryType"),
                row.Number("ConfiguredClockSpeed"), row.Number("ConfiguredVoltage")));
        }

        var plans = Query("电源计划", "Win32_PowerPlan", "ElementName,IsActive", @"root\cimv2\power");
        var active = plans.Where(plan => plan.Flag("IsActive") == true).ToArray();
        if (plans.Length > 0 && active.Length != 1) warnings.Add("未能确定唯一的活动电源计划。");

        // Presence of an active instance is not a claim about firmware writes.
        bool? acpi = null;
        if (cpu.Text("Name").Contains("AMD", StringComparison.OrdinalIgnoreCase))
        {
            var rows = Query("AMD ACPI", "AMD_ACPI", "Active", @"root\wmi");
            if (rows.Any(row => row.Flag("Active") == true)) acpi = true;
            else if (rows.Length > 0 && rows.All(row => row.Flag("Active") == false)) acpi = false;
        }

        var snapshot = new Snapshot(DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            cpu.Text("Name"), cpu.Text("SocketDesignation"), physical, logical,
            $"{board.Text("Manufacturer")} {board.Text("Product")}".Trim(),
            bios?.Text("SMBIOSBIOSVersion") ?? "", $"{os.Text("Caption")} {os.Text("BuildNumber")}".Trim(),
            string.Join(" / ", gpus), cores, dimms, plans.Length == 0 ? null : plans.Length,
            active.Length == 1 ? active[0].Text("ElementName") : "", ReadWheaProvider(warnings), acpi, warnings);
        SnapshotCodec.Validate(snapshot);
        return snapshot;
    }

    private static bool IsHardwareDisplay(string name) =>
        name.Length > 0 && !name.Contains("virtual", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("Remote Display", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("虚拟") && !name.Contains("远程显示");

    internal sealed class Row : Dictionary<string, object?>
    {
        public string Text(string key) =>
            Convert.ToString(this.GetValueOrDefault(key), CultureInfo.InvariantCulture)?.Trim() ?? "";
        public int? Number(string key) =>
            int.TryParse(Text(key), out var value) && value > 0 ? value : null;
        public bool? Flag(string key) => this.GetValueOrDefault(key) as bool?;
    }

    internal static Row[] ReadRows(string scope, string table, string[] fields, bool includeReliability = false)
    {
        // Each COM reference is held only for this query. Only explicitly requested
        // scalar fields leave this method, never full WMI objects or their identifiers.
        var owned = new Stack<object>();
        dynamic Own(object value)
        {
            owned.Push(value);
            return value;
        }
        try
        {
            var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator", throwOnError: true)!;
            var locator = Own(Activator.CreateInstance(type)!);
            var service = Own((object)locator.ConnectServer(".", scope));
            var query = $"SELECT {string.Join(",", fields)} FROM {table}";
            // SWbemObjectSet.ItemIndex requires bidirectional access, not ForwardOnly.
            var results = Own((object)service.ExecQuery(query, "WQL", 16));
            var rows = new Row[(int)results.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                var instance = Own((object)results.ItemIndex(i));
                var properties = Own((object)instance.Properties_);
                var row = new Row();
                foreach (var field in fields)
                {
                    var property = Own((object)properties.Item(field, 0));
                    row[field] = property.Value;
                }
                if (includeReliability)
                {
                    try
                    {
                        var associated = Own((object)instance.Associators_(
                            "MSFT_PhysicalDiskToStorageReliabilityCounter", "MSFT_StorageReliabilityCounter"));
                        if ((int)associated.Count == 1)
                        {
                            var counter = Own((object)associated.ItemIndex(0));
                            var counters = Own((object)counter.Properties_);
                            foreach (string name in new[] { "Temperature", "Wear", "PowerOnHours",
                                "TemperatureMax", "ReadErrorsUncorrected", "WriteErrorsUncorrected" })
                            {
                                var value = Own((object)counters.Item(name, 0));
                                row[name] = value.Value;
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // The storage provider may deny counters but still supply inventory.
                    }
                }
                rows[i] = row;
            }
            return rows;
        }
        finally
        {
            while (owned.TryPop(out var item)) Marshal.ReleaseComObject(item);
        }
    }

    private static bool? ReadWheaProvider(List<string> warnings)
    {
        var handle = EvtOpenPublisherMetadata(0, "Microsoft-Windows-WHEA-Logger", null, 0, 0);
        if (handle != 0)
        {
            EvtClose(handle);
            return true;
        }
        int error = Marshal.GetLastWin32Error();
        if (error == 15002) return false; // ERROR_EVT_PUBLISHER_METADATA_NOT_FOUND
        warnings.Add($"WHEA 日志提供程序状态未知（Win32 {error}）。");
        return null;
    }

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint EvtOpenPublisherMetadata(nint session, string publisherId, string? path, int locale, int flags);

    [DllImport("wevtapi.dll", ExactSpelling = true)]
    private static extern bool EvtClose(nint handle);
}
