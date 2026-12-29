using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private static readonly string[] ChannelFields =
    [
        "MCLK", "tCL", "tRCD", "tRP", "tRAS", "tRC", "tRRDS", "tRRDL", "tFAW", "tWR", "tRTP", "tWTRS", "tWTRL",
        "tRFC", "tRFC2", "tRFCsb", "tRDRDSCL", "tRDRDSC", "tRDRDSD", "tRDRDDD",
        "tWRWRSCL", "tWRWRSC", "tWRWRSD", "tWRWRDD", "tRDWR", "tWRRD"
    ];

    private sealed record ChannelReading(string Key, int? Firmware, int? First, int? Second)
    {
        public bool Matches => Firmware.HasValue && Firmware == First && Firmware == Second;
        public bool Differs => Unequal(Firmware, First) || Unequal(Firmware, Second) || Unequal(First, Second);
        private static bool Unequal(int? a, int? b) => a.HasValue && b.HasValue && a != b;
    }

    internal FrameworkElement? ChannelPanel =>
        Body.Children.OfType<FrameworkElement>().FirstOrDefault(item => item.Name == nameof(ChannelPanel));

    private void DdrChannelPage()
    {
        if (!IsLive || !SupportsPlatform) return;
        var title = Text("DDR5 通道对照", 16, Ink, true);
        var summary = new StackPanel { Orientation = Orientation.Horizontal };
        var panel = Column(Line((title, -140), (PlatformQuery(), 1), (summary, 0)));
        if (_platform is { } snapshot)
        {
            // A missing controller must never shift the remaining channel into column 0.
            DdrChannel? Channel(int id) =>
                snapshot.Channels.Where(c => c.Controller == id).ToArray() is [var single] ? single : null;
            var first = Channel(0);
            var second = Channel(1);
            if (first != null || second != null)
            {
                var firmware = _modules?.Ddr;
                ChannelReading Compare(string key)
                {
                    int? Read(int? clock, IReadOnlyDictionary<string, int>? timings) => key == "MCLK" ? clock :
                        timings != null && timings.TryGetValue(key, out int cycles) ? cycles : null;
                    return new(key, Read(firmware?.MclkMHz, firmware?.Timings), Read(first?.MclkMHz, first?.Timings),
                        Read(second?.MclkMHz, second?.Timings));
                }
                var readings = ChannelFields.Select(Compare).ToArray();
                int matches = readings.Count(r => r.Matches), differences = readings.Count(r => r.Differs);
                void Count(string label, int n, Brush tint)
                {
                    var value = Text($"{label} {n}", 13, n > 0 ? tint : Muted, true);
                    value.Margin = new Thickness(14, 0, 0, 0);
                    summary.Children.Add(value);
                }
                Count("一致", matches, Mint);
                Count("差异", differences, Thermal);
                Count("缺测", readings.Length - matches - differences, Muted);
                summary.ToolTip = "统计包含 MCLK 与 25 项时序。三项均有效且相同才标记一致。";
                var states = Pair(ChannelState(0, first), ChannelState(1, second));
                states.Margin = new Thickness(0, Compact ? 4 : 7, 0, 0);
                panel.Children.Add(states);
                int split = readings.Length / 2;
                panel.Children.Add(Pair(ChannelTable(readings.Take(split)), ChannelTable(readings.Skip(split))));
                string smu = snapshot.Layout?.MemoryMHz is int mhz && first?.MclkMHz == mhz && second?.MclkMHz == mhz
                    ? $"    SMU MCLK 为 {mhz} MHz，与两个通道一致。" : "";
                var source = Caption("固件取自 AMD_ACPI Current，UMC 为查询时的读数。MCLK 单位为 MHz，时序单位为周期。\n" +
                    "横线表示缺测。任意两项有效值不同即标记差异。" + smu);
                source.Margin = new Thickness(0, 4, 0, 0);
                source.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(source);
            }
            else if (string.IsNullOrWhiteSpace(snapshot.MemoryNote))
                panel.Children.Add(Note("未取得有效的 DDR5 通道读数。"));
            if (!string.IsNullOrWhiteSpace(snapshot.MemoryNote)) panel.Children.Add(Note(snapshot.MemoryNote));
        }
        else panel.Children.Add(Note("可按需读取内存控制器（UMC），与 AMD_ACPI 固件报告值逐项对照。"));
        var card = Card(panel);
        card.Name = nameof(ChannelPanel);
        Section(card);
    }

    private FrameworkElement ChannelState(int id, DdrChannel? channel)
    {
        string state = channel == null ? "未取得有效读数" :
            $"P{channel.State}     ·     " + string.Join(" / ", Enumerable.Range(0, 4)
                .Where(i => (channel.ChipSelectMask & (1 << i)) != 0).Select(i => $"CS{i}"));
        var label = Text($"UMC {id}     {state}", 13, channel == null ? Muted : Violet, true);
        label.ToolTip = "P 表示活动的内存性能状态，CS 为启用的片选，不能据此确定模组插槽。";
        if (channel == null) return label;
        var export = SmallButton("导出通道");
        export.Height = 23;
        export.FontSize = 12;
        export.Padding = new Thickness(7, 0, 7, 0);
        export.ToolTip = $"仅保存 UMC {id} 的 MCLK 和有效时序，可作为 A 或 B 重新导入。";
        export.Click += (_, _) => ExportTimings(channel);
        return Line((label, 1), (export, 0));
    }

    private FrameworkElement ChannelTable(IEnumerable<ChannelReading> readings)
    {
        static TextBlock Cell(string text, Brush color, int size = 13)
        {
            var label = Text(text, size, color);
            label.TextAlignment = TextAlignment.Right;
            return label;
        }
        static Grid Cells(TextBlock key, TextBlock current, TextBlock a, TextBlock b, TextBlock result) =>
            Line((key, 1.65), (current, 1), (a, 1), (b, 1), (result, .8));
        var header = Cells(Text("项目", 12, Muted), Cell("固件", Muted, 12), Cell("UMC 0", Muted, 12),
            Cell("UMC 1", Muted, 12), Cell("对照", Muted, 12));
        header.Height = Compact ? 21 : 24;
        var table = Column(header);
        foreach (var item in readings)
        {
            var result = item.Matches ? Cell("一致", Mint, 12) :
                item.Differs ? Cell("差异", Thermal, 12) : Cell("缺测", Muted, 12);
            TextBlock Reading(int? value) => Cell(value?.ToString() ?? "—",
                value == null ? Muted : item.Differs && value != item.Firmware ? Thermal : Ink);
            var row = Row(Cells(Text(item.Key, 13, Muted), Reading(item.Firmware), Reading(item.First),
                Reading(item.Second), result), Compact ? 20 : 22);
            row.ToolTip = item.Key switch
            {
                _ when item.Differs && item.Firmware.HasValue => "橙色读数与固件报告值不同。差异本身不代表内存不稳定。",
                _ when item.Differs => "固件未报告有效值，两个通道的读数不同。",
                "tRCD" => "UMC 的读写延迟相同时才显示统一的 tRCD。",
                "tRFC" or "tRFC2" or "tRFCsb" => "所有启用片选的刷新时序有效且相同时才显示通道值。",
                _ => "横线表示缺测。任意两项有效值不同即标记差异，三项均有效且相同才标记一致。"
            };
            table.Children.Add(row);
        }
        return table;
    }
}
