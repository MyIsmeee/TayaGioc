using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace TayaGioc.Desktop;

internal sealed record SensorCore(int Number, double? Clock, double? Effective, double? Watts);

internal sealed record CpuSensors(double? Temperature, double? Ccd, double? Watts, double? Effective,
                                  SensorCore[] Cores, string Note)
{
    public static CpuSensors Missing(string message) => new(null, null, null, null, [], message);
}

// Only this short-lived child process opens the third-party CPU provider.
// No parameters, control operations, installers or elevation are exposed.
internal static class SensorWorker
{
    public static int Run()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;
        Console.OutputEncoding = new UTF8Encoding(false);
        using var single = new Mutex(false, @"Local\TayaGioc.CpuReader");
        bool acquired;
        try { acquired = single.WaitOne(2000); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            Send(CpuSensors.Missing("另一窗口正在读取 CPU 传感器。"));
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
            while (Console.ReadLine() == "sample")
            {
                cpu.Update();
                var reading = Capture(cpu.Sensors);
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
        finally
        {
            try { computer.Close(); }
            finally { single.ReleaseMutex(); }
        }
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
        double? Value(SensorType type, string name, double max, bool allowZero = false)
        {
            var raw = sensors.FirstOrDefault(s => s.SensorType == type && s.Name == name)?.Value;
            return raw is float v && float.IsFinite(v) && (v > 0 || (allowZero && v == 0)) && v <= max ? v : null;
        }

        var rows = new List<SensorCore>();
        foreach (var sensor in sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core #", StringComparison.Ordinal)))
        {
            if (!int.TryParse(sensor.Name.AsSpan(6), out int number) || number < 0) continue;
            rows.Add(new SensorCore(number, Value(SensorType.Clock, sensor.Name, 15000),
                Value(SensorType.Clock, sensor.Name + " (Effective)", 15000, true),
                Value(SensorType.Power, sensor.Name + " (SMU)", 1000, true)));
        }
        var temperature = Value(SensorType.Temperature, "Core (Tctl/Tdie)", 150)
            ?? Value(SensorType.Temperature, "Core (Tdie)", 150);
        var package = Value(SensorType.Power, "Package", 2000);
        if (temperature is null && package is null)
            return CpuSensors.Missing("未获得温度或功耗，请核对驱动访问权限。");
        return new(temperature, Value(SensorType.Temperature, "CCD1 (Tdie)", 150), package,
            Value(SensorType.Clock, "Cores (Average Effective)", 15000, true),
            rows.OrderBy(c => c.Number).ToArray(), "");
    }
}

// A request/reply pipe naturally stops polling when the desktop closes.
internal sealed class SensorSession : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reading;
    private volatile CpuSensors _current = CpuSensors.Missing("正在初始化 CPU 传感器…");
    private long _observed;
    public CpuSensors Latest
    {
        get
        {
            var frame = _current;
            return frame.Note.Length == 0 && Environment.TickCount64 - Interlocked.Read(ref _observed) > 3500
                ? CpuSensors.Missing("CPU 采样超时，已隐藏过期数据。") : frame;
        }
    }

    public SensorSession() => _reading = Task.Run(() => Loop(_stop.Token));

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
                await process.StandardInput.WriteLineAsync("sample");
                var line = await process.StandardOutput.ReadLineAsync(stop).AsTask().WaitAsync(TimeSpan.FromSeconds(12), stop);
                var data = line is null ? null : JsonSerializer.Deserialize<CpuSensors>(line);
                if (data is null) throw new InvalidDataException();
                Interlocked.Exchange(ref _observed, Environment.TickCount64);
                _current = data;
                if (data.Note.Length != 0) return;
                await Task.Delay(1000, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception) { _current = CpuSensors.Missing("CPU 采集进程未响应，可刷新重试。"); }
        finally
        {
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
