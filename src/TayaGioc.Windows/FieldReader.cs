using System.Diagnostics;
using System.Runtime.InteropServices;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public static class FieldReader
{
    public static FieldSnapshot Capture(CancellationToken token)
    {
        using var process = Process.GetCurrentProcess();
        using var tasks = new ScheduledTaskReader();
        // The six- and seven-folder rules share physical fields. Read each
        // view once, retaining the separate associations for offline review.
        Dictionary<(FieldSource, string, string), FieldReading> cache = [];
        var rows = new List<FieldReading>();
        foreach (var field in FieldInventory.All)
        {
            token.ThrowIfCancellationRequested();
            var key = (field.Source, field.Path, field.Name);
            if (!cache.TryGetValue(key, out var result))
                cache.Add(key, result = Read(field, tasks));
            rows.Add(result with { Id = field.Id });
        }
        return new(FieldSnapshot.Format, 1, DateTimeOffset.Now, Environment.OSVersion.Version.Build,
            process.SessionId, rows.ToArray());
    }

    private static FieldReading Read(FieldLocator field, ScheduledTaskReader tasks)
    {
        FieldReading Failed(FieldIssue reason) => new(field.Id, FieldKind.Unavailable, Issue: reason);
        FieldReading Flag(bool? value) => value == null ? Failed(FieldIssue.QueryFailed) :
            new(field.Id, FieldKind.Flag, value.Value ? "1" : "0");
        try
        {
            switch (field.Source)
            {
                case FieldSource.TaskEnabled: return Flag(tasks.Enabled(field.Path));
                case FieldSource.SessionFlag: return Flag(WindowsPreferenceReader.StickyKeys());
                case FieldSource.ActiveScheme:
                    var id = WindowsPreferenceReader.Active();
                    return id == Guid.Empty ? Failed(FieldIssue.InvalidData) : new(field.Id, FieldKind.Scheme, id.ToString("D"));
                case FieldSource.ServiceStart:
                case FieldSource.Registry32:
                case FieldSource.Registry64:
                    var path = field.Source == FieldSource.ServiceStart
                        ? @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + field.Path : field.Path;
                    var raw = RegistryProbe.Read(path, field.Name, field.Source == FieldSource.Registry32);
                    return FieldReading.Registry(field.Id, raw.OpenError, raw.ValueError, raw.Type, raw.Bytes);
                default: return Failed(FieldIssue.UnsupportedType);
            }
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            return Failed(ex switch
            {
                UnauthorizedAccessException or COMException { HResult: unchecked((int)0x80070005) } => FieldIssue.AccessDenied,
                FileNotFoundException or COMException { HResult: unchecked((int)0x80070002) } => FieldIssue.NotFound,
                _ => FieldIssue.QueryFailed
            });
        }
    }
}
