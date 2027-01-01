using System.Runtime.InteropServices;

namespace TayaGioc.Windows;

// These are system capabilities, independent of startup preferences and plans.
public sealed record PowerCapabilities(bool? SupportsS4, bool? FilePresent, string? Error)
{
    // SYSTEM_POWER_CAPABILITIES on Windows x64. Only the two BOOLEANs
    // in the stable prefix are read. Reserve the complete native buffer.
    [StructLayout(LayoutKind.Explicit, Size = 76)]
    private struct NativeCapabilities
    {
        [FieldOffset(6)] public byte SystemS4;
        [FieldOffset(8)] public byte HiberFilePresent;
    }

    [DllImport("powrprof.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool GetPwrCapabilities(out NativeCapabilities capabilities);

    public static PowerCapabilities Read()
    {
        try
        {
            if (!GetPwrCapabilities(out var data))
                return new(null, null, $"系统电源能力查询失败，Win32 错误 {Marshal.GetLastPInvokeError()}。");
            if (data.SystemS4 > 1 || data.HiberFilePresent > 1)
                return new(null, null, "系统电源能力标志无法识别。");
            return new(data.SystemS4 == 1, data.HiberFilePresent == 1, null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new(null, null, "系统不提供电源能力查询接口。");
        }
    }
}
