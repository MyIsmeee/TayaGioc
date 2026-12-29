using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private FrameworkElement? _adapterSection;
    private DiskReading[]? _drives;
    private string _deviceNote = "";
    private readonly SemaphoreSlim _storageLease = new(1, 1);
    private DateTimeOffset _driveTime;
    private NetworkReading? _network;
    private long _networkTick;
    private NetworkReading? Network => _network?.Note.Length > 0 || Environment.TickCount64 - _networkTick <= _intervalMs * 2 + 500 ? _network : null;

    private async Task MonitorDevices(int generation, CancellationToken token)
    {
        _ = MonitorDrives(generation, token);
        var reader = new DeviceReader();
        try
        {
            await Task.Run(reader.DiscoverAdapters, token);
            while (!token.IsCancellationRequested)
            {
                NetworkReading frame;
                try { frame = await Task.Run(reader.ReadNetwork, token); }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    frame = new([], "未获得网卡计数器，稍后自动重试。");
                }
                if (_generation != generation) return;
                _network = frame;
                _networkTick = Environment.TickCount64;
                await Task.Delay(_intervalMs, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_generation == generation)
            {
                _network = new([], "物理网卡清单不可用，请刷新重试。");
                _networkTick = Environment.TickCount64;
            }
        }
    }

    private async Task MonitorDrives(int generation, CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            do
            {
                if (_generation != generation || token.IsCancellationRequested) return;
                DiskReading[]? drives = null;
                string note = "上一轮存储查询尚未结束，已跳过本次采集。";
                if (_storageLease.Wait(0))
                {
                    // Cancellation only stops waiting. A slow native query keeps the
                    // lease until it really returns, including across source switches.
                    var query = Task.Run<DiskReading[]?>(() =>
                    {
                        try { return DeviceReader.ReadDrives(); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
                        finally { _storageLease.Release(); }
                    });
                    try
                    {
                        drives = await query.WaitAsync(TimeSpan.FromSeconds(12), token);
                        note = drives switch
                        {
                            null => "存储服务不可用或权限不足，稍后重试。",
                            [] => "Windows 未返回物理磁盘。",
                            _ => ""
                        };
                    }
                    catch (TimeoutException) { note = "存储查询超时，已隐藏旧读数。"; }
                }
                if (_generation != generation || token.IsCancellationRequested) return;
                _driveTime = DateTimeOffset.Now;
                _drives = drives;
                _deviceNote = note;
                UpdateDriveTrace();
                if (_page == 6) UpdateVisibleFields();
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void StorageTable(StackPanel storage)
    {
        storage.Children.Clear();
        string stamp = _drives is { Length: > 0 } ? $"{_driveTime:HH:mm:ss}   /   " : "";
        storage.Children.Add(Heading("物理磁盘", $"Windows 存储服务   /   {stamp}每 15 秒"));
        if (_drives is not { Length: > 0 })
        {
            storage.Children.Add(Note(_deviceNote == "" ? "正在读取存储设备…" : _deviceNote));
            return;
        }
        Grid Cells(params string[] items) => Line(items.Select((text, index) =>
            ((UIElement)Text(text, 13, index == 0 ? Ink : Muted), index == 0 ? 2.7 : 1d)).ToArray());
        var head = Cells("设备型号", "总线", "容量", "系统温度", "工作上限", "系统磨损", "健康状态");
        head.Height = 26;
        storage.Children.Add(head);
        foreach (var disk in _drives)
        {
            storage.Children.Add(Row(Cells(disk.Model, disk.Bus ?? "—",
                Units(disk.Bytes / 1073741824d, "GiB", 1), Units(disk.WindowsTemperatureC, "°C"),
                Units(disk.OperatingMaxC, "°C"), Units(disk.WearPercent, "%"), disk.Health ?? "—"), 36));
            if (disk.Smart is { } smart) SmartRows(storage, smart);
            else
            {
                if (disk.Note.Length != 0) storage.Children.Add(Note(disk.Note));
                storage.Children.Add(Note($"Windows 计数器    /    通电 {Units(disk.PowerOnHours, "h")}    /    " +
                    $"未更正读取错误 {disk.ReadErrorsUncorrected?.ToString() ?? "—"}    /    未更正写入错误 {disk.WriteErrorsUncorrected?.ToString() ?? "—"}"));
            }
        }
        storage.Children.Add(Note("系统磨损与工作温度上限来自 Windows。NVMe 的寿命已用为设备估计值，两种磨损口径可能不同。横线表示缺测。"));
    }

    private static void SmartRows(StackPanel storage, StorageHealth data)
    {
        var status = Text(data.Warnings(), 13, data.WarningMask == 0 ? Mint : Thermal, true);
        status.TextWrapping = TextWrapping.Wrap;
        var banner = Line((Text("NVMe SMART   /   控制器健康日志 02h", 13, Blue, true), 1), (status, 1));
        banner.Margin = new Thickness(0, 7, 0, 8);
        storage.Children.Add(banner);
        static string Count(UInt128? value) => value?.ToString("N0") ?? "—";
        void Fields(params (string Caption, string Reading)[] fields)
        {
            var items = fields.Select(f =>
            {
                var value = Text(f.Reading, 13, Ink, true);
                value.ToolTip = f.Reading;
                return ((UIElement)Line((Text(f.Caption, 12, Muted), 1), (value, 1)), 1d);
            });
            storage.Children.Add(Row(Line(items.ToArray()), 30));
        }
        Fields(("综合温度", Units(data.CompositeC, "°C")), ("寿命已用", data.PercentageUsed == 255 ? "≥255 %" : $"{data.PercentageUsed} %"),
            ("可用备用空间", Units(data.SparePercent, "%")), ("备用阈值", Units(data.SpareThresholdPercent, "%")));
        Fields(("累计读取", Units(data.ReadTB, "TB", 2)), ("累计写入", Units(data.WrittenTB, "TB", 2)),
            ("通电小时", Count(data.PowerOnHours)), ("上电次数", Count(data.PowerCycles)));
        Fields(("异常断电", Count(data.UnsafeShutdowns)), ("介质错误", Count(data.MediaErrors)),
            ("错误日志条目", Count(data.ErrorLogEntries)), ("警告位", $"0x{data.WarningMask:X2}"));
        var temperatures = data.SensorsC.Select((value, index) => value == null ? null : $"#{index + 1}   {value} °C")
            .Where(label => label != null).ToArray();
        if (temperatures.Length != 0)
            storage.Children.Add(Note("设备温度传感器    " + string.Join("     /     ", temperatures)));
    }

    private void DevicesPage()
    {
        var storage = new StackPanel();
        DateTimeOffset? lastUpdate = null;
        _updates.Add(() =>
        {
            if (lastUpdate == _driveTime) return;
            lastUpdate = _driveTime;
            StorageTable(storage);
        });
        Section(Card(storage));

        var adapters = Column(Heading("物理网卡", "Windows   /   实时计数器"));
        var table = new StackPanel();
        adapters.Children.Add(table);
        NetworkReading? shown = null;
        _updates.Add(() =>
        {
            var network = Network;
            if (ReferenceEquals(shown, network) && table.Children.Count > 0) return;
            shown = network;
            table.Children.Clear();
            if (network == null || network.Note.Length > 0)
            {
                table.Children.Add(Note(network?.Note ?? (_network == null ? "正在读取网卡…" : "网卡采样超时。")));
                return;
            }
            Grid Nic(string name, string link, string rx, string tx, bool head = false) =>
                Line((Text(name, 13, head ? Muted : Ink), 2.6), (Text(link, 13, Muted), 1),
                    (Text(rx, 13, head ? Muted : Mint), 1), (Text(tx, 13, head ? Muted : Blue), 1));
            var header = Nic("适配器", "链路", "接收", "发送", true);
            header.Height = 26;
            table.Children.Add(header);
            foreach (var nic in network.Adapters.OrderByDescending(a => a.Connected))
                table.Children.Add(Row(Nic(nic.Description, nic.Connected ? Units(nic.LinkBitsPerSecond / 1e6, "Mbps") : "未连接",
                    Units(nic.ReceiveKiBps, "KiB/s", 2), Units(nic.SendKiBps, "KiB/s", 2)), 35));
        });
        adapters.Children.Add(Note("按相邻采样的字节差和实际间隔计算。断开、首次采样或计数器重置时留空。"));
        Section(_adapterSection = Card(adapters));
    }
}
