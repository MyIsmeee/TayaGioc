using System.IO;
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
    private readonly LoadTrace _gpuChart = new(Rose), _vramChart = new(Violet);
    private readonly TextBlock _gpuValue = ValueLabel(), _vramValue = ValueLabel();
    private volatile int _intervalMs = 1000;
    private SensorSession? _sensors;
    private CoreLoadSampler? _coreSampler;
    private CancellationTokenSource? _monitorStop;
    private int _generation, _eventRequest, _days = 7;
    private readonly SemaphoreSlim _graphicsLease = new(1, 1);
    private NetworkReading? _lastNetwork;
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
        _history.SetWindow(_windowSeconds);
        _coreSampler = new CoreLoadSampler(snapshot.Cores, () => _intervalMs);
        _monitorStop = new CancellationTokenSource();
        _ = MonitorEnergy(_generation, _monitorStop.Token);
        _ = MonitorGpu(_generation, _monitorStop.Token);
        _ = MonitorDevices(_generation, _monitorStop.Token);
        _ = LoadMemory(snapshot, _generation);
        _ = LoadCpuDetails(snapshot, _generation);
        _ = ReadEvents(_days);
    }

    private WindowsPage? _windows;
    private bool CanLeaveDrafts() => _verifying ||
        ((_windows?.CanLeave(this) ?? true) && (_curve?.CanLeave(this) ?? true));

    private void StopMonitoring()
    {
        StopWorkbench();
        _changes = null;
        _comparedName = "";
        ClearTimings();
        _lastNetwork = _network = null;
        _drives = null;
        _driveTime = default;
        _deviceNote = "";
        _generation++;
        _eventRequest++;
        _monitorStop?.Cancel();
        _monitorStop?.Dispose();
        _monitorStop = null;
        _energyView = null;
        _meterError = null;
        _sensors?.Dispose();
        _sensors = null;
        _coreSampler?.Dispose();
        _coreSampler = null;
        _cpu = CpuSensors.Missing("");
        _coreLoads = [];
        _gpu = _latestGpu = null;
        _events = null;
        _modules = null;
        _cpuDetails = null;
        _curve?.EndSession();
        _curve = null;
        _windows?.EndSession();
        _windows = null;
        _platform = null;
        _platformPending = _platformFailed = false;
        _history = null;
        _updates.Clear();
        _sampler = new LoadSampler();
        Csv.IsEnabled = HasLoad = false;
        ResetPlots();
    }

    private void ResetPlots()
    {
        foreach (var trace in OverviewPlots()) trace.Reset();
        _cpuValue.Text = _memoryValue.Text = _gpuValue.Text = _vramValue.Text = "—";
    }

    private async Task MonitorGpu(int generation, CancellationToken token)
    {
        // Keep a sluggish graphics driver off the dispatcher. Close NVML on the
        // worker after the last query rather than blocking the UI on shutdown.
        try { await _graphicsLease.WaitAsync(token); }
        catch (OperationCanceledException) { return; }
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
                await Task.Delay(_intervalMs, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (_generation == generation) _latestGpu = null; }
        finally
        {
            try { await Task.Run(reader.Dispose); }
            finally { _graphicsLease.Release(); }
        }
    }

    private async Task LoadMemory(Snapshot snapshot, int generation)
    {
        try
        {
            var details = await Task.Run(() => MemoryInfoReader.Read(snapshot)).WaitAsync(TimeSpan.FromSeconds(12));
            if (_generation == generation) _modules = details;
        }
        catch (Exception)
        {
            if (_generation == generation) _modules = new(null, [], "扩展内存信息暂不可用。");
        }
        if (_generation != generation) return;
        // AMD firmware queries and the Ryzen provider share an exclusive lease.
        if (snapshot.CpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))
            _sensors = new SensorSession(() => _intervalMs, snapshot.PhysicalCores);
        if (_page == 2) Navigate(2);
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
        var priorCpu = _cpu;
        var priorGpu = _gpu;
        _cpu = _sensors?.Latest ?? CpuSensors.Missing(_modules == null ? "正在核对内存与处理器接口…" : "此机型暂未接入 CPU 遥测。");
        _coreLoads = _coreSampler?.Read() ?? [];
        _gpu = Environment.TickCount64 - _gpuTick < Math.Max(3500, 2 * _intervalMs + 500) || _latestGpu?.Name == "" ? _latestGpu : null;
        // A worker may finish after a tick. Never count its previous reading a second time.
        var cpu = ReferenceEquals(priorCpu, _cpu) ? null : _cpu;
        var gpu = ReferenceEquals(priorGpu, _gpu) ? null : _gpu;
        var network = Network;
        if (ReferenceEquals(_lastNetwork, network)) network = null;
        else _lastNetwork = network;
        var vram = VramUsage(_gpu);
        _gpuValue.Text = Percent(_gpu?.UtilizationPercent);
        _vramValue.Text = Percent(vram);
        _gpuChart.Push(gpu?.UtilizationPercent);
        _vramChart.Push(VramUsage(gpu));
        _netChart.Push(network?.ReceiveKiBps + network?.SendKiBps);
        _tempChart.Push(cpu?.Temperature);
        _powerChart.Push(cpu?.Watts);
        _effectiveChart.Push(cpu?.Effective);
        _history?.Add(new MetricFrame(DateTimeOffset.Now, sample.CpuPercent, sample.MemoryPercent,
            cpu?.Temperature, cpu?.Watts, cpu?.Effective, gpu?.TemperatureC, gpu?.PowerW,
            gpu?.UtilizationPercent, VramUsage(gpu), _coreLoads)
        {
            Ccd1TempC = cpu?.Ccd, GraphicsMHz = gpu?.GraphicsMHz, VramMHz = gpu?.MemoryMHz,
            FanPercent = gpu?.FanPercent, EncoderPercent = gpu?.EncoderPercent, DecoderPercent = gpu?.DecoderPercent,
            VramUsedMiB = VramUsed(gpu) / 1048576d,
            BusMHz = cpu?.BusMHz, CorePowerW = cpu?.CorePowerW,
            MemoryActivityPercent = gpu?.MemoryActivityPercent, Fan0Rpm = gpu?.Fan0Rpm, Fan1Rpm = gpu?.Fan1Rpm,
            PcieTxKBps = gpu?.PcieTxKBps, PcieRxKBps = gpu?.PcieRxKBps, TachometerRpm = gpu?.TachometerRpm,
            EnforcedPowerLimitW = gpu?.EnforcedPowerLimitW,
            ReceiveKiBps = network?.ReceiveKiBps, SendKiBps = network?.SendKiBps,
            Sensors = cpu?.Cores.Select(s => new CoreSensorMetric(s.Number, s.Clock, s.Effective, s.Watts)).ToArray()
        });
        RecordFrame();
        Csv.IsEnabled = _history?.Count > 0 && _exportDrain.IsCompleted;
        UpdateVisibleFields();
    }

    private void UpdateVisibleFields()
    {
        UpdateRailReadings();
        foreach (var update in _updates) update();
        foreach (var graph in _graphs.Values) graph.RefreshPlot();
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
        if (_closing || !_exportDrain.IsCompleted || _history is not { Count: > 0 }) return;
        var export = MetricLog.CaptureExport(_history);
        int generation = _generation;
        var dialog = new SaveFileDialog { Filter = "传感器记录 (*.csv)|*.csv", DefaultExt = ".csv",
            Title = "新建监测记录文件", FileName = $"TayaGioc-{DateTime.Now:yyyyMMdd-HHmmss}.csv", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true || generation != _generation || _closing) return;
        if (File.Exists(dialog.FileName)) { Warn("请选择新的文件名，已有记录不会被覆盖。"); return; }
        StartExport(dialog.FileName, export);
    }

    private void StartExport(string path, Func<string, Task> export, string label = "监测记录")
    {
        Csv.IsEnabled = false;
        Status.Text = $"正在导出{label}…";
        _exportDrain = WatchExport(path, export, label);
    }

    private async Task WatchExport(string path, Func<string, Task> export, string label)
    {
        int generation = _generation;
        try
        {
            await export(path);
            if (generation == _generation && !_closing)
                Status.Text = $"已保存{label}    ·    " + Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            SaveFailed(generation, $"{label}导出失败 · " + ex.Message);
            if (generation == _generation && !_closing) Status.Text = $"未能导出{label}";
        }
        finally { Csv.IsEnabled = _history?.Count > 0; }
    }

    internal object CheckMonitoring(string? folder)
    {
        if (!IsLive || _history == null || _history.Count < 2)
            throw new InvalidOperationException("No live history to verify.");
        var csv = _history.ToCsv();
        if (folder != null) File.WriteAllText(Path.Combine(folder, "metrics.csv"), csv);
        return new { Cpu = _cpu, Gpu = _gpu, CpuDetails = _cpuDetails,
            Platform = _platform == null ? null : new { _platform.Time, _platform.SmuQueryStart, _platform.SmuQueryEnd,
                _platform.SmuVersion, _platform.TableVersion, _platform.Configuration, _platform.ConfigurationNote,
                _platform.Layout, SmuSlots, Cppc, CppcMaxima, _platform.Cap2ByApic,
                _platform.Channels, _platform.CpuNote, _platform.MemoryNote },
            CpuSensorOrder = _cpuDetails?.SensorOrder(Current!.CpuName, _cpu.Cores.Select(c => c.Number)), CoreLoads = _coreLoads, Frames = _history.Count,
            VramUsedMiB = VramUsed(_gpu) / 1048576d, Columns = _history.Statistics().Count,
            ValidColumns = _history.Statistics().Count(s => s.Samples > 0),
            Missing = _history.Statistics().Where(s => s.Samples == 0).Select(s => s.Key),
            Whea = _events is null ? null : new { _events.Days, _events.Available, Count = _events.Entries.Count, _events.Note },
            Network, Disks = _drives, DriveSamples = _diskChart.SampleCount, Ddr = _modules?.Ddr, Pmic = _modules?.Modules.Select(d => new { d.PmicId, d.PmicRevision }),
            MemorySlots = _modules?.Slots, MemoryModules = _modules?.Modules.Count };
    }

    internal bool NoLiveData => !IsLive && _energyView == null && _cpu.Cores.Length == 0 && _history == null && _gpu == null
        && _platform == null && !_platformPending && !_platformFailed
        && _latestGpu == null && _modules == null && _cpuDetails == null && _events == null && _network == null && _drives == null && _coreLoads.Length == 0 && !Csv.IsEnabled;
}
