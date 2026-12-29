using System.Buffers.Binary;
using TayaGioc.Core;

static class StorageTests
{
    public static void Run(Action<bool, string> check)
    {
        // Synthetic STORAGE_PROTOCOL_DATA_DESCRIPTOR with four padding bytes.
        var bytes = new byte[52 + 512];
        void SetField(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        void SetCounter(int offset, UInt128 value) => BinaryPrimitives.WriteUInt128LittleEndian(bytes.AsSpan(52 + offset), value);
        SetField(0, 48); SetField(4, 48); SetField(8, 3); SetField(12, 2); SetField(16, 2);
        SetField(24, 44); SetField(28, 512);
        check(StorageHealth.ParseDescriptor(bytes) == null, "Blank NVMe page");
        var page = bytes.AsSpan(52);
        page.Fill(255);
        check(StorageHealth.ParseDescriptor(bytes) == null, "All-ones NVMe page");
        page.Clear();
        page[0] = 0x8A;
        BinaryPrimitives.WriteUInt16LittleEndian(page[1..], 315);
        page[3] = 98;
        page[4] = 10;
        page[5] = 255;
        SetCounter(32, 1_953_125u);
        SetCounter(48, 3_906_250u);
        SetCounter(112, 99u);
        SetCounter(128, 70_000u);
        SetCounter(144, 4u);
        SetCounter(160, ((UInt128)1 << 90) + 1u);
        SetCounter(176, 31u);
        BinaryPrimitives.WriteUInt16LittleEndian(page[202..], 319);
        BinaryPrimitives.WriteUInt16LittleEndian(page[214..], 320);
        var result = StorageHealth.ParseDescriptor(bytes)!;
        check(result.CompositeC == 42 && result.SensorsC is [null, 46, null, null, null, null, null, 47],
            "NVMe kelvin conversion and sparse temperature slots");
        check(result is { SparePercent: 98, SpareThresholdPercent: 10, PercentageUsed: 255 }, "NVMe percentage units and saturation");
        check(result.ReadTB == 1d && result.WrittenTB == 2d, "NVMe decimal TB per 512000-byte unit");
        check(result.PowerCycles == 99u && result.PowerOnHours == 70000u && result.UnsafeShutdowns == 4u,
            "NVMe power counters do not truncate to UInt16");
        check(result.MediaErrors == ((UInt128)1 << 90) + 1u && result.ErrorLogEntries == 31u, "NVMe 128-bit error counters");
        check(result.Warnings().Contains("温度") && result.Warnings().Contains("只读") && result.Warnings().Contains("0x80"),
            "Simultaneous and unrecognized warning flags");
        SetCounter(32, 0u); SetCounter(48, 0u); SetCounter(160, 0u);
        var zero = StorageHealth.ParseDescriptor(bytes)!;
        check(zero.ReadTB is null && zero.WrittenTB is null && zero.MediaErrors == 0u,
            "Unreported transfer totals are distinct from zero media errors");
        page[0] = 0; page[3] = 101; page[4] = 255;
        SetCounter(160, UInt128.MaxValue);
        check(StorageHealth.ParseDescriptor(bytes) is { SparePercent: null, SpareThresholdPercent: null, MediaErrors: null },
            "Invalid fields missing without discarding other counters");
        check(StorageHealth.ParseDescriptor(bytes.AsSpan(0, bytes.Length - 1)) == null, "Truncated response");
        SetField(16, 1);
        check(StorageHealth.ParseDescriptor(bytes) == null, "Different log page");
        SetField(16, 2); SetField(24, uint.MaxValue);
        check(StorageHealth.ParseDescriptor(bytes) == null, "Hostile descriptor offset");
        SetField(24, 36);
        check(StorageHealth.ParseDescriptor(bytes) == null, "Descriptor overlap");
        SetField(24, 44); SetField(28, 511);
        check(StorageHealth.ParseDescriptor(bytes) == null, "Wrong NVMe page length");
    }
}
