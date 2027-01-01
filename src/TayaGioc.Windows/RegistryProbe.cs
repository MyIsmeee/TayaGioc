using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TayaGioc.Core;

namespace TayaGioc.Windows;

// Preserve the two statuses. A missing value in an existing key, a missing
// key, denied access and an unsupported value type are distinct observations.
internal sealed record RegistryProbe(int OpenError, int ValueError, uint Type, byte[] Bytes)
{
    public static RegistryProbe Read(string path, string? name, bool view32 = false)
    {
        var parts = path.Split('\\', 2);
        var hive = parts[0] switch
        {
            "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            _ => throw new InvalidDataException("未识别的注册表根键。")
        };
        const int queryValue = 1;
        int access = queryValue | (int)(view32 ? RegistryView.Registry32 : RegistryView.Registry64);
        int open = RegOpenKeyExW((nint)(int)hive, parts[1], 0, access, out var key);
        using (key)
        {
            if (open != 0 || name == null) return new(open, 0, 0, []);
            var buffer = new byte[FieldSnapshot.MaxFieldBytes];
            uint size = (uint)buffer.Length;
            int error = RegQueryValueExW(key, name, 0, out uint type, buffer, ref size);
            // ERROR_MORE_DATA leaves the buffer undefined. Never return a
            // prefix or allocate according to an untrusted registry size.
            if (error != 0 || size > buffer.Length) return new(0, error == 0 ? 234 : error, type, []);
            return new(0, 0, type, buffer[..(int)size]);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(nint hive, string subKey, int options, int access, out SafeRegistryHandle key);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(SafeRegistryHandle key, string value, nint reserved,
        out uint type, [Out] byte[] buffer, ref uint size);
}
