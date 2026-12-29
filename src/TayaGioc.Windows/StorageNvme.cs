using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TayaGioc.Core;

namespace TayaGioc.Windows;

/// <summary>Fixed IOCTL_STORAGE_QUERY_PROPERTY requests. No data access or command pass-through.</summary>
internal static class StorageNvme
{
    private const uint QueryProperty = 0x002D1400;

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
        nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint control, [In] byte[] input,
        int inputLength, [Out] byte[] output, int outputLength, out int returned, nint overlapped);

    public static (StorageHealth? Health, string Note) Read(uint number, string model)
    {
        // Zero desired access, FILE_SHARE_READ | FILE_SHARE_WRITE, OPEN_EXISTING.
        using var file = CreateFileW(FormattableString.Invariant($@"\\.\PhysicalDrive{number}"), 0, 3, 0, 3, 0, 0);
        if (file.IsInvalid) return (null, Failure());
        if (!MatchesNvme(file, model)) return (null, "驱动未确认 NVMe 型号，已跳过 SMART。");

        // winioctl.h: adapter-scoped query, standard 512-byte SMART / Health page.
        // Request RetainAsynEvent to leave pending asynchronous events intact.
        var query = new byte[48 + 512];
        void Set(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(offset), value);
        Set(0, 49);  // StorageAdapterProtocolSpecificProperty, PropertyStandardQuery
        Set(8, 3);   // ProtocolTypeNvme
        Set(12, 2);  // NVMeDataTypeLogPage
        Set(16, 2);  // NVME_LOG_PAGE_HEALTH_INFO
        Set(24, 40); // sizeof(STORAGE_PROTOCOL_SPECIFIC_DATA)
        Set(28, 512);
        Set(44, 1);  // STORAGE_PROTOCOL_DATA_SUBVALUE_GET_LOG_PAGE.RetainAsynEvent
        var result = new byte[query.Length];
        if (!DeviceIoControl(file, QueryProperty, query, query.Length, result, result.Length, out int size, 0))
            return (null, Failure());
        var health = (uint)size <= result.Length ? StorageHealth.ParseDescriptor(result.AsSpan(0, size)) : null;
        return (health, health is null ? "驱动返回的 SMART 日志缺失或格式无效。" : "");
    }

    private static bool MatchesNvme(SafeFileHandle file, string model)
    {
        // Confirm the product and bus on this open handle in case of hot-plug.
        // Do not read the serial number string or retain any device descriptor.
        var query = new byte[12]; // StorageDeviceProperty, PropertyStandardQuery
        var descriptor = new byte[4096];
        try
        {
            if (!DeviceIoControl(file, QueryProperty, query, query.Length, descriptor, descriptor.Length,
                out int length, 0) || length < 36 || length > descriptor.Length) return false;
            uint Field(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(offset));
            uint size = Field(4), product = Field(16);
            if (Field(28) != 17 || size > length || product < 36 || product >= size) return false;
            var text = descriptor.AsSpan((int)product, (int)(size - product));
            int end = text.IndexOf((byte)0);
            return end is > 0 and <= 256 &&
                string.Equals(Encoding.ASCII.GetString(text[..end]).Trim(), model, StringComparison.OrdinalIgnoreCase);
        }
        finally { Array.Clear(descriptor); }
    }

    private static string Failure() => Marshal.GetLastPInvokeError() switch
    {
        5 => "当前权限不允许读取 NVMe SMART。",
        1 or 50 or 87 => "驱动不支持此 NVMe SMART 查询。",
        int code => $"NVMe SMART 查询失败（Win32 {code}）。"
    };
}
