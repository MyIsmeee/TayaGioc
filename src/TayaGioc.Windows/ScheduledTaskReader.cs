using System.Management;
using System.Runtime.InteropServices;

namespace TayaGioc.Windows;

// Read only Enabled for fixed Windows tasks. No enumeration of user tasks,
// actions, arguments or principals. Created, used and released on one worker.
internal sealed class ScheduledTaskReader : IDisposable
{
    private object? _scheduler;
    private bool _checked;

    private void Connect()
    {
        _checked = true;
        using var search = new ManagementObjectSearcher("SELECT State FROM Win32_Service WHERE Name='Schedule'");
        using var services = search.Get();
        bool running = false;
        foreach (ManagementObject service in services)
        {
            using (service) running = service["State"] as string == "Running";
        }
        if (!running || Type.GetTypeFromProgID("Schedule.Service") is not { } type) return;
        var scheduler = Activator.CreateInstance(type);
        if (scheduler == null) return;
        try
        {
            ((dynamic)scheduler).Connect();
            _scheduler = scheduler;
        }
        catch
        {
            Marshal.ReleaseComObject(scheduler);
            throw;
        }
    }

    internal bool? Enabled(string path)
    {
        if (!_checked) Connect();
        if (_scheduler == null) return null;
        int separator = path.LastIndexOf('\\');
        if (separator < 1) return null;
        object? folder = null, task = null;
        try
        {
            folder = ((dynamic)_scheduler).GetFolder(@"\Microsoft\Windows\" + path[..separator]);
            task = ((dynamic)folder).GetTask(path[(separator + 1)..]);
            return (bool)((dynamic)task).Enabled;
        }
        finally
        {
            if (task != null) Marshal.ReleaseComObject(task);
            if (folder != null) Marshal.ReleaseComObject(folder);
        }
    }

    public void Dispose()
    {
        if (_scheduler != null) Marshal.ReleaseComObject(_scheduler);
        _scheduler = null;
    }
}
