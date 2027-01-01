using System.Buffers.Binary;
using System.Xml.Linq;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public static class CatalogReader
{
    public static Dictionary<string, RuleState> Capture(CancellationToken token, CatalogObservations? evidence = null)
    {
        // Read each value once per capture. In particular, all choices of an
        // enumeration must be evaluated against the same observation.
        Dictionary<(string Path, string? Name, bool View32), RegistryProbe> fields = [];
        HashSet<XElement> absent = [];
        using var tasks = new ScheduledTaskReader();

        void Missing(XElement item, string reason)
        {
            if (evidence == null) return;
            var parent = item.Ancestors().First(e => e.Name == "Current" || e.Name == "System" || e.Name == "when");
            string id = (string)parent.Parent!.Attribute("id")!;
            evidence.RecordMissing(WindowsCatalog.Key(id, parent.Name.LocalName), reason);
        }

        RegistryProbe Field(string path, string? name, bool view32 = false)
        {
            var key = (path, name, view32);
            if (!fields.TryGetValue(key, out var result))
                fields.Add(key, result = RegistryProbe.Read(path, name, view32));
            return result;
        }

        bool? Compare(XElement item, bool view32)
        {
            string? name = (string?)item.Attribute("Value");
            var field = Field((string)item.Attribute("Key")!, name, view32);
            if (field.OpenError == 2 || field.OpenError == 0 && field.ValueError == 2)
            {
                if (item.Attribute("Type") == null || item.Ancestors("when").Any() && item.Attribute("Data") == null)
                    return false;
                Missing(item, field.OpenError == 2 ? "键不存在" : "值不存在");
                absent.Add(item);
                return null;
            }
            if (field.OpenError != 0 || field.ValueError != 0)
            {
                int error = field.OpenError != 0 ? field.OpenError : field.ValueError;
                Missing(item, error switch { 5 => "没有读取权限", 234 => "超过读取上限", _ => $"读取错误 {error}" });
                return null;
            }
            var match = CatalogEvidence.Matches(item, field.Type, field.Bytes);
            if (match == null) Missing(item, "类型、长度或取值未识别");
            return match;
        }

        bool? Probe(XElement item)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                switch (item.Name.LocalName)
                {
                    case "StickyKeys": return WindowsPreferenceReader.StickyKeys();
                    case "ScheduledTask":
                        string path = (string)item.Attribute("path")!;
                        var enabled = tasks.Enabled(path);
                        if (evidence != null) evidence.Tasks[path] = enabled switch
                        {
                            true => "已启用", false => "已停用", _ => "无法连接任务服务"
                        };
                        return enabled;
                    case "OSVersion":
                        return WindowsCatalog.VersionMatches(item, Environment.OSVersion.Version);
                    case "Arch": return item.Value == "9" && Environment.Is64BitOperatingSystem;
                    case "FileExist":
                        var file = Environment.ExpandEnvironmentVariables((string)item.Attribute("FilePath")!);
                        try { return (File.GetAttributes(file) & FileAttributes.Directory) == 0; }
                        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
                    case "QueryServiceStart":
                        var service = Field(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" +
                            (string)item.Attribute("Name")!, "Start");
                        if (item.Attribute("Type") == null)
                            return service.OpenError switch { 0 => true, 2 => false, _ => null };
                        if (service.OpenError != 0 || service.ValueError != 0 ||
                            service.Type != 4 || service.Bytes.Length != 4) return null;
                        uint start = BinaryPrimitives.ReadUInt32LittleEndian(service.Bytes);
                        return start <= 4 ? start == (uint)item.Attribute("Type")! : null;
                    case "RegExist":
                        string? view = (string?)item.Attribute("Wow64");
                        bool? result = Compare(item, view == "True");
                        if (view == "All" && result != true) result |= Compare(item, true);
                        return result;
                    default: return null;
                }
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                string reason = ex switch
                {
                    FileNotFoundException or DirectoryNotFoundException => "未找到",
                    UnauthorizedAccessException => "无读取权限",
                    _ => $"读取失败 0x{ex.HResult:X8}"
                };
                if (evidence != null && item.Name == "ScheduledTask")
                    evidence.Tasks[(string)item.Attribute("path")!] = reason;
                else Missing(item, reason);
                return null;
            }
        }
        return WindowsCatalog.Evaluate(Probe, token, absent, Environment.OSVersion.Version.Build);
    }
}
