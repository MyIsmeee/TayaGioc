using System.Buffers.Binary;

namespace TayaGioc.Core;

/// <summary>Standard NVMe SMART / Health Information log 02h, controller scope.</summary>
public sealed record StorageHealth(
    byte WarningMask, int? CompositeC, int? SparePercent, int? SpareThresholdPercent, byte PercentageUsed,
    UInt128? ReadUnits, UInt128? WrittenUnits, UInt128? PowerCycles, UInt128? PowerOnHours,
    UInt128? UnsafeShutdowns, UInt128? MediaErrors, UInt128? ErrorLogEntries, int?[] SensorsC)
{
    public string Warnings()
    {
        if (WarningMask == 0) return "无关键警告";
        string[] labels = ["备用空间不足", "温度越限", "可靠性下降", "介质只读", "易失缓存备份故障", "持久内存区只读或不可靠"];
        var found = new List<string>();
        for (int bit = 0; bit < labels.Length; bit++)
            if ((WarningMask & (1 << bit)) != 0) found.Add(labels[bit]);
        if ((WarningMask & 0xC0) != 0) found.Add($"其他警告 0x{WarningMask & 0xC0:X2}");
        return string.Join(" · ", found);
    }

    // The controller reports groups of one thousand 512-byte units, rounded up.
    public double? ReadTB => Terabytes(ReadUnits);
    public double? WrittenTB => Terabytes(WrittenUnits);
    private static double? Terabytes(UInt128? value) => value is { } units ? (double)units * 512000 / 1e12 : null;

    private static int? Temperature(ReadOnlySpan<byte> data)
    {
        // Integer kelvin to nearest whole degree Celsius. Zero means unavailable.
        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(data);
        return kelvin is >= 193 and <= 473 ? kelvin - 273 : null;
    }

    private static UInt128? Count(ReadOnlySpan<byte> data)
    {
        var count = BinaryPrimitives.ReadUInt128LittleEndian(data);
        return count == UInt128.MaxValue ? null : count;
    }

    // NVM Express Base Specification 2.0d, Figure 208. Zero data units means
    // unreported. Zero error or power counters, in contrast, are meaningful.
    private static UInt128? DataUnits(ReadOnlySpan<byte> data) =>
        Count(data) is { } value && value != UInt128.Zero ? value : null;

    public static StorageHealth? ParseDescriptor(ReadOnlySpan<byte> data)
    {
        // STORAGE_PROTOCOL_DATA_DESCRIPTOR contains an 8-byte header followed by
        // STORAGE_PROTOCOL_SPECIFIC_DATA. Offset is relative to the latter.
        static uint Field(ReadOnlySpan<byte> d, int position) => BinaryPrimitives.ReadUInt32LittleEndian(d[position..]);
        if (data.Length < 48 || Field(data, 0) != 48 || Field(data, 4) != 48 ||
            Field(data, 8) != 3 || Field(data, 12) != 2 || Field(data, 16) != 2 ||
            Field(data, 20) != 0 || Field(data, 28) != 512) return null;
        uint offset = Field(data, 24);
        if (offset < 40 || (ulong)offset + 8 + 512 > (ulong)data.Length) return null;
        var page = data.Slice(8 + (int)offset, 512);
        if (!page.ContainsAnyExcept((byte)0) || !page.ContainsAnyExcept(byte.MaxValue)) return null;
        var sensors = new int?[8];
        for (int i = 0; i < sensors.Length; i++) sensors[i] = Temperature(page[(200 + 2 * i)..]);
        return new(page[0], Temperature(page[1..]), page[3] <= 100 ? page[3] : null,
            page[4] <= 100 ? page[4] : null, page[5], DataUnits(page[32..]), DataUnits(page[48..]),
            Count(page[112..]), Count(page[128..]), Count(page[144..]), Count(page[160..]), Count(page[176..]), sensors);
    }
}
