using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private static readonly FontFamily DisplayFace = new("Segoe UI Variable Display, Segoe UI Variable, Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFace = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    private static TextBlock Text(string value, double size = 14, Brush? color = null, bool strong = false)
    {
        var label = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "未读取" : value,
            FontSize = size, Foreground = color ?? Ink,
            FontWeight = strong ? FontWeights.Medium : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (size >= 18) label.FontFamily = DisplayFace;
        label.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        if (value.Length > 14) label.ToolTip = value;
        return label;
    }

    private static TextBlock ValueLabel() => Text("—", 33, Ink, true);

    private static string ShortCpu(string name) =>
        Regex.Replace(name.Trim(), @"\s+\d+-Core Processor$|\s+with Radeon Graphics$", "", RegexOptions.IgnoreCase);

    private static string Capacity(long bytes) => bytes > 0 ? $"{bytes / 1073741824d:0.##} GiB" : "未读取";

    private static string MemoryType(int? type) => type switch
    {
        34 => "DDR5", 26 => "DDR4", 24 => "DDR3", 30 => "LPDDR4", 35 => "LPDDR5",
        _ => "内存"
    };

    private static string MemoryKind(Snapshot data)
    {
        var types = data.Dimms.Select(d => MemoryType(d.MemoryType)).Distinct().ToArray();
        return types.Length == 1 ? types[0] : "内存";
    }

    private static string Total(Snapshot data) => data.Dimms.Any(d => d.CapacityBytes == 0)
        ? "未读全" : Capacity(data.Dimms.Sum(d => d.CapacityBytes));

    private static string ProcessorInfo(Snapshot data) =>
        $"{(data.PhysicalCores > 0 ? data.PhysicalCores.ToString() : "—")} 核心    /    {(data.LogicalCount > 0 ? data.LogicalCount.ToString() : "—")} 线程";

    private static string Plans(Snapshot data) => data.PowerPlans switch
    {
        null => "未读取", int n when string.IsNullOrWhiteSpace(data.ActivePowerPlan) => $"共 {n} 项",
        int n => $"{data.ActivePowerPlan}    /    共 {n} 项"
    };

    private static string State(bool? value) => value switch { true => "可见", false => "未发现", _ => "未确认" };

    private static StackPanel Column(params UIElement[] items)
    {
        var panel = new StackPanel();
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    private static Grid Line(params (UIElement Child, double Width)[] parts)
    {
        var grid = new Grid();
        foreach (var (child, width) in parts)
        {
            Grid.SetColumn(child, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = width > 0 ? new GridLength(width, GridUnitType.Star)
                    : width < 0 ? new GridLength(-width) : GridLength.Auto
            });
            grid.Children.Add(child);
        }
        return grid;
    }

    private static Grid Pair(FrameworkElement a, FrameworkElement b, double left = 1) =>
        Line((a, left), (new Border(), -16), (b, 1));

    private Border Card(UIElement inner) => new() { Child = inner, Style = (Style)FindResource("Panel") };

    private void Section(FrameworkElement child)
    {
        child.Margin = new Thickness(0, Body.Children.Count == 0 ? 0 : Compact ? 9 : 13, 0, 0);
        Body.Children.Add(child);
    }

    private static FrameworkElement Note(string content)
    {
        var text = Text(content, 13, Muted);
        text.TextWrapping = TextWrapping.Wrap;
        text.Margin = new Thickness(1, 2, 1, 0);
        text.LineHeight = 21;
        return text;
    }

    private static Border Row(UIElement child, int height) => new()
    {
        Height = height, BorderBrush = Divider, Child = child, BorderThickness = new Thickness(0, 1, 0, 0)
    };

    private static FrameworkElement Heading(string title, string tag = "")
    {
        var line = Line((Text(title, 16, Ink, true), 1), (Text(tag, 12, Muted), 0));
        line.Margin = new Thickness(0, 0, 0, 15);
        return line;
    }

    private Border Facts(string title, string tag, params (string Field, string Value)[] fields)
    {
        var container = Column(Heading(title, tag));
        foreach (var (field, value) in fields)
            container.Children.Add(Row(Line((Text(field, 13, Muted), -100), (Text(value, 13), 1)), 35));
        return Card(container);
    }

    private Border Metric(string name, string detail, string caption, string offlineValue,
                          TextBlock reading, LoadTrace trace, Brush tint, TextBlock? dynamicDetail = null)
    {
        bool live = _mode == DataMode.Live;
        var top = Line((Text(name, 14, tint, true), 1), (Text(live ? "最近 60 秒" : "硬件快照", 12, Muted), 0));
        var right = Text(caption, 13, Muted);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        var numbers = Line((live ? reading : Text(offlineValue, 30, Ink, true), 0), (right, 1));
        numbers.Margin = new Thickness(0, 5, 0, 0);
        var container = Column(top, numbers);
        if (live) container.Children.Add(trace);
        var label = dynamicDetail ?? Text(detail, 13);
        label.Margin = new Thickness(0, 7, 0, 0);
        container.Children.Add(label);
        var card = Card(container);
        return card;
    }

    private void Overview(Snapshot data)
    {
        if (IsLive) { LiveOverview(data); return; }
        var cpu = Metric("处理器", ShortCpu(data.CpuName), data.Socket, ProcessorInfo(data), _cpuValue, _cpuChart, Cyan);
        var speeds = data.Dimms.Select(d => d.ConfiguredSpeed).Distinct().ToArray();
        string rate = speeds is [int n] && n > 0 ? $"    /    固件报告速度 {n}" : "";
        var ram = Metric("物理内存", $"{MemoryKind(data)}    /    {data.Dimms.Count} 条{rate}",
            MemoryKind(data), Total(data), _memoryValue, _memoryChart, Violet);
        Section(Pair(cpu, ram));
        Section(Pair(CoreTable(data, true), Facts("平台信息", "只读",
            ("主板", data.Board), ("BIOS", data.Bios), ("显卡", data.Gpu), ("电源计划", Plans(data)),
            ("WHEA 提供方", State(data.WheaAvailable)), ("AMD_ACPI", State(data.AmdAcpiActive)),
            ("操作系统", data.Os)), 1.08));
    }

    private Border CoreTable(Snapshot data, bool compact)
    {
        var rows = Column(Heading("物理核心拓扑", data.Cores.Count > 0 ? $"{data.Cores.Count} 个核心" : "未读取"));
        if (data.Cores.Count == 0)
        {
            rows.Children.Add(Note("当前数据没有提供核心映射。"));
            return Card(rows);
        }
        Grid TableLine(TextBlock core, TextBlock index, TextBlock logical, TextBlock group, TextBlock cache) =>
            compact ? Line((core, 1), (index, 1.3), (logical, 1.3))
                : Line((core, 1), (group, 1), (index, 1.25), (logical, 1.7), (cache, 1.15));
        TextBlock Header(string value) => Text(value, 12, Muted);
        var headers = TableLine(Header("显示序号"), Header("系统核心索引"), Header("逻辑处理器"),
            Header("处理器组"), Header("末级缓存索引"));
        headers.Height = 28;
        rows.Children.Add(headers);
        int order = 0;
        foreach (var core in data.Cores.Take(compact ? 8 : data.Cores.Count))
        {
            var logical = string.Join("   /   ", core.LogicalProcessors);
            if (compact && core.Group != 0) logical = $"G{core.Group}   {logical}";
            rows.Children.Add(Row(TableLine(Text($"Core  {++order:00}", 14, Mint, true),
                Text(core.WindowsCore.ToString()), Text(logical), Text(core.Group.ToString()), Text(core.CacheIndex.ToString())), 36));
        }
        if (compact && data.Cores.Count > 8)
            rows.Children.Add(Note("更多核心请在「处理器核心」中查看。"));
        return Card(rows);
    }

    private CurvePage? _curve;

    private void CpuPage(Snapshot data)
    {
        if (data.CpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) && data.Cores.Count is > 0 and <= 64)
        {
            _curve ??= new CurvePage(new CurveDraft(data), () => QueryPlatformAsync(fromCurve: true),
                () => Scroll.ScrollToVerticalOffset(_curve!.ActualHeight + (Compact ? 9 : 13)));
            string status = !IsLive ? "离线拓扑 · 按 Windows 组与索引编辑。当前 CO、CPPC 与槽位未采集。" :
                _cpuDetails == null ? "正在核对处理器身份…" : !SupportsPlatform ? "此平台暂不支持只读查询，可编辑候选。" :
                _platformPending ? "正在读取 SMU 配置与核心能力…" : _platformFailed ? "采集通道不可用，请刷新本机。" :
                _platform != null ? _platform.ConfigurationNote.Length > 0 ? _platform.ConfigurationNote : _platform.CpuNote :
                "按需读取核心能力、CO 与 PBO 限制，每次检测本机仅查询一次。";
            _curve.ShowReadings(_cpuDetails, Cppc, SmuSlots, _platform, status,
                SupportsPlatform && _platform == null && !_platformPending && !_platformFailed);
            var page = _curve;
            _updates.Add(() => page.Query.IsEnabled = _sensors != null);
            Section(page);
        }
        if (IsLive)
        {
            Section(Strip(("CPU 温度", () => Temp(_cpu.Temperature)), ("CCD 1 温度", () => Temp(_cpu.Ccd)),
                ("封装功耗", () => Power(_cpu.Watts)), ("平均有效频率", () => Clock(_cpu.Effective))));
            Section(Pair(LoadTable(data), SensorTable(data)));
            Section(Live(() => _cpu.Note.Length > 0 ? _cpu.Note : "来源  LibreHardwareMonitor  ·  两表使用各自的核心编号，不能按行直接对照。", 13, Muted));
            CpuDetailsPage(data);
        }
        else Section(Facts("处理器", ProcessorInfo(data), ("型号", data.CpuName), ("插槽", data.Socket)));
        if (IsLive)
        {
            Section(new Expander { Header = Text("查看完整的 Windows 核心拓扑", 14, Mint, true), Foreground = Ink, Content = CoreTable(data, false) });
        }
        else Section(CoreTable(data, false));
        if (!IsLive) Section(Note("当前是离线数据。系统核心索引和逻辑处理器编号均相对于所属处理器组。"));
    }

    private void MemoryPage(Snapshot data)
    {
        string slots = _modules?.Slots is int count ? $"{data.Dimms.Count} / {count}" : $"{data.Dimms.Count} 条";
        Section(Strip(("安装容量", () => Total(data)), ("内存类型", () => MemoryKind(data)),
            ("插槽使用", () => slots), ("模组来源", () => IsLive ? "SMBIOS" : "离线快照")));
        if (_timingA != null) TimingPanel();
        DdrPage(data);
        Border Module(DimmRow dimm, int index)
        {
            string location = string.Join("  /  ", new[] { dimm.Bank, dimm.Locator }.Where(x => x.Length > 0));
            var found = _modules?.Modules.Where(d => d.Bank == dimm.Bank && d.Locator == dimm.Locator &&
                d.PartNumber == dimm.PartNumber).ToArray();
            ModuleDetails? m = found is [var single] ? single : null;
            static string Volts(int? mv) => Units(mv / 1000d, "V", 3);
            List<(string, string)> items = [("位置", location), ("厂商", dimm.Manufacturer), ("料号", dimm.PartNumber),
                ("配置速度", dimm.ConfiguredSpeed is > 0 ? $"{dimm.ConfiguredSpeed}  ·  SMBIOS" : "未读取"),
                ("配置电压", Volts(dimm.ConfiguredVoltageMv))];
            if (m != null)
            {
                items.Add(("规格", m.FormFactor switch { 8 => "DIMM", 12 => "SO-DIMM", _ => "—" }));
                items.Add(("Rank", m.Rank is int rank ? $"{rank}R" : "—"));
                items.Add(("数据 / 总位宽", $"{Units(m.DataWidth,"bit")}  /  {Units(m.TotalWidth,"bit")}"));
                if (m.PmicId != null)
                    items.Add(("PMIC 0 · 固件", m.PmicId + (m.PmicRevision is null ? "" : $"  /  Rev {m.PmicRevision}")));
                items.Add(("电压范围", $"{Volts(m.MinVoltageMv)} – {Volts(m.MaxVoltageMv)}"));
            }
            return Facts($"内存条 {index + 1:00}", Capacity(dimm.CapacityBytes), items.ToArray());
        }
        for (int index = 0; index < data.Dimms.Count; index += 2)
        {
            var first = Module(data.Dimms[index], index);
            Section(index + 1 < data.Dimms.Count ? Pair(first, Module(data.Dimms[index+1], index+1)) : first);
        }
        if (_modules is { Note.Length: > 0 }) Section(Note(_modules.Note));
        if (_timingA == null) TimingPanel();
    }

    private void SystemPage(Snapshot data)
    {
        ComparisonPage();
        if (IsLive) DevicesPage();
        Section(Facts("系统设备", "Windows", ("操作系统", data.Os), ("主板", data.Board),
            ("BIOS", data.Bios), ("显卡", data.Gpu), ("电源计划", Plans(data))));
        Section(Facts("数据可用性", "只读探测", ("WHEA 提供方", State(data.WheaAvailable)),
            ("AMD_ACPI", State(data.AmdAcpiActive)), ("系统核心映射", data.Cores.Count > 0 ? "已读取" : "未读取")));
        Section(Note("WHEA 提供方可见仅说明能够识别该事件来源。AMD_ACPI 可见也无法确认当前主板允许修改处理器或内存参数。"));
    }
}
