using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private static string Units(double? value, string suffix, int precision = 0) =>
        value.HasValue ? value.Value.ToString("F" + precision) + " " + suffix : "—";
    private static string Temp(double? value) => Units(value, "°C", 1);
    private static string Power(double? value) => Units(value, "W", 1);
    private static string Clock(double? value) => Units(value, "MHz");
    private static TextBlock Caption(string value) => Text(value, 12, Muted);

    private Border Strip(params (string Label, Func<string?> Read)[] items)
    {
        var grid = new Grid();
        for (int i = 0; i < items.Length; i++)
        {
            var (label, read) = items[i];
            var number = Live(read, 20, i % 2 == 0 ? Mint : Blue, true);
            number.Margin = new Thickness(0, 4, 0, 0);
            var cell = new Border
            {
                Child = Column(Caption(label), number), BorderBrush = Divider,
                BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                Padding = new Thickness(i == 0 ? 0 : 17, 0, 0, 0)
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        var card = Card(grid);
        card.Padding = new Thickness(19, 12, 16, 12);
        return card;
    }

    private Border Measured(string title, string tag, params (string Label, Func<string?> Value)[] entries)
    {
        var panel = Column(Heading(title, tag));
        foreach (var (label, read) in entries)
            panel.Children.Add(Row(Line((Text(label, 13, Muted), -112), (Live(read, 13), 1)), 34));
        return Card(panel);
    }

    private FrameworkElement Meter(int index)
    {
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Paint("#2D3C4B") };
        var scale = new ScaleTransform(0, 1);
        track.Child = new Border { Background = Mint, CornerRadius = new CornerRadius(3), RenderTransform = scale };
        double? Value() => _coreLoads.ElementAtOrDefault(index);
        _updates.Add(() => scale.ScaleX = (Value() ?? 0) / 100.0);
        var percent = Live(() => Percent(Value()), 13, Ink);
        percent.HorizontalAlignment = HorizontalAlignment.Right;
        return Line((track, 1), (percent, -60));
    }

    private Border LoadTable(Snapshot data)
    {
        var rows = Column(Heading("分核使用率", "Windows · PDH"));
        Grid Labels(UIElement a, UIElement b, UIElement c) => Line((a, 1), (b, 1.1), (c, 2.2));
        var header = Labels(Caption("组 / 索引"), Caption("逻辑处理器"), Caption("线程平均负载"));
        header.Height = 28;
        rows.Children.Add(header);
        for (int i = 0; i < data.Cores.Count; i++)
        {
            var c = data.Cores[i];
            rows.Children.Add(Row(Labels(Text($"{c.Group} / {c.WindowsCore}", 13, Mint),
                Text(string.Join("、", c.LogicalProcessors), 13), Meter(i)), 39));
        }
        if (data.Cores.Count == 0) rows.Children.Add(Note("没有完整的系统核心映射。"));
        return Card(rows);
    }

    private Border SensorTable(Snapshot data)
    {
        var rows = Column(Heading("逐核频率与功耗", "传感器编号"));
        Grid Labels(UIElement a, UIElement b, UIElement c, UIElement d) => Line((a, 0.8), (b, 1.15), (c, 1.12), (d, 0.92));
        var header = Labels(Caption("核心"), Caption("频率"), Caption("有效频率"), Caption("功耗"));
        header.Height = 28;
        rows.Children.Add(header);
        for (int i = 0; i < Math.Min(data.PhysicalCores, 256); i++)
        {
            int index = i;
            SensorCore? Sensor() => _cpu.Cores.ElementAtOrDefault(index);
            rows.Children.Add(Row(Labels(Live(() => Sensor() is { } s ? $"#{s.Number}" : "—", 13, Blue),
                Live(() => Clock(Sensor()?.Clock), 13), Live(() => Clock(Sensor()?.Effective), 13),
                Live(() => Power(Sensor()?.Watts), 13)), 39));
        }
        return Card(rows);
    }

    private static string Link(int? gen, int? width) =>
        gen is > 0 && width is > 0 ? $"PCIe {gen}.0 ×{width}" : "—";

    private void GpuPage(Snapshot data)
    {
        if (!IsLive)
        {
            Section(Facts("显卡", "快照", ("设备", data.Gpu)));
            Section(Note("快照中没有实时显卡读数。选择「检测本机」连接 NVIDIA 驱动。"));
            return;
        }
        Section(Strip(("核心温度", () => Temp(_gpu?.TemperatureC)),
            ("整卡功耗", () => Power(_gpu?.PowerW)), ("核心频率", () => Clock(_gpu?.GraphicsMHz)),
            ("显存频率", () => Clock(_gpu?.MemoryMHz)), ("风扇目标比例", () => Percent(_gpu?.FanPercent))));
        var usage = Metric("GPU 使用率", "", "NVML", "", _gpuValue, _gpuChart, Mint, Live(() => _gpu?.Name, 13));
        var vram = Metric("显存使用率", "", "NVML", "", _vramValue, _vramChart, Blue,
            Live(() => _gpu is { TotalBytes: ulong total } && VramUsed(_gpu) is ulong used
                ? $"已用 {used / 1048576d:N0} MiB    /    共 {total / 1048576d:N0} MiB" +
                  (_gpu.ReservedBytes is ulong reserved ? $"    ·    另保留 {reserved / 1048576d:N0} MiB" : "    ·    含保留")
                : null, 13));
        Section(Pair(usage, vram));
        Section(Pair(Measured("显卡规格", "NVIDIA · 设备 0",
            ("架构", () => _gpu?.Architecture), ("CUDA 核心", () => _gpu?.CudaCores?.ToString()),
            ("计算能力", () => _gpu?.ComputeCapability), ("显存位宽", () => Units(_gpu?.MemoryBusWidthBits, "bit")),
            ("最高核心频率", () => Clock(_gpu?.MaxGraphicsMHz)), ("最高显存频率", () => Clock(_gpu?.MaxMemoryMHz)),
            ("功耗上限", () => Power(_gpu?.PowerLimitW))),
            Measured("接口与驱动", "NVML",
            ("驱动版本", () => _gpu?.DriverVersion), ("VBIOS", () => _gpu?.Vbios), ("总线位置", () => _gpu?.PciBusId),
            ("当前链路", () => Link(_gpu?.PcieGeneration, _gpu?.PcieWidth)),
            ("最大链路", () => Link(_gpu?.MaxPcieGeneration, _gpu?.MaxPcieWidth)),
            ("视频编码负载", () => Percent(_gpu?.EncoderPercent)), ("视频解码负载", () => Percent(_gpu?.DecoderPercent)))));
        Section(Live(() => _gpu is null ? "等待 NVIDIA 驱动响应…" :
            _gpu.Note.Length > 0 ? _gpu.Note : "当前链路可能随节能状态变化。缺失的驱动字段显示为横线。", 12, Muted));
    }

    private int _statGroup;
    internal void SelectStatGroup(int group)
    {
        _statGroup = group;
        Navigate(4);
    }

    private void StatisticsPage()
    {
        if (!IsLive || _history == null)
        {
            Section(Note("选择「检测本机」开始采样。离线快照不包含传感器时间序列。"));
            return;
        }
        var history = _history;
        var reset = new Button { Content = "重置统计" };
        reset.Click += (_, _) =>
        {
            history.Reset();
            ResetPlots();
            Csv.IsEnabled = false;
            UpdateVisibleFields();
        };
        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        string[] names = ["总览", "分核读数", "显卡", "全部"];
        for (int i = 0; i < names.Length; i++)
        {
            int group = i;
            var option = new Button { Content = names[i], Margin = new Thickness(0, 0, 7, 0) };
            if (group == _statGroup) { option.Background = Paint("#193834"); option.Foreground = Mint; }
            option.Click += (_, _) => SelectStatGroup(group);
            filters.Children.Add(option);
        }
        Section(Line((filters, 1), (Live(() => $"最近 60 秒  ·  {history.Count} 帧     ", 13, Muted), 0), (reset, 0)));
        var rows = new StackPanel();
        Grid Labels(params TextBlock[] cells)
        {
            foreach (var cell in cells.Skip(1)) cell.HorizontalAlignment = HorizontalAlignment.Right;
            return Line((cells[0], 2.3), (cells[1], 1.3), (cells[2], 1.2), (cells[3], 1.2), (cells[4], 1.2), (cells[5], .72));
        }
        var heading = Labels(Caption("传感器"), Caption("当前值"), Caption("最小值"), Caption("最大值"),
            Caption("平均值"), Caption("样本"));
        heading.Height = 32;
        rows.Children.Add(heading);
        var stats = history.Statistics();
        _updates.Add(() => stats = history.Statistics());
        for (int i = 0; i < stats.Count; i++)
        {
            int index = i;
            var info = stats[i];
            bool core = info.Key.StartsWith("Sensor", StringComparison.Ordinal);
            bool gpu = info.Key.StartsWith("Gpu", StringComparison.Ordinal) ||
                       info.Key is "GraphicsMHz" or "VramMHz" or "FanPercent" or "EncoderPercent" or "DecoderPercent" or "VramUsedMiB";
            if (_statGroup == 0 && i >= 9 + (Current?.Cores.Count ?? 0) ||
                _statGroup == 1 && !core || _statGroup == 2 && !gpu) continue;
            string Value(double? number) => Units(number, info.Unit, info.Decimals);
            rows.Children.Add(Row(Labels(Text(info.Name, 13),
                Live(() => Value(stats[index].Current), 13, Mint, true),
                Live(() => Value(stats[index].Minimum), 13, Muted),
                Live(() => Value(stats[index].Maximum), 13, Muted),
                Live(() => Value(stats[index].Average), 13, Blue),
                Live(() => stats[index].Samples.ToString(), 13, Muted)), 30));
        }
        Section(Card(rows));
        Section(Note(_statGroup == 1
            ? "逐核读数按传感器自身的编号排列。不要直接套用 Windows 核心索引。"
            : "平均值只统计有效读数。重置会清空当前曲线和 CSV 缓冲，不影响已导出的文件。"));
    }

    private void EventsPage()
    {
        if (!IsLive)
        {
            Section(Note("离线快照不含事件日志。选择「检测本机」查询 Windows 硬件错误。"));
            return;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (int days in new[] { 1, 7, 30 })
        {
            var option = new Button { Content = days == 1 ? "24 小时" : $"{days} 天", Margin = new Thickness(8,0,0,0) };
            if (days == _days) { option.Background = Paint("#193834"); option.Foreground = Mint; }
            option.Click += async (_, _) => await ReadEvents(days);
            buttons.Children.Add(option);
        }
        Section(Line((Text("Windows 硬件错误记录", 16, Ink, true), 1), (buttons, 0)));
        if (_events is not { } report) { Section(Note("正在查询系统事件…")); return; }
        if (!report.Available) { Section(Note(report.Note)); return; }
        var list = report.Entries;
        Section(Strip(("已读取事件", () => list.Count.ToString()), ("严重 / 错误", () => list.Count(e => e.Level is 1 or 2).ToString()),
            ("警告", () => list.Count(e => e.Level == 3).ToString()), ("查询时间", () => report.CheckedAt.ToString("HH:mm:ss"))));
        Section(Note(report.Note));
        var rows = Column(Heading("系统日志", "Microsoft-Windows-WHEA-Logger"));
        if (list.Count == 0)
        {
            var empty = Text("所选时段内没有匹配记录", 16, Muted);
            empty.Margin = new Thickness(0,43,0,52);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            rows.Children.Add(empty);
        }
        else
        {
            Grid Labels(UIElement time, UIElement id, UIElement level, UIElement apic) =>
                Line((time, 2), (id, 1), (level, 1), (apic, 1));
            rows.Children.Add(Labels(Caption("本地时间"), Caption("事件 ID"), Caption("级别"), Caption("APIC ID")));
            foreach (var e in list)
            {
                var level = e.Level switch { 1 => "严重", 2 => "错误", 3 => "警告", 4 => "信息", 5 => "详细", _ => "其他" };
                rows.Children.Add(Row(Labels(Text(e.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),13),
                    Text(e.EventId.ToString()), Text(level,13, e.Level is 1 or 2 ? Paint("#F79C88") : Muted),
                    Text(e.ApicId == "" ? "—" : e.ApicId)), 35));
            }
        }
        Section(Card(rows));
    }
}
