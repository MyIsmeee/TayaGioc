namespace TayaGioc.Windows;

/// <summary>
/// Exclusive synchronous access for our AMD probes across Windows sessions.
/// Always dispose on the acquiring thread, without an intervening await.
/// </summary>
public sealed class CpuTelemetryLease : IDisposable
{
    private readonly Stack<Mutex> _held = new();

    private CpuTelemetryLease() { }

    public static CpuTelemetryLease? TryAcquire(int timeoutMs = 2000)
    {
        var lease = new CpuTelemetryLease();
        bool acquired = false;
        try
        {
            // The local lock also detects 0.2.0 workers in the same session.
            acquired = lease.Enter(@"Global\TayaGioc.CpuReader", timeoutMs)
                && lease.Enter(@"Local\TayaGioc.CpuReader", timeoutMs);
            return acquired ? lease : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
        finally
        {
            if (!acquired) lease.Dispose();
        }
    }

    private bool Enter(string name, int timeoutMs)
    {
        var mutex = new Mutex(false, name);
        bool owned = false;
        try
        {
            try { owned = mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { owned = true; }
            if (owned) _held.Push(mutex);
            return owned;
        }
        finally
        {
            if (!owned) mutex.Dispose();
        }
    }

    public void Dispose()
    {
        while (_held.TryPop(out var mutex))
        {
            try { mutex.ReleaseMutex(); }
            finally { mutex.Dispose(); }
        }
    }
}
