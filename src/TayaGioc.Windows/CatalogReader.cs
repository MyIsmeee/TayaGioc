using System.Globalization;
using System.Xml.Linq;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public static class CatalogReader
{
    public static Dictionary<string, RuleState> Capture(CancellationToken token)
    {
        // Only boolean comparisons leave this reader. Do not return arbitrary
        // registry contents, or use the .DEFAULT hive as a new user's profile.
        HashSet<XElement> absent = [];
        using var tasks = new ScheduledTaskReader();
        bool? Probe(XElement item)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                switch (item.Name.LocalName)
                {
                    case "StickyKeys": return WindowsPreferenceReader.StickyKeys();
                    case "ScheduledTask":
                        return tasks.Enabled((string)item.Attribute("path")!);
                    case "OSVersion":
                        return WindowsCatalog.VersionMatches(item, Environment.OSVersion.Version);
                    case "Arch": return item.Value == "9" && Environment.Is64BitOperatingSystem;
                    case "FileExist":
                        var file = Environment.ExpandEnvironmentVariables((string)item.Attribute("FilePath")!);
                        return Path.Exists(file);
                    case "QueryServiceStart":
                        using (var key = Registry.LocalMachine.OpenSubKey(
                            @"SYSTEM\CurrentControlSet\Services\" + (string)item.Attribute("Name")!, writable: false))
                        {
                            if (item.Attribute("Type") == null) return key != null;
                            return key?.GetValue("Start") is int mode ? mode == (int)item.Attribute("Type")! : null;
                        }
                    case "RegExist":
                        string? view = (string?)item.Attribute("Wow64");
                        bool? result = Compare(item, view == "True" ? RegistryView.Registry32 : RegistryView.Registry64, absent);
                        if (view == "All") result |= Compare(item, RegistryView.Registry32, absent);
                        return result;
                    default: return null;
                }
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { return null; }
        }
        return WindowsCatalog.Evaluate(Probe, token, absent, Environment.OSVersion.Version.Build);
    }

    private static bool? Compare(XElement item, RegistryView view, ISet<XElement> absent)
    {
        var parts = ((string)item.Attribute("Key")!).Split('\\', 2);
        var hive = parts[0] switch
        {
            "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            _ => throw new InvalidDataException()
        };
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(parts[1], writable: false);
        if (item.Attribute("Value") is not { } field) return key != null;
        object? value = key?.GetValue(field.Value, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var type = (string?)item.Attribute("Type");
        string? data = (string?)item.Attribute("Data");
        if (value == null)
        {
            if (data == null) return false;
            absent.Add(item);
            return null;
        }
        if (type == null) return true;
        if (type == "REG_DWORD" && value is int number)
        {
            if (data == null) return true;
            // A failed equality is evidence for the opposite flag only for a
            // confirmed 0/1 pair. Enumerated cases and bitmasks have other ranges.
            if (data is "0" or "1" && number is not (0 or 1) && item.Attribute("Compare") == null &&
                item.Ancestors("test").Any()) return null;
            uint expected = uint.Parse(data, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return (string?)item.Attribute("Compare") switch
            {
                "&" => ((uint)number & expected) == expected,
                null => (uint)number == expected,
                _ => null
            };
        }
        if (type == "REG_SZ" && value is string text && key!.GetValueKind(field.Value) == RegistryValueKind.String)
        {
            if (field.Value == "ThisPCPolicy" && !text.Equals("Hide", StringComparison.OrdinalIgnoreCase) &&
                !text.Equals("Show", StringComparison.OrdinalIgnoreCase)) return null;
            return data == null || text.Equals(data, StringComparison.OrdinalIgnoreCase);
        }
        if (type == "REG_BINARY" && value is byte[] bytes)
            return data == null || Convert.ToHexString(bytes).Equals(data, StringComparison.OrdinalIgnoreCase);
        return null;
    }
}
