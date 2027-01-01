using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public static class WindowsPreferenceReader
{
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static PreferenceSnapshot Capture(CancellationToken token)
    {
        using var process = Process.GetCurrentProcess();
        int session = process.SessionId;
        var context = session == 0 || !Environment.UserInteractive ? PreferenceContext.Background :
            GetSystemMetrics(0x1000) != 0 ? PreferenceContext.Remote : PreferenceContext.Desktop;
        var readings = new List<PreferenceReading>();
        PowerChoice[] schemes = [];
        foreach (var rule in WindowsPreferences.Rules)
        {
            token.ThrowIfCancellationRequested();
            var stored = rule.Fields.Select(field => Profile(rule, field)).ToArray();
            try
            {
                PreferenceValue current = rule.Id switch
                {
                    "SHELL-01" => Shell(0x00000002, 0, 1),
                    "SHELL-02" => Shell(0x00000001, 0, 0),
                    "SHELL-03" => Shell(0x00002000, 0, 11),
                    "SHELL-04" => Shell(0x00800000, 7, 3),
                    "SHELL-05" => Shell(0x01000000, 7, 4),
                    "INPUT-01" => Mouse(),
                    "INPUT-02" => Scalar(0x0070),
                    "INPUT-03" => Scalar(0x0016),
                    "INPUT-04" => Scalar(0x000A),
                    "UI-01" => Scalar(0x1042),
                    "UI-02" => Scalar(0x0026),
                    "POWER-01" => Power(token, out schemes),
                    _ => throw new InvalidDataException("缺少读取接口。")
                };
                if (!rule.Accepts(current, schemes)) throw new InvalidDataException("接口响应超出已核对范围。");
                readings.Add(new(rule.Id, current, null, stored));
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                readings.Add(new(rule.Id, null, ex is InvalidDataException ? ex.Message : "当前会话无法访问此接口。", stored));
            }
        }
        token.ThrowIfCancellationRequested();
        return new(DateTimeOffset.Now, Environment.OSVersion.Version.Build, session, context,
            Accessibility(0x0036, 7), Accessibility(0x0032, 6), schemes, readings.ToArray());
    }

    // SHELLSTATEW has two bit fields separated by six DWORDs. The SSF mask is
    // not the bit offset. The API returns void, so check both initial states.
    private static PreferenceValue Shell(uint mask, int word, int bit)
    {
        uint flag = 1u << bit;
        uint[] off = new uint[8], on = new uint[8];
        on[word] = flag;
        SHGetSetSettings(off, mask, false);
        SHGetSetSettings(on, mask, false);
        if (((off[word] ^ on[word]) & flag) != 0)
            throw new InvalidDataException("Shell 未返回一致标志，可能不支持此掩码。");
        return new((off[word] & flag) != 0 ? 1 : 0);
    }

    private static PreferenceValue Scalar(uint action)
    {
        int[] data = [int.MinValue];
        if (!SystemParametersInfoW(action, 0, data, 0)) throw SpiError();
        return new(data[0]);
    }

    private static PreferenceValue Mouse()
    {
        int[] data = [int.MinValue, int.MinValue, int.MinValue];
        if (!SystemParametersInfoW(0x0003, 0, data, 0)) throw SpiError();
        return new(data[2], data[0], data[1]);
    }

    private static InvalidDataException SpiError() =>
        new($"会话参数读取失败，Win32 错误 {Marshal.GetLastPInvokeError()}。");

    // SPI_GETSTICKYKEYS returns two DWORDs. Only SKF_STICKYKEYSON (bit 0)
    // describes the feature state, independently of the shortcut flag.
    internal static bool? StickyKeys() => Accessibility(0x003A, 2);

    private static bool? Accessibility(uint action, int words)
    {
        int[] data = new int[words];
        data[0] = words * sizeof(int);
        return SystemParametersInfoW(action, (uint)data[0], data, 0) ? (data[1] & 1) != 0 : null;
    }

    private static StoredField Profile(PreferenceRule rule, string field)
    {
        string path = rule.Group == PreferenceGroup.Explorer ? Advanced : rule.Id switch
        {
            "INPUT-01" or "INPUT-02" => @"Control Panel\Mouse",
            "INPUT-03" or "INPUT-04" => @"Control Panel\Keyboard",
            "UI-02" => @"Control Panel\Desktop",
            _ => throw new InvalidOperationException()
        };
        StoredField unavailable = new(field, StoredState.Unavailable, null);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path, writable: false);
            if (key == null) return unavailable;
            byte[] bytes = new byte[64];
            uint size = (uint)bytes.Length;
            int status = RegQueryValueExW(key.Handle, field, 0, out uint type, bytes, ref size);
            if (status == 2) return new(field, StoredState.Absent, null);
            if (status != 0 || size > bytes.Length) return unavailable;
            if (rule.Group == PreferenceGroup.Explorer)
                return type == 4 && size == 4 ? new(field, StoredState.Dword,
                    BitConverter.ToUInt32(bytes).ToString(CultureInfo.InvariantCulture)) : unavailable;
            if (type != 1 || size < 2 || size % 2 != 0 || BitConverter.ToUInt16(bytes, (int)size - 2) != 0)
                return unavailable;
            string text = Encoding.Unicode.GetString(bytes, 0, (int)size - 2);
            if (text.Length == 0) return new(field, StoredState.Empty, "");
            return text.Length <= 10 && text.All(char.IsAsciiDigit) &&
                uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                ? new(field, StoredState.Text, text) : unavailable;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return unavailable; }
    }

    private static Guid Active()
    {
        uint error = PowerGetActiveScheme(0, out var buffer);
        if (error != 0 || buffer == 0) throw new InvalidDataException($"活动电源计划读取失败（{error}）。");
        try { return Marshal.PtrToStructure<Guid>(buffer); }
        finally { LocalFree(buffer); }
    }

    private static PreferenceValue Power(CancellationToken token, out PowerChoice[] choices)
    {
        choices = [];
        Guid active = Active();
        List<PowerChoice> all = [];
        for (uint i = 0; i <= 128; i++)
        {
            token.ThrowIfCancellationRequested();
            uint length = 16;
            uint error = PowerEnumerate(0, 0, 0, 16, i, out Guid id, ref length);
            if (error == 259)
            {
                if (!all.Any(p => p.Id == active) || Active() != active)
                    throw new InvalidDataException("活动计划已变化或未在列表中找到，请重读。");
                choices = all.ToArray();
                return PreferenceValue.Power(active);
            }
            if (error != 0 || length != 16 || id == Guid.Empty || all.Any(p => p.Id == id))
                throw new InvalidDataException($"电源计划枚举不完整（{error}）。");
            byte[] bytes = new byte[1024];
            length = (uint)bytes.Length;
            string name = PowerReadFriendlyName(0, in id, 0, 0, bytes, ref length) == 0 &&
                length <= bytes.Length && length % 2 == 0
                ? Encoding.Unicode.GetString(bytes, 0, (int)length).TrimEnd('\0').Trim() : "";
            if (name.Length is 0 or > 256 || name.Any(c => char.IsControl(c) || c == '\uFFFD' ||
                char.GetUnicodeCategory(c) == UnicodeCategory.Format)) name = id.ToString("D");
            all.Add(new(id, name));
        }
        throw new InvalidDataException("电源计划超过 128 项。");
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHGetSetSettings([In, Out] uint[] state, uint flags, [MarshalAs(UnmanagedType.Bool)] bool set);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, [In, Out] int[] data, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(SafeRegistryHandle key, string value, nint reserved,
        out uint type, [Out] byte[] buffer, ref uint size);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint root, out nint scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(nint root, nint scheme, nint subgroup, uint accessor,
        uint index, out Guid buffer, ref uint length);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(nint root, in Guid scheme, nint subgroup, nint setting,
        [Out] byte[] value, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
