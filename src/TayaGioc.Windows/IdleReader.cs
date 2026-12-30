using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TayaGioc.Core;
using TayaGioc.Probes;

namespace TayaGioc.Windows;

/// <summary>Explicit read-only survey. No timer resolution, affinity or priority changes.</summary>
public static class IdleReader
{
    private static long Now => Stopwatch.GetTimestamp();

    public static IdleSurvey Capture()
    {
        var pairs = Pairs();
        var first = Processes(out int unreadableBefore);
        var samples = new IdleSample[IdleSurvey.Intervals + 1];
        long hz = Stopwatch.Frequency;
        _ = Read(0);
        samples[0] = Read(0);
        long origin = samples[0].Start;
        for (int i = 1; i < samples.Length; i++)
        {
            long elapsed = samples[i - 1].End - origin;
            if (elapsed > 300 * hz) throw new IOException("空闲采样超时。");
            int slot = (int)(elapsed * IdleSurvey.PerSecond / hz) + 1;
            long due = origin + (slot * hz + IdleSurvey.PerSecond - 1) / IdleSurvey.PerSecond;
            while (Now < due)
                Thread.Sleep(Math.Max(1, (int)((due - Now) * 1000 / hz)));
            samples[i] = Read(slot);
        }
        var last = Processes(out int unreadableAfter);
        if (!Pairs().SelectMany(x => x).SequenceEqual(pairs.SelectMany(x => x)))
            throw new IOException("采集期间处理器拓扑改变。");
        var matched = first.Keys.Intersect(last.Keys).Where(k => last[k].Time >= first[k].Time)
            .Select(k => new ProcessActivity(k.Name, k.Id == Environment.ProcessId,
                first[k].Tick, last[k].Tick, first[k].Time, last[k].Time)).ToArray();
        var sources = matched.Where(p => !p.Observer && p.After100ns > p.Before100ns)
            .OrderByDescending(p => p.After100ns - p.Before100ns).Take(12).Concat(matched.Where(p => p.Observer));
        var survey = new IdleSurvey(1, hz, pairs, samples, first.Count + unreadableBefore - matched.Length,
            last.Count + unreadableAfter - matched.Length, sources.ToArray());
        survey.Validate();
        return survey;
    }

    private static int[][] Pairs()
    {
        var cores = CpuTopology.Read();
        if (cores.Length != 6 || cores.Any(c => c.Group != 0 || c.LogicalProcessors.Length != 2) ||
            !cores.SelectMany(c => c.LogicalProcessors).Order().SequenceEqual(Enumerable.Range(0, 12)))
            throw new InvalidDataException("空闲分析需要单组六核十二线程拓扑。");
        return cores.OrderBy(c => c.WindowsCore).Select(c => c.LogicalProcessors).ToArray();
    }

    // Keep process identities in memory only. Query outside the LP sample series.
    private static Dictionary<(int Id, long Created, string Name), (long Tick, long Time)> Processes(out int skipped)
    {
        Dictionary<(int, long, string), (long, long)> result = [];
        skipped = 0;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0) continue;
                try
                {
                    string name = p.ProcessName;
                    long created = p.StartTime.ToUniversalTime().Ticks;
                    long time = p.TotalProcessorTime.Ticks;
                    result[(p.Id, created, name)] = (Now, time);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    skipped++;
                }
            }
        }
        return result;
    }

    private static IdleSample Read(int slot)
    {
        const int SystemProcessorPerformanceInformation = 8;
        var raw = new Performance[12];
        int size = raw.Length * Marshal.SizeOf<Performance>();
        long start = Now;
        int status = NtQuerySystemInformation(SystemProcessorPerformanceInformation, raw, size, out int used);
        long end = Now;
        if (status != 0 || used != size)
            throw new InvalidDataException($"逐 LP 时间不可用，NTSTATUS 0x{status:X8}，{used}/{size} 字节。");
        return new(slot, start, end, Array.ConvertAll(raw, x => new ProcessorTime(x.Idle, x.Kernel, x.User)));
    }

    [StructLayout(LayoutKind.Sequential, Size = 48)]
    private struct Performance { public long Idle, Kernel, User; }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQuerySystemInformation(int kind, [Out] Performance[] data, int capacity, out int used);
}
