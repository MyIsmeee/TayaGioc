using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TayaGioc.Core;

namespace TayaGioc.Windows;

internal static class ServiceEvidenceReader
{
    private const uint Connect = 0x0001, QueryStatus = 0x0004, QueryConfig = 0x0001;
    private const uint DelayedInfo = 3, TriggerInfo = 8;

    internal static ServiceEvidence[] Capture(SettingsReadSession session)
    {
        var token = session.Token;
        token.ThrowIfCancellationRequested();
        using var manager = OpenSCManagerW(0, 0, Connect);
        var failure = manager.IsInvalid ? ServiceEvidence.QueryError(Marshal.GetLastPInvokeError()) : null;
        var results = new List<ServiceEvidence>(FieldInventory.Services.Count);
        foreach (var service in FieldInventory.Services)
        {
            token.ThrowIfCancellationRequested();
            var delayed = FieldInventory.Delayed.Single(field => field.Rule == service.Rule);
            var startMode = WindowsSupplement.Decode(session.Registry(delayed.Path, service.Name));
            var delayFlag = WindowsSupplement.Decode(session.Registry(delayed.Path, delayed.Name));

            // Query rights can differ. A denied configuration query must not
            // discard an available status or vice versa.
            var state = failure ?? ReadStatus(manager, service.Path, token);
            var (delay, triggers) = failure != null ? (failure, failure) : ReadConfig(manager, service.Path, token);
            results.Add(new(service.Rule, service.Path, startMode, delayFlag, state, triggers, delay));
        }
        token.ThrowIfCancellationRequested();
        return results.ToArray();
    }

    private static DwordEvidence ReadStatus(ServiceHandle manager, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var service = OpenServiceW(manager, name, QueryStatus);
        if (service.IsInvalid) return ServiceEvidence.QueryError(Marshal.GetLastPInvokeError());
        token.ThrowIfCancellationRequested();
        return QueryServiceStatus(service, out var status)
            ? new(status.CurrentState, null) : ServiceEvidence.QueryError(Marshal.GetLastPInvokeError());
    }

    private static (DwordEvidence Delay, DwordEvidence Triggers) ReadConfig(
        ServiceHandle manager, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var service = OpenServiceW(manager, name, QueryConfig);
        if (service.IsInvalid)
        {
            var error = ServiceEvidence.QueryError(Marshal.GetLastPInvokeError());
            return (error, error);
        }
        // SERVICE_DELAYED_AUTO_START_INFO contains a Win32 BOOL. Query it
        // separately from the persisted registry value, which may be absent.
        var flag = new byte[sizeof(int)];
        var delay = QueryServiceConfig2W(service, DelayedInfo, flag, (uint)flag.Length, out _)
            ? new DwordEvidence(BitConverter.ToInt32(flag) == 0 ? 0u : 1u, null)
            : ServiceEvidence.QueryError(Marshal.GetLastPInvokeError());
        token.ThrowIfCancellationRequested();
        // Only request the trigger section, never the executable or account.
        var buffer = new byte[8192];
        var triggers = QueryServiceConfig2W(service, TriggerInfo, buffer, (uint)buffer.Length, out _)
            ? ServiceEvidence.TriggerCount(buffer) : ServiceEvidence.QueryError(Marshal.GetLastPInvokeError());
        return (delay, triggers);
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    // SERVICE_STATUS is seven DWORDs. Only dwCurrentState is consumed.
    [StructLayout(LayoutKind.Explicit, Size = 28)]
    private struct ServiceStatus
    {
        [FieldOffset(4)] public uint CurrentState;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ServiceHandle OpenSCManagerW(nint machine, nint database, uint access);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager, string name, uint access);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryServiceConfig2W(ServiceHandle service, uint level,
        [Out] byte[] buffer, uint size, out uint needed);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool CloseServiceHandle(nint handle);
}
