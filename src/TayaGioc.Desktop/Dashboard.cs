using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private readonly LoadTrace _netChart = new(NetworkTint, null), _diskChart = new(DiskTint, null);
    private readonly LoadTrace _tempChart = new(Thermal, null), _powerChart = new(Blue, null);
    private readonly LoadTrace _effectiveChart = new(Violet, null);
    private readonly List<(Button Link, int Page)> _deviceButtons = [];
    private readonly List<Action> _railUpdates = [];
    private int _focusChart;
    private bool _focusNetwork;

    private LoadTrace[] OverviewPlots() =>
        [_cpuChart, _memoryChart, _gpuChart, _vramChart, _netChart, _diskChart, _tempChart, _powerChart, _effectiveChart];

    private void UpdateDriveTrace()
    {
        _diskChart.Push(_drives?.Select(d => d.TemperatureC).DefaultIfEmpty().Max());
        UpdateRailReadings();
    }

    private static string Rate(double? kib) => kib switch
    {
        null => "—",
        >= 1048576 => Units(kib / 1048576, "GiB/s", 1),
        >= 1024 => Units(kib / 1024, "MiB/s", 1),
        _ => Units(kib, "KiB/s", 1)
    };

    private sealed record DeviceTile(string Title, int Page, LoadTrace Plot, SolidColorBrush Tint,
        Func<string> Read, Func<string> Detail);

    private DeviceTile[] DeviceTiles(Snapshot data) =>
    [
        new("处理器", 1, _cpuChart, Cyan, () => Percent(_cpuChart.Current),
            () => $"{Temp(_cpu.Temperature)}   ·   {Power(_cpu.Watts)}"),
        new("内存", 2, _memoryChart, Violet, () => Percent(_memoryChart.Current),
            () => $"{MemoryKind(data)}   ·   {Total(data)}"),
        new("显卡", 3, _gpuChart, Rose, () => Percent(_gpu?.UtilizationPercent),
            () => $"{Temp(_gpu?.TemperatureC)}   ·   {Power(_gpu?.PowerW)}"),
        new("磁盘", 6, _diskChart, DiskTint, () => Temp(_diskChart.Current),
            () => _drives is { Length: > 0 } ? $"{_drives.Length} 块   ·   最高温度" : _deviceNote == "" ? "等待存储服务" : "磁盘读数不可用"),
        new("网络", 6, _netChart, NetworkTint, () => Rate(Network?.ReceiveKiBps + Network?.SendKiBps),
            () => Network?.ReceiveKiBps == null ? "等待网卡读数" : "物理网卡收发合计")
    ];

    private void HighlightDevice()
    {
        foreach (var (button, target) in _deviceButtons)
        {
            bool active = target == _page && (target != 6 || (button.Tag as string == "网络") == _focusNetwork);
            button.Background = active ? Hover : Brushes.Transparent;
            button.BorderBrush = active ? Divider : Brushes.Transparent;
        }
    }

    private void UpdateRailReadings()
    {
        foreach (var action in _railUpdates) action();
    }

    private void UpdateRail()
    {
        bool hidden = _preferences.HideDevices;
        Rail.Width = hidden ? 64 : Compact ? 180 : 202;
        Devices.Children.Clear();
        _railUpdates.Clear();
        _deviceButtons.Clear();
        SourceHeading.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in _sources)
        {
            if (button.Content is not StackPanel row || row.Children[1] is not TextBlock label) continue;
            button.Padding = new Thickness(hidden ? 0 : 12, 0, 0, 0);
            button.HorizontalContentAlignment = hidden ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            label.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            ((TextBlock)row.Children[0]).Margin = new Thickness(0, 0, hidden ? 0 : 10, 0);
            button.ToolTip = label.Text;
        }
        if (hidden) return;
        if (_coreData != null)
        {
            CoreRail(_coreData);
            return;
        }
        if (_experiment != null)
        {
            ExperimentRail(_experiment);
            return;
        }
        var title = Caption(_replay != null ? "文件回放" : IsLive && _page != 0 ? "设备   /   60 秒" : "设备清单");
        title.Margin = new Thickness(11, 3, 0, 9);
        Devices.Children.Add(title);
        if (_replay is { } replay)
        {
            var current = Text("—", 19, Mint, true);
            _railUpdates.Add(() => current.Text = replay.History.LatestTime?.ToString("HH:mm:ss") ?? "—");
            var info = Column(current, Note($"{replay.Count} 帧"), Note("已暂停本机采样"));
            info.Margin = new Thickness(11, 6, 0, 12);
            Devices.Children.Add(info);
        }
        else if (IsLive && Current != null)
        {
            foreach (var item in DeviceTiles(Current))
            {
                var value = Text("—", 13, Ink, true);
                var description = Caption("—");
                var head = Line((Text(item.Title, 13, item.Tint, true), 1), (value, 0));
                var spark = item.Plot.View(Compact ? 20 : 27);
                var box = Column(head, description, spark);
                var link = TileLink(item, box);
                link.BorderThickness = new Thickness(1);
                link.Margin = new Thickness(0, 0, 0, 3);
                link.Padding = new Thickness(10, Compact ? 4 : 7, 10, 3);
                _deviceButtons.Add((link, item.Page));
                _railUpdates.Add(() =>
                {
                    var overview = _page == 0;
                    spark.Visibility = overview ? Visibility.Collapsed : Visibility.Visible;
                    if (_verifying) spark.InvalidateVisual();
                    value.Text = !overview ? item.Read() : item.Title switch
                    {
                        "处理器" => $"{Current!.PhysicalCores}C / {Current.LogicalCount}T",
                        "内存" => Total(Current!), "显卡" => _gpu?.Architecture ?? "—",
                        "磁盘" => _drives?.FirstOrDefault()?.Bus ?? "—",
                        _ => Units(Network?.Adapters.FirstOrDefault(a => a.Connected)?.LinkBitsPerSecond / 1e6, "Mbps")
                    };
                    string info = !overview ? item.Detail() : item.Title switch
                    {
                        "处理器" => ShortCpu(Current!.CpuName), "内存" => MemoryKind(Current!) + $"  ·  {Current!.Dimms.Count} 条",
                        "显卡" => _gpu?.Name ?? Current!.Gpu,
                        "磁盘" => _drives?.FirstOrDefault()?.Model ?? "等待存储服务",
                        _ => Network?.Adapters.FirstOrDefault(a => a.Connected)?.Description ?? "未连接"
                    };
                    description.TextWrapping = overview ? TextWrapping.Wrap : TextWrapping.NoWrap;
                    description.MaxHeight = overview ? 36 : 20;
                    description.Text = info;
                    description.ToolTip = info;
                    description.Margin = new Thickness(0, overview ? 4 : 0, 0, overview ? 7 : 0);
                });
                Devices.Children.Add(link);
            }
        }
        else if (Current is { } snapshot)
        {
            foreach (var (name, value) in new[] { ("处理器", ShortCpu(snapshot.CpuName)),
                ("内存", $"{MemoryKind(snapshot)}   /   {Total(snapshot)}"), ("显卡", snapshot.Gpu), ("主板", snapshot.Board) })
            {
                var block = Column(Caption(name), Note(value == "" ? "未读取" : value));
                block.Margin = new Thickness(11, 6, 6, 14);
                Devices.Children.Add(block);
            }
        }
        HighlightDevice();
        UpdateRailReadings();
    }

    private Button TileLink(DeviceTile tile, FrameworkElement inner)
    {
        var link = new Button
        {
            Content = inner, Height = double.NaN, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), BorderBrush = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = $"查看{tile.Title}详情   ·   {tile.Plot.ToolTip}"
        };
        System.Windows.Automation.AutomationProperties.SetName(link, "查看" + tile.Title);
        link.Tag = tile.Title;
        link.Click += (_, _) =>
        {
            _focusNetwork = tile.Title == "网络";
            Navigate(tile.Page);
            if (_focusNetwork) _adapterSection?.BringIntoView();
        };
        link.MouseEnter += (_, _) => link.Background = Hover;
        link.MouseLeave += (_, _) => { link.Background = Brushes.Transparent; HighlightDevice(); };
        return link;
    }

    private void LiveOverview(Snapshot data)
    {
        var strip = new Grid();
        foreach (var device in DeviceTiles(data))
        {
            var indicator = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(2),
                Background = device.Tint, Margin = new Thickness(0, 0, 7, 0) };
            var caption = Line((indicator, 0), (Text(device.Title, 13, Muted), 1));
            var value = Text("—", device.Plot == _netChart ? 24 : 29, Ink);
            var unit = Caption("—");
            unit.Margin = new Thickness(5, 8, 0, 0);
            var reading = Line((value, 0), (unit, 1));
            reading.Height = 38;
            _updates.Add(() =>
            {
                string text = device.Read();
                int split = text.EndsWith('%') ? text.Length - 1 : text.LastIndexOf(' ');
                value.Text = split > 0 ? text[..split] : text;
                unit.Text = split > 0 ? text[split..].Trim() : "";
                reading.ToolTip = text;
            });
            var info = Column(caption, reading, Live(device.Detail, 12, Muted));
            info.Margin = new Thickness(13, 10, 6, 0);
            int i = strip.ColumnDefinitions.Count;
            var cell = new Border { Child = TileLink(device, Column(info, device.Plot.View(Compact ? 26 : 32))),
                BorderBrush = Divider, BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0) };
            strip.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(cell, i);
            strip.Children.Add(cell);
        }
        var overview = Card(strip);
        overview.Padding = new Thickness(0);
        Section(overview);

        (string Name, string Key, LoadTrace Plot, SolidColorBrush Tint, Func<string> Read)[] modes =
        [
            ("负载", "CpuPercent", _cpuChart, Cyan, () => Percent(_cpuChart.Current)),
            ("温度", "CpuTempC", _tempChart, Thermal, () => Temp(_tempChart.Current)),
            ("功耗", "PackageWatts", _powerChart, Blue, () => Power(_powerChart.Current)),
            ("有效频率", "EffectiveMHz", _effectiveChart, Violet, () => Clock(_effectiveChart.Current))
        ];
        var selected = modes[_focusChart];
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < modes.Length; i++)
        {
            int index = i;
            var button = SmallButton(modes[index].Name, index == _focusChart);
            button.Margin = new Thickness(0, 0, 5, 0);
            button.Click += (_, _) => { _focusChart = index; Navigate(0); };
            buttons.Children.Add(button);
        }
        var number = Live(selected.Read, 28, selected.Tint, true);
        var open = SmallButton("独立曲线");
        open.Click += (_, _) => ShowGraph(selected.Key);
        var bar = Line((number, 1), (open, 0));
        bar.Margin = new Thickness(0, 12, 0, 10);
        var footer = Line((Caption("60 秒前"), 1), (Caption("现在"), 0));
        var view = Column(buttons, bar, selected.Plot.View(Compact ? 100 : 122, false), footer);
        var details = Line(
            (Column(Caption("CPU 温度"), Live(() => Temp(_cpu.Temperature), 16, Thermal, true)), 1),
            (Column(Caption("封装功耗"), Live(() => Power(_cpu.Watts), 16, Blue, true)), 1),
            (Column(Caption("有效频率"), Live(() => Clock(_cpu.Effective), 16, Violet, true)), 1.15));
        details.Margin = new Thickness(0, 14, 0, 0);
        view.Children.Add(details);
        Section(Pair(Card(view), LoadTable(data), 1.08));
        var system = Column(Heading("平台信息", "Windows   /   SMBIOS"));
        foreach (var (left, leftValue, right, rightValue) in new[]
        {
            ("处理器", ShortCpu(data.CpuName), "主板", data.Board),
            ("显卡", data.Gpu, "BIOS", data.Bios),
            ("系统", data.Os, "电源计划", Plans(data))
        })
            system.Children.Add(Row(Line((Caption(left), -60), (Text(leftValue, 13), 1), (Caption(right), -76),
                (Text(rightValue, 13), 1)), Compact ? 28 : 32));
        Section(Card(system));
    }
}
