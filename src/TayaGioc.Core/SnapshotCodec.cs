using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

public static class SnapshotCodec
{
    private const int MaxLength = 1_048_576;
    private sealed record Export(int SchemaVersion, Snapshot Snapshot);
    private static readonly JsonSerializerOptions ProbeCores = new() { RespectRequiredConstructorParameters = true };
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // Compute the file identity from the same bytes we parse, before BOM detection.
    public static (Snapshot Configuration, string Sha256) Open(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        long size = file.Length;
        if (size > 2 * 1024 * 1024) throw new InvalidDataException("快照文件超过 2 MiB。");
        var bytes = new byte[(int)size];
        file.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false));
        var snapshot = Parse(reader.ReadToEnd());
        token.ThrowIfCancellationRequested();
        return (snapshot, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    public static string Serialize(Snapshot snapshot)
    {
        Validate(snapshot);
        var json = JsonSerializer.Serialize(new Export(1, snapshot), Format);
        if (json.Length > MaxLength) throw new InvalidDataException("快照过大，无法导出。");
        return json;
    }

    public static Snapshot Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxLength || json.Contains('\uFFFD'))
            throw new InvalidDataException("快照为空、过大或文本编码错误。");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = 20, AllowDuplicateProperties = false
            });
            var root = doc.RootElement;
            Snapshot snapshot;
            if (root.TryGetProperty("snapshot", out _))
            {
                var saved = root.Deserialize<Export>(Format);
                if (saved is not { SchemaVersion: 1 })
                    throw new InvalidDataException("不支持此版本的快照。");
                snapshot = saved.Snapshot;
            }
            else snapshot = ReadProbe(root);
            Validate(snapshot);
            return snapshot;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException
            or OverflowException or ArgumentException)
        {
            throw new InvalidDataException("快照格式错误，请检查文件编码、字段类型及版本。", ex);
        }
    }

    public static void Validate(Snapshot snapshot)
    {
        if (snapshot is null || snapshot.Cores is null || snapshot.Dimms is null || snapshot.Warnings is null)
            throw new InvalidDataException("快照缺少必要列表。");
        if (snapshot.Cores.Count > 4096 || snapshot.Dimms.Count > 256 || snapshot.Warnings.Count > 128)
            throw new InvalidDataException("快照记录过多。");
        if (snapshot.PhysicalCores < 0 || snapshot.LogicalCount < 0 || snapshot.PowerPlans < 0 ||
            (snapshot.LogicalCount > 0 && snapshot.LogicalCount < snapshot.PhysicalCores))
            throw new InvalidDataException("硬件计数不合理。");
        if (snapshot.PhysicalCores == 0 && snapshot.Dimms.Count == 0 && string.IsNullOrWhiteSpace(snapshot.CpuName))
            throw new InvalidDataException("没有可识别的处理器或内存信息。");

        CheckText(snapshot.CapturedOn, snapshot.CpuName, snapshot.Socket, snapshot.Board, snapshot.Bios,
            snapshot.Os, snapshot.Gpu, snapshot.ActivePowerPlan);
        foreach (var warning in snapshot.Warnings) CheckText(warning);
        var cores = new HashSet<(int Group, int Index)>();
        var threads = new HashSet<(int Group, int Index)>();
        foreach (var core in snapshot.Cores)
        {
            if (core is null || core.Group is < 0 or > ushort.MaxValue ||
                core.WindowsCore is < 0 or > byte.MaxValue || core.CacheIndex is < 0 or > byte.MaxValue ||
                core.LogicalProcessors is not { Length: > 0 } || !cores.Add((core.Group, core.WindowsCore)))
                throw new InvalidDataException("物理核心索引重复或拓扑记录无效。");
            foreach (var logical in core.LogicalProcessors)
                if (logical is < 0 or >= 64 || !threads.Add((core.Group, logical)))
                    throw new InvalidDataException("处理器组内的逻辑线程重复或超出范围。");
        }
        // A missing topology is allowed. A partial or contradictory one is not.
        if (cores.Count > 0 && (cores.Count != snapshot.PhysicalCores || threads.Count != snapshot.LogicalCount))
            throw new InvalidDataException("核心或逻辑线程数量与拓扑不一致。");
        long capacity = 0;
        foreach (var dimm in snapshot.Dimms)
        {
            if (dimm is null || dimm.CapacityBytes < 0 || dimm.CapacityBytes > long.MaxValue - capacity ||
                dimm.ConfiguredSpeed < 0 || dimm.ConfiguredVoltageMv < 0 || dimm.MemoryType < 0)
                throw new InvalidDataException("内存记录无效。");
            capacity += dimm.CapacityBytes;
            CheckText(dimm.Bank, dimm.Locator, dimm.Manufacturer, dimm.PartNumber);
        }
    }

    private static void CheckText(params string[] values)
    {
        if (values.Any(value => value is null || value.Length > 2048 || value.Contains('\uFFFD') || value.Contains('\0')))
            throw new InvalidDataException("快照中的文本无效。");
    }

    // Import the original read-only probe envelope and standalone PowerShell inventory.
    private static Snapshot ReadProbe(JsonElement root)
    {
        var inv = root.TryGetProperty("inventory", out var inventory) ? inventory : root;
        if (Int(inv, "schemaVersion") != 1) throw new InvalidDataException("不支持此版本的探测数据。");
        var topo = Field(root, "topology");
        var warnings = new List<string>();
        var cpu = Rows(inv, "cpu").FirstOrDefault();
        var board = Rows(inv, "board").FirstOrDefault();
        var os = Rows(inv, "os").FirstOrDefault();
        var amd = Field(inv, "amd");
        var coreData = Field(topo, "cores");
        var cores = coreData.ValueKind == JsonValueKind.Undefined ? [] : coreData.Deserialize<CoreRow[]>(ProbeCores);
        if (cores is null) throw new InvalidDataException("核心数据无效。");
        if (cores.Length == 0) warnings.Add("未提供核心拓扑。");
        var memory = Rows(amd, "dimmInventory");
        if (memory.Length == 0) memory = Rows(inv, "memory");
        var dimms = memory.Select(m => new DimmRow(
            Text(m, "BankLabel"), Text(m, "DeviceLocator"), Text(m, "Manufacturer"), Text(m, "PartNumber"),
            m.TryGetProperty("Capacity", out var bytes) ? bytes.GetInt64() : 0,
            Int(m, "SMBIOSMemoryType"), Int(m, "ConfiguredClockSpeed"), Int(m, "ConfiguredVoltage"))).ToArray();
        if (dimms.Length == 0) warnings.Add("未提供内存条信息。");
        var acpi = Rows(amd, "acpiInstances");
        var power = Rows(inv, "power");
        var whea = Rows(inv, "whea");
        return new Snapshot(Text(root, "capturedOn"), Text(cpu, "Name"), Text(cpu, "SocketDesignation"),
            Count("NumberOfCores", "physicalCores"), Count("NumberOfLogicalProcessors", "logicalCount"),
            $"{Text(board, "Manufacturer")} {Text(board, "Product")}".Trim(),
            Text(Rows(inv, "firmware").FirstOrDefault(), "SMBIOSBIOSVersion"),
            $"{Text(os, "Caption")} {Text(os, "BuildNumber")}".Trim(), "", cores, dimms,
            power.Length == 0 ? null : power.Length, "",
            whea.Length == 0 ? null : whea.Any(w => w.GetString() == "Microsoft-Windows-WHEA-Logger"),
            acpi.Length == 0 ? null : acpi.Any(a => Field(a, "Active").GetBoolean()), warnings);

        int Count(string name, string topologyName)
        {
            var expected = Int(cpu, name);
            var reported = Int(topo, topologyName);
            if (expected.HasValue && reported.HasValue && expected != reported)
                throw new InvalidDataException("处理器清单与核心拓扑计数不一致。");
            return expected ?? reported ?? 0;
        }
    }

    private static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) && item.TryGetProperty(name, out var field)
            ? field : default;

    private static string Text(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: not JsonValueKind.Undefined } field ? field.GetString()?.Trim() ?? "" : "";

    private static int? Int(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } field ? field.GetInt32() : null;

    private static JsonElement[] Rows(JsonElement item, string name)
    {
        var section = Field(item, name);
        return Text(section, "status") == "observed" ? Field(section, "data").EnumerateArray().ToArray() : [];
    }
}
