using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

internal sealed record SensorCore(int Number, double? Clock, double? Effective, double? Watts);

internal sealed record CpuSensors(double? Temperature, double? Ccd, double? Watts, double? Effective,
                                  SensorCore[] Cores, string Note)
{
    public double? BusMHz { get; init; }
    public double? CorePowerW { get; init; }
    public PlatformSnapshot? Platform { get; init; }
    public Dictionary<int, double> CcdTemperatures { get; init; } = [];
    public static CpuSensors Missing(string message) => new(null, null, null, null, [], message);

    // Keep the parent process's monotonic timestamp with its frame, off the wire.
    internal long Observed { get; init; }
    internal CpuSensors At(long now, int intervalMs) =>
        Note.Length == 0 && now - Observed > Math.Max(3500, 2 * intervalMs + 500)
            ? Missing("CPU 采样超时，已隐藏过期数据。") : this;
}

// Only this short-lived child process opens the third-party CPU provider.
// No parameters, control operations, installers or elevation are exposed.
internal static class SensorWorker
{
    public static int Run()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;
        Console.OutputEncoding = new UTF8Encoding(false);
        using var lease = CpuTelemetryLease.TryAcquire();
        if (lease == null)
        {
            Send(CpuSensors.Missing("AMD 采集通道被占用或无权访问，请稍后刷新。"));
            return 0;
        }
        var computer = new Computer { IsCpuEnabled = true };
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (key == null)
            {
                Send(CpuSensors.Missing("未检测到 PawnIO，保留 Windows 负载采样。"));
                return 0;
            }
            computer.Open();
            var processors = computer.Hardware.Where(h => h.HardwareType == HardwareType.Cpu).ToArray();
            if (processors.Length != 1)
            {
                Send(CpuSensors.Missing("没有可单独识别的处理器传感器。"));
                return 0;
            }
            var cpu = processors[0];
            cpu.Update();
            Thread.Sleep(1000); // Prime energy and effective-clock deltas.
            bool queried = false;
            while (Console.ReadLine() is { } command && command is "sample" or "platform")
            {
                cpu.Update();
                var reading = Capture(cpu.Sensors);
                if (command == "platform" && !queried && reading.Note.Length == 0)
                {
                    queried = true;
                    try { reading = reading with { Platform = PlatformReader.Read(cpu.Name) }; }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { }
                }
                Send(reading);
                if (reading.Note.Length != 0) break;
            }
            return 0;
        }
        catch (Exception)
        {
            try { Send(CpuSensors.Missing("CPU 传感器不可用，请检查权限和驱动状态。")); } catch (IOException) { }
            return 1;
        }
        finally { computer.Close(); }
    }

    private static void Send(CpuSensors frame)
    {
        Console.WriteLine(JsonSerializer.Serialize(frame));
        Console.Out.Flush();
    }

    private static CpuSensors Capture(ISensor[] sensors)
    {
        // The provider's core number is not a Windows CoreIndex, APIC ID or BIOS slot.
        // Do not consume VID on an uncalibrated platform.
        Dictionary<(SensorType Type, string Name), float?> values = [];
        foreach (var sensor in sensors)
        {
            if (sensor.SensorType is not (SensorType.Clock or SensorType.Power or SensorType.Temperature)) continue;
            var key = (sensor.SensorType, sensor.Name);
            if (!values.TryAdd(key, sensor.Value)) values[key] = null;
        }
        double? Value(SensorType type, string name, double max, bool allowZero = false)
        {
            var raw = values.GetValueOrDefault((type, name));
            return raw is float v && float.IsFinite(v) && (v > 0 || (allowZero && v == 0)) && v <= max ? v : null;
        }

        var rows = new List<SensorCore>();
        foreach (var (type, name) in values.Keys)
        {
            if (type != SensorType.Clock || !name.StartsWith("Core #", StringComparison.Ordinal) ||
                !int.TryParse(name.AsSpan(6), out int number) || number < 1) continue;
            rows.Add(new SensorCore(number, Value(SensorType.Clock, name, 15000),
                Value(SensorType.Clock, name + " (Effective)", 15000, true),
                Value(SensorType.Power, name + " (SMU)", 1000, true)));
        }
        var temperature = Value(SensorType.Temperature, "Core (Tctl/Tdie)", 150)
            ?? Value(SensorType.Temperature, "Core (Tdie)", 150);
        var package = Value(SensorType.Power, "Package", 2000);
        if (temperature is null && package is null)
            return CpuSensors.Missing("未获得温度或功耗，请核对驱动访问权限。");
        var temperatures = CpuDetails.CcdReadings(values
            .Where(s => s.Key.Type == SensorType.Temperature)
            .Select(s => (s.Key.Name, (double?)s.Value)));
        return new(temperature, temperatures.TryGetValue(1, out var first) ? first : null, package,
            Value(SensorType.Clock, "Cores (Average Effective)", 15000, true),
            rows.OrderBy(c => c.Number).ToArray(), "")
        {
            // In LHM 0.9.6 this is a TSC-based estimate, not an external clock measurement.
            BusMHz = Value(SensorType.Clock, "Bus Speed", 1000),
            CcdTemperatures = temperatures
        };
    }
}

// A request/reply pipe naturally stops polling when the desktop closes.
internal sealed class SensorSession : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reading;
    private readonly TaskCompletionSource<PlatformSnapshot?> _platform = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _platformRequested;
    private readonly Func<int> _intervalMs;
    private readonly int _physicalCores;
    private volatile CpuSensors _current = CpuSensors.Missing("正在初始化 CPU 传感器…");
    public CpuSensors Latest => _current.At(Environment.TickCount64, _intervalMs());

    public SensorSession(Func<int> intervalMs, int physicalCores)
    {
        _intervalMs = intervalMs;
        _physicalCores = physicalCores;
        _reading = Task.Run(() => Loop(_stop.Token));
    }

    public Task<PlatformSnapshot?> QueryPlatformAsync()
    {
        Interlocked.Exchange(ref _platformRequested, 1);
        return _platform.Task;
    }

    private async Task Loop(CancellationToken stop)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "TayaGioc.exe"))
        {
            Arguments = "--cpu-worker", RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory
        };
        using var process = new Process { StartInfo = start };
        bool running = false;
        try
        {
            stop.ThrowIfCancellationRequested();
            running = process.Start();
            while (!stop.IsCancellationRequested)
            {
                bool query = Interlocked.Exchange(ref _platformRequested, 0) != 0;
                long requested = Environment.TickCount64;
                await process.StandardInput.WriteLineAsync(query ? "platform" : "sample");
                var line = await process.StandardOutput.ReadLineAsync(stop).AsTask().WaitAsync(TimeSpan.FromSeconds(12), stop);
                var data = line is null ? null : JsonSerializer.Deserialize<CpuSensors>(line);
                if (data is null) throw new InvalidDataException();
                if (query) _platform.TrySetResult(data.Platform);
                _current = data with
                {
                    // The worker captures regular sensors before the platform transaction.
                    Observed = query ? requested : Environment.TickCount64,
                    Platform = null,
                    CorePowerW = CpuDetails.TotalCoreWatts(_physicalCores, data.Cores.Select(c => (c.Number, c.Watts)))
                };
                if (data.Note.Length != 0) return;
                await Task.Delay(_intervalMs(), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception) { _current = CpuSensors.Missing("CPU 采集进程未响应，可刷新重试。"); }
        finally
        {
            _platform.TrySetResult(null);
            if (running)
            {
                try
                {
                    process.StandardInput.Close();
                    if (!process.WaitForExit(1800)) process.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ = _reading.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
