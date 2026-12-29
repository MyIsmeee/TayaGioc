using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using TayaGioc.Core;

namespace TayaGioc.Windows;

/// <summary>One local PDH query per live session. The UI only reads completed samples.</summary>
public sealed class CoreLoadSampler : IDisposable
{
    private sealed record Frame(long Timestamp, double?[] Values);

    private readonly int _count;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private Frame? _latest;
    private readonly Func<int> _intervalMs;
    private Frame? _consumed;
    private int _disposed;

    public CoreLoadSampler(IReadOnlyList<CoreRow> cores, Func<int>? intervalMs = null)
    {
        _count = cores.Count;
        _intervalMs = intervalMs ?? (() => 1000);
        var token = _stop.Token;
        _worker = _count == 0 || !OperatingSystem.IsWindows()
            ? Task.CompletedTask
            : Task.Run(() => SampleAsync(cores, token), token);
    }

    public double?[] Read()
    {
        var frame = Volatile.Read(ref _latest);
        if (ReferenceEquals(Interlocked.Exchange(ref _consumed, frame), frame) || Volatile.Read(ref _disposed) != 0 ||
            frame is null || Environment.TickCount64 - frame.Timestamp > 2 * _intervalMs() + 500)
            return new double?[_count];

        return (double?[])frame.Values.Clone();
    }

    private async Task SampleAsync(IReadOnlyList<CoreRow> cores, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (PdhOpenQueryW(null, 0, out var query) == 0)
                {
                    try
                    {
                        var counters = new nint[_count][];
                        for (int i = 0; i < _count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            CoreRow core = cores[i];
                            counters[i] = Array.ConvertAll(core.LogicalProcessors,
                                index => AddCounter(query, core.Group, index));
                        }

                        // Percent Processor Time is a rate. Prime it before publishing.
                        if (PdhCollectQueryData(query) == 0)
                        {
                            while (true)
                            {
                                await Task.Delay(_intervalMs(), token).ConfigureAwait(false);
                                if (PdhCollectQueryData(query) != 0) break;
                                var values = Array.ConvertAll(counters, CoreAverage);
                                Volatile.Write(ref _latest, new Frame(Environment.TickCount64, values));
                            }
                        }
                    }
                    finally
                    {
                        Volatile.Write(ref _latest, null);
                        PdhCloseQuery(query); // Also releases all associated counter handles.
                    }
                }

                // A temporarily unavailable provider should not cause a tight retry loop.
                await Task.Delay(5000, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Volatile.Write(ref _latest, null);
        }
    }

    private static nint AddCounter(nint query, int group, int index)
    {
        if (group is < 0 or > ushort.MaxValue || index is < 0 or >= 64) return 0;
        string path = string.Create(CultureInfo.InvariantCulture,
            $@"\Processor Information({group},{index})\% Processor Time");
        return PdhAddEnglishCounterW(query, path, 0, out var counter) == 0 ? counter : 0;
    }

    private static double? CoreAverage(nint[] counters)
    {
        const uint PdhFmtDouble = 0x200;
        double sum = 0;
        foreach (nint counter in counters)
        {
            // PDH may add a missing instance successfully. Reject incomplete SMT groups.
            if (counter == 0 || PdhGetFormattedCounterValue(counter, PdhFmtDouble, 0, out var value) != 0 ||
                value.Status > 1 || !double.IsFinite(value.Number))
                return null;

            sum += Math.Clamp(value.Number, 0, 100);
        }

        return counters.Length == 0 ? null : sum / counters.Length;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _ = _worker.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status; // PDH_CSTATUS_VALID_DATA (0) or PDH_CSTATUS_NEW_DATA (1).
        public double Number;
    }

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, nuint userData, out nint query);

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(nint query, string path, nuint userData, out nint counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out CounterValue value);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint query);
}
