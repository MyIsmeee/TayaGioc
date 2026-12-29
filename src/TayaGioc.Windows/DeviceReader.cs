using System.Net.NetworkInformation;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public sealed record DiskReading(string Model, ulong? Bytes, string? Bus, string? Health,
    int? TemperatureC, int? WearPercent, int? PowerOnHours);

public sealed record AdapterReading(string Description, bool Connected, long? LinkBitsPerSecond,
    double? ReceiveKiBps, double? SendKiBps);

public sealed record NetworkReading(AdapterReading[] Adapters, string Note = "")
{
    private bool Complete => Adapters.Any(a => a.Connected) &&
        Adapters.All(a => !a.Connected || (a.ReceiveKiBps.HasValue && a.SendKiBps.HasValue));
    public double? ReceiveKiBps => Complete ? Adapters.Sum(a => a.ReceiveKiBps) : null;
    public double? SendKiBps => Complete ? Adapters.Sum(a => a.SendKiBps) : null;
}

/// <summary>Slow storage queries are separate from the per-interval network counters.</summary>
public sealed class DeviceReader
{
    private readonly HashSet<Guid> _physical = [];
    private readonly Dictionary<Guid, NetworkCounter> _previous = [];

    public static DiskReading[] ReadDrives()
    {
        var rows = MachineReader.ReadRows(@"root\Microsoft\Windows\Storage", "MSFT_PhysicalDisk",
            ["Model", "Size", "BusType", "HealthStatus"], includeReliability: true);
        static int? NonNegative(MachineReader.Row row, string field, int max) =>
            int.TryParse(row.Text(field), out int value) && value >= 0 && value <= max ? value : null;
        return Array.ConvertAll(rows, row => new DiskReading(row.Text("Model"),
            ulong.TryParse(row.Text("Size"), out var bytes) && bytes > 0 && bytes < ulong.MaxValue ? bytes : null,
            row.Number("BusType") switch
            {
                1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA",
                12 => "SD", 13 => "MMC", 16 => "Storage Spaces", 17 => "NVMe", _ => null
            },
            row.Text("HealthStatus") switch { "0" => "正常", "1" => "警告", "2" => "异常", _ => null },
            row.Number("Temperature") is int t and <= 150 ? t : null,
            NonNegative(row, "Wear", 254), NonNegative(row, "PowerOnHours", 65534)));
    }

    // Private join keys live only in this session. Exports contain no names, IDs or addresses.
    public void DiscoverAdapters()
    {
        var rows = MachineReader.ReadRows(@"root\StandardCimv2", "MSFT_NetAdapter",
            ["InterfaceGuid", "HardwareInterface"]);
        foreach (var row in rows)
            if (row.Flag("HardwareInterface") == true && Guid.TryParse(row.Text("InterfaceGuid"), out var id))
                _physical.Add(id);
    }

    public NetworkReading ReadNetwork()
    {
        var result = new List<AdapterReading>();
        var present = new HashSet<Guid>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!Guid.TryParse(adapter.Id, out var id) || !_physical.Contains(id)) continue;
            bool up = adapter.OperationalStatus == OperationalStatus.Up;
            (double? rx, double? tx) = (null, null);
            if (up)
            {
                try
                {
                    var counts = adapter.GetIPStatistics();
                    var current = new NetworkCounter(counts.BytesReceived, counts.BytesSent, Environment.TickCount64);
                    if (_previous.TryGetValue(id, out var last)) (rx, tx) = current.RateSince(last);
                    _previous[id] = current;
                    present.Add(id);
                }
                catch (NetworkInformationException) { /* Adapter went away during the query. */ }
            }
            result.Add(new(adapter.Description, up, up && adapter.Speed > 0 ? adapter.Speed : null, rx, tx));
        }
        foreach (var id in _previous.Keys.Where(k => !present.Contains(k)).ToArray()) _previous.Remove(id);
        return new(result.ToArray(), result.Count == 0 ? "未发现可识别的物理网卡。" : "");
    }
}
