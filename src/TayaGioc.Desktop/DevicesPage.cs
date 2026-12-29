using System.Windows;
using System.Windows.Controls;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private DiskReading[]? _drives;
    private string _deviceNote = "";
    private NetworkReading? _network;
    private long _networkTick;
    private NetworkReading? Network => _network?.Note.Length > 0 || Environment.TickCount64 - _networkTick <= _intervalMs * 2 + 500 ? _network : null;

    private async Task MonitorDevices(int generation, CancellationToken token)
    {
        _ = LoadDrives(generation);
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

    private async Task LoadDrives(int generation)
    {
        try
        {
            var drives = await Task.Run(DeviceReader.ReadDrives).WaitAsync(TimeSpan.FromSeconds(12));
            if (_generation != generation) return;
            _drives = drives;
            if (drives.Length == 0) _deviceNote = "Windows 未返回物理磁盘。";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_generation != generation) return;
            _deviceNote = "存储服务无响应或权限不足，未获得磁盘数据。";
        }
        if (_page == 6) Navigate(6);
    }

    private void DevicesPage()
    {
        var storage = Column(Heading("物理磁盘", "Windows 存储服务   /   按需刷新"));
        Grid Cells(params string[] items) => Line(items.Select((text, index) =>
            ((UIElement)Text(text, 13, index == 0 ? Ink : Muted), index == 0 ? 2.7 : 1d)).ToArray());
        if (_drives is { Length: > 0 })
        {
            var head = Cells("设备型号", "总线", "容量", "温度", "磨损", "通电", "健康状态");
            head.Height = 26;
            storage.Children.Add(head);
            foreach (var disk in _drives)
                storage.Children.Add(Row(Cells(disk.Model, disk.Bus ?? "—",
                    Units(disk.Bytes / 1073741824d, "GiB", 1), Units(disk.TemperatureC, "°C"),
                    Units(disk.WearPercent, "%"), Units(disk.PowerOnHours, "h"), disk.Health ?? "—"), 36));
            storage.Children.Add(Note("温度与磨损为本次检测时的可靠性计数器。健康状态取自 Windows，未读取完整 SMART。横线表示驱动未提供有效数据。"));
        }
        else storage.Children.Add(Note(_deviceNote == "" ? "正在读取存储设备…" : _deviceNote));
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
        Section(Card(adapters));
    }
}
