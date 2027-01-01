using System.Diagnostics;
using System.Runtime.InteropServices;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public static class FieldReader
{
    public static FieldSnapshot Capture(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var session = new SettingsReadSession(token);
        return Capture(session, null);
    }

    internal static FieldSnapshot Capture(SettingsReadSession session, PreferenceSnapshot? preferences)
    {
        var token = session.Token;
        var rows = new FieldReading[FieldInventory.Latest.Count];
        for (int index = 0; index < rows.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            rows[index] = Read(FieldInventory.Latest[index], session, preferences);
        }
        token.ThrowIfCancellationRequested();
        if (preferences != null)
            return new(FieldSnapshot.Format, FieldInventory.LatestVersion, preferences.Captured, preferences.Build, preferences.Session, rows);
        using var process = Process.GetCurrentProcess();
        return new(FieldSnapshot.Format, FieldInventory.LatestVersion, DateTimeOffset.Now, Environment.OSVersion.Version.Build,
            process.SessionId, rows);
    }

    private static FieldReading Read(FieldLocator field, SettingsReadSession session, PreferenceSnapshot? preferences)
    {
        FieldReading Failed(FieldIssue reason) => new(field.Id, FieldKind.Unavailable, Issue: reason);
        FieldReading Flag(bool? value) => value == null ? Failed(FieldIssue.QueryFailed) :
            new(field.Id, FieldKind.Flag, value.Value ? "1" : "0");
        try
        {
            switch (field.Source)
            {
                case FieldSource.TaskEnabled: return Flag(session.TaskEnabled(field.Path));
                case FieldSource.SessionFlag: return Flag(session.StickyKeys());
                case FieldSource.ActiveScheme:
                    // Only the independent CLI read queries the GUID directly.
                    // Never retry a failed or unstable POWER-01 enumeration.
                    Guid? scheme = preferences == null ? WindowsPreferenceReader.Active() :
                        preferences.Get(field.Rule).Current?.Scheme;
                    if (scheme is not Guid id) return Failed(FieldIssue.QueryFailed);
                    return id == Guid.Empty ? Failed(FieldIssue.InvalidData) : new(field.Id, FieldKind.Scheme, id.ToString("D"));
                case FieldSource.ServiceStart:
                case FieldSource.Registry32:
                case FieldSource.Registry64:
                    var path = field.Source == FieldSource.ServiceStart
                        ? @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + field.Path : field.Path;
                    var raw = session.Registry(path, field.Name, field.Source == FieldSource.Registry32);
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
