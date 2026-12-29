using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    internal FrameworkElement? ChannelPanel =>
        Body.Children.OfType<FrameworkElement>().FirstOrDefault(item => item.Name == nameof(ChannelPanel));

    private void DdrChannelPage()
    {
        if (!IsLive || !SupportsPlatform) return;
        var title = Text("DDR5 通道对照", 16, Ink, true);
        var panel = Column(Line((title, -155), (PlatformQuery(), 1)));
        if (_platform is { } snapshot)
        {
            // A missing controller must never shift the remaining channel into column 0.
            DdrChannel? Channel(int id) =>
                snapshot.Channels.Where(c => c.Controller == id).ToArray() is [var single] ? single : null;
            var first = Channel(0);
            var second = Channel(1);
            if (first != null || second != null)
            {
                var states = Pair(ChannelState(0, first), ChannelState(1, second));
                states.Margin = new Thickness(0, 10, 0, 2);
                panel.Children.Add(states);
                panel.Children.Add(Pair(
                    ChannelTable(_modules?.Ddr, first, second, "MCLK", "tCL", "tRCD", "tRP", "tRAS", "tRC", "tRTP"),
                    ChannelTable(_modules?.Ddr, first, second, "tRRDS", "tRRDL", "tFAW", "tWTRS", "tWTRL", "tRFC", "tRFC2")));
                panel.Children.Add(Note("UMC 仅显示查询时的读数，固件列来自 AMD_ACPI Current。MCLK 单位为 MHz，时序单位为周期。"));
                if (snapshot.Layout?.MemoryMHz is int mhz && first?.MclkMHz == mhz && second?.MclkMHz == mhz)
                    panel.Children.Add(Note($"SMU 表中的 MCLK 为 {mhz} MHz，与两个通道一致。"));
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

    private static FrameworkElement ChannelState(int id, DdrChannel? channel)
    {
        string state = channel == null ? "未取得有效读数" :
            $"P{channel.State}     ·     " + string.Join(" / ", Enumerable.Range(0, 4)
                .Where(i => (channel.ChipSelectMask & (1 << i)) != 0).Select(i => $"CS{i}"));
        var label = Text($"UMC {id}     {state}", 13, channel == null ? Muted : Violet, true);
        label.ToolTip = "P 表示活动的内存性能状态，CS 为启用的片选，不能据此确定模组插槽。";
        return label;
    }

    private static FrameworkElement ChannelTable(DdrFirmware? firmware, DdrChannel? first, DdrChannel? second,
        params string[] keys)
    {
        static TextBlock Cell(string text, Brush color, int size = 13)
        {
            var label = Text(text, size, color);
            label.TextAlignment = TextAlignment.Right;
            return label;
        }
        static Grid Cells(TextBlock key, TextBlock current, TextBlock a, TextBlock b, TextBlock result) =>
            Line((key, 1.15), (current, 1), (a, 1), (b, 1), (result, .85));
        var header = Cells(Text("项目", 12, Muted), Cell("固件", Muted, 12), Cell("UMC 0", Muted, 12),
            Cell("UMC 1", Muted, 12), Cell("对照", Muted, 12));
        header.Height = 27;
        var table = Column(header);
        foreach (var key in keys)
        {
            int? Read(int? clock, IReadOnlyDictionary<string, int>? timings) => key == "MCLK" ? clock :
                timings != null && timings.TryGetValue(key, out int cycles) ? cycles : null;
            var current = Read(firmware?.MclkMHz, firmware?.Timings);
            var a = Read(first?.MclkMHz, first?.Timings);
            var b = Read(second?.MclkMHz, second?.Timings);
            bool differs = new[] { current, a, b }.OfType<int>().Distinct().Count() > 1;
            bool missing = current == null || a == null || b == null;
            var result = Cell(differs ? "差异" : missing ? "缺测" : "一致", differs ? Thermal : missing ? Muted : Mint, 12);
            TextBlock Reading(int? value) => Cell(value?.ToString() ?? "—", value == null ? Muted : Ink);
            var row = Row(Cells(Text(key, 13, Muted), Reading(current), Reading(a), Reading(b), result), 27);
            row.ToolTip = key switch
            {
                "tRCD" => "UMC 的读写延迟相同时才显示统一的 tRCD。",
                "tRFC" or "tRFC2" => "所有启用片选的刷新时序有效且相同时才显示通道值。",
                _ => "横线表示缺测。任意两项有效值不同即标记差异，三项均有效且相同才标记一致。"
            };
            table.Children.Add(row);
        }
        return table;
    }
}
