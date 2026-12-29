using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private readonly List<Action> _updates = [];
    private readonly LoadTrace _gpuChart = new("#5FE6C1"), _vramChart = new("#8EAFFF");
    private readonly TextBlock _gpuValue = ValueLabel(), _vramValue = ValueLabel();
    private SensorSession? _sensors;
    private CoreLoadSampler? _coreSampler;
    private CancellationTokenSource? _gpuStop;
    private int _generation, _eventRequest, _days = 7;
    private long _gpuTick;
    private NvidiaSample? _latestGpu;
    private double?[] _coreLoads = [];
    private CpuSensors _cpu = CpuSensors.Missing("");
    private NvidiaSample? _gpu;
    private WheaReport? _events;
    private MemoryDetails? _modules;
    private MetricHistory? _history;
    private bool IsLive => Current != null && _mode == DataMode.Live;
    private static ulong? VramUsed(NvidiaSample? gpu) =>
        gpu?.UsedBytes is ulong used ? used - (gpu.ReservedBytes ?? 0) : null;
    private static double? VramUsage(NvidiaSample? gpu) =>
        gpu?.TotalBytes is > 0 ? VramUsed(gpu) * 100.0 / gpu.TotalBytes.Value : null;

    private void StartMonitoring(Snapshot snapshot)
    {
        _history = new MetricHistory(snapshot.Cores, extended: true);
        _coreSampler = new CoreLoadSampler(snapshot.Cores);
        _sensors = snapshot.CpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) ? new SensorSession() : null;
        _gpuStop = new CancellationTokenSource();
        _ = MonitorGpu(_generation, _gpuStop.Token);
        _ = LoadMemory(_generation);
        _ = ReadEvents(_days);
    }

    private void StopMonitoring()
    {
        ClearTimings();
        _generation++;
        _eventRequest++;
        _gpuStop?.Cancel();
        _gpuStop?.Dispose();
        _gpuStop = null;
        _sensors?.Dispose();
        _sensors = null;
        _coreSampler?.Dispose();
        _coreSampler = null;
        _cpu = CpuSensors.Missing("");
        _coreLoads = [];
        _gpu = _latestGpu = null;
        _events = null;
        _modules = null;
        _history = null;
        _updates.Clear();
        _sampler = new LoadSampler();
        Csv.IsEnabled = HasLoad = false;
        ResetPlots();
    }

    private void ResetPlots()
    {
        foreach (var trace in new[] { _cpuChart, _memoryChart, _gpuChart, _vramChart }) trace.Reset();
        _cpuValue.Text = _memoryValue.Text = _gpuValue.Text = _vramValue.Text = "—";
    }

    private async Task MonitorGpu(int generation, CancellationToken token)
    {
        // Keep a sluggish graphics driver off the dispatcher. Close NVML on the
        // worker after the last query rather than blocking the UI on shutdown.
        var reader = new NvidiaReader();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var frame = await Task.Run(reader.Read, token);
                if (_generation != generation) return;
                _latestGpu = frame;
                _gpuTick = Environment.TickCount64;
                if (frame.Name == "" && frame.Note != "") break;
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (_generation == generation) _latestGpu = null; }
        finally { await Task.Run(reader.Dispose); }
    }

    private async Task LoadMemory(int generation)
    {
        try
        {
            var details = await Task.Run(MemoryInfoReader.Read).WaitAsync(TimeSpan.FromSeconds(12));
            if (_generation == generation) _modules = details;
        }
        catch (Exception)
        {
            if (_generation == generation) _modules = new(null, [], "扩展内存信息暂不可用。");
        }
        if (_generation == generation && _page == 2) Navigate(2);
    }

    internal async Task ReadEvents(int days)
    {
        if (!IsLive) return;
        int request = ++_eventRequest;
        _days = days;
        _events = null;
        if (_page == 5) Navigate(5);
        WheaReport result;
        try { result = await Task.Run(() => WheaReader.Read(days)).WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (Exception) { result = new(days, DateTimeOffset.Now, [], false, false, "无法完成系统事件查询，请稍后重试。"); }
        if (request != _eventRequest) return;
        _events = result;
        if (_page == 5) Navigate(5);
    }

    private void CollectMetrics(LoadSample sample)
    {
        _cpu = _sensors?.Latest ?? CpuSensors.Missing("此机型暂未接入 CPU 遥测。");
        _coreLoads = _coreSampler?.Read() ?? [];
        _gpu = Environment.TickCount64 - _gpuTick < 3500 || _latestGpu?.Name == "" ? _latestGpu : null;
        var vram = VramUsage(_gpu);
        _gpuValue.Text = Percent(_gpu?.UtilizationPercent);
        _vramValue.Text = Percent(vram);
        _gpuChart.Push(_gpu?.UtilizationPercent);
        _vramChart.Push(vram);
        _history?.Add(new MetricFrame(DateTimeOffset.Now, sample.CpuPercent, sample.MemoryPercent,
            _cpu.Temperature, _cpu.Watts, _cpu.Effective, _gpu?.TemperatureC, _gpu?.PowerW,
            _gpu?.UtilizationPercent, vram, _coreLoads)
        {
            Ccd1TempC = _cpu.Ccd, GraphicsMHz = _gpu?.GraphicsMHz, VramMHz = _gpu?.MemoryMHz,
            FanPercent = _gpu?.FanPercent, EncoderPercent = _gpu?.EncoderPercent, DecoderPercent = _gpu?.DecoderPercent,
            VramUsedMiB = VramUsed(_gpu) / 1048576d,
            Sensors = _cpu.Cores.Select(s => new CoreSensorMetric(s.Number, s.Clock, s.Effective, s.Watts)).ToArray()
        });
        Csv.IsEnabled = _history?.Count > 0;
        UpdateVisibleFields();
    }

    private void UpdateVisibleFields()
    {
        foreach (var update in _updates) update();
    }

    private TextBlock Live(Func<string?> format, double size = 14, Brush? tint = null, bool bold = false)
    {
        var label = Text("—", size, tint, bold);
        _updates.Add(() =>
        {
            string? value = format();
            label.Text = string.IsNullOrWhiteSpace(value) ? "—" : value;
            label.ToolTip = value;
        });
        return label;
    }

    private void Csv_Click(object sender, RoutedEventArgs e)
    {
        if (!IsLive || _history is not { Count: > 0 }) return;
        var data = _history.ToCsv();
        var dialog = new SaveFileDialog { Filter = "传感器记录 (*.csv)|*.csv", DefaultExt = ".csv",
            FileName = $"TayaGioc-{DateTime.Now:yyyyMMdd-HHmmss}.csv", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, data, new UTF8Encoding(true));
            Status.Text = "已保存监测记录    ·    " + Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex) { Warn("监测记录导出失败 · " + ex.Message); }
    }

    internal object CheckMonitoring(string? folder)
    {
        if (!IsLive || _history == null || _history.Count < 2)
            throw new InvalidOperationException("No live history to verify.");
        var csv = _history.ToCsv();
        if (folder != null) File.WriteAllText(Path.Combine(folder, "metrics.csv"), csv);
        return new { Cpu = _cpu, Gpu = _gpu, CoreLoads = _coreLoads, Frames = _history.Count,
            VramUsedMiB = VramUsed(_gpu) / 1048576d, Columns = _history.Statistics().Count,
            Whea = _events is null ? null : new { _events.Days, _events.Available, Count = _events.Entries.Count, _events.Note },
            MemorySlots = _modules?.Slots, MemoryModules = _modules?.Modules.Count };
    }

    internal bool NoLiveData => !IsLive && _cpu.Cores.Length == 0 && _history == null && _gpu == null
        && _latestGpu == null && _modules == null && _events == null && _coreLoads.Length == 0 && !Csv.IsEnabled;
}
