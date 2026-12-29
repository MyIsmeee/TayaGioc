using System;
using System.Runtime.InteropServices;

namespace TayaGioc.Windows;

public readonly record struct LoadSample(double? CpuPercent, double? MemoryPercent, ulong? AvailableBytes);

/// <summary>Retain one instance per live chart. Missing values indicate gaps, not zero usage.</summary>
public sealed class LoadSampler
{
    private readonly object _gate = new();
    private (ulong Idle, ulong Kernel, ulong User)? _previous;

    public LoadSample Read()
    {
        if (!OperatingSystem.IsWindows())
            return default;

        lock (_gate)
        {
            double? cpu = ReadCpu();
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (!GlobalMemoryStatusEx(ref memory) || memory.TotalPhys == 0 ||
                memory.AvailPhys > memory.TotalPhys)
                return new LoadSample(cpu, null, null);

            double used = 100.0 * (memory.TotalPhys - memory.AvailPhys) / memory.TotalPhys;
            return new LoadSample(cpu, used, memory.AvailPhys);
        }
    }

    private double? ReadCpu()
    {
        // On systems with >64 logical processors GetSystemTimes covers only one group.
        if (GetActiveProcessorGroupCount() != 1 ||
            !GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
        {
            _previous = null;
            return null;
        }

        var previous = _previous;
        _previous = (idle, kernel, user);
        if (previous is not { } last || idle < last.Idle || kernel < last.Kernel || user < last.User)
            return null;

        // Kernel includes idle. Convert before addition to avoid overflowing a ulong.
        double total = (double)(kernel - last.Kernel) + (user - last.User);
        ulong inactive = idle - last.Idle;
        if (total == 0 || inactive > total)
            return null;

        return 100.0 * (total - inactive) / total;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile;
        public ulong TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);
}
