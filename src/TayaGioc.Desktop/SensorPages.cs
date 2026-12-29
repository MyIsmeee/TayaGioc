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
            var number = Live(read, 20, label.Contains("温度") ? Thermal : label.Contains("功耗") ? Blue : _page == 2 ? Violet : _page == 3 ? Rose : Mint, true);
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
        {
            var value = Live(read, 13);
            if (label is "PCI 厂商 / 设备" or "子厂商 / 子设备" or "总线位置" or "VBIOS") value.FontFamily = MonoFace;
            panel.Children.Add(Row(Line((Text(label, 13, Muted), -112), (value, 1)), Compact ? 29 : 34));
        }
        return Card(panel);
    }

    private FrameworkElement Meter(int index)
    {
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Divider };
        var scale = new ScaleTransform(0, 1);
        track.Child = new Border { Background = Cyan, CornerRadius = new CornerRadius(3), RenderTransform = scale };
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
            if (days == _days) { option.Background = Selected; option.Foreground = Mint; }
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
                    Text(e.EventId.ToString()), Text(level,13, e.Level is 1 or 2 ? Thermal : Muted),
                    Text(e.ApicId == "" ? "—" : e.ApicId)), 35));
            }
        }
        Section(Card(rows));
    }
}
