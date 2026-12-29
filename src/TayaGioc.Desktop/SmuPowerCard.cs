using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private Border PowerCard(SmuPower power, string status)
    {
        var panel = Column(Line((Text("功耗与供电候选", 16, Ink, true), 1), (Caption(status), 0)));
        var card = Card(panel);
        card.Name = "CpuPower";
        if (!power.IsComplete())
        {
            panel.Children.Add(Note("PM 表候选字段不完整，无法对照。"));
            return card;
        }
        var cells = power.Cells.ToDictionary(c => c.Index);
        int height = Compact ? 25 : 28;

        static TextBlock Right(string text)
        {
            var label = Caption(text);
            label.TextAlignment = TextAlignment.Right;
            return label;
        }

        static string Display(float value, string format)
        {
            if (value == 0) return "0";
            // Preserve nonzero readings even below the usual display precision.
            float magnitude = MathF.Abs(value);
            return value.ToString(magnitude < 0.001f ? "0.#E-0" : magnitude < 0.1f ? "0.###" : format);
        }

        Grid Reading(int index, Brush tint, string format = "0.##")
        {
            var cell = cells[index];
            var value = cell.Value;
            var number = Text(value.HasValue ? Display(value.Value, format) : "—", 13, value.HasValue ? tint : Muted, true);
            number.TextAlignment = TextAlignment.Right;
            var grid = Line((Right($"d[{index}]"), 1), (number, -63));
            grid.Tag = cell;
            grid.Background = Brushes.Transparent;
            grid.ToolTip = $"{cell.Candidate}    ·    {cell.Mapping}\n" +
                $"PM 表 d[{index}]    ·    原码 0x{cell.RawBits:X8}\n" +
                (value.HasValue ? $"候选值 {value.Value:R}" : $"缺测    ·    {cell.Reason}");
            return grid;
        }

        static Grid Limits(TextBlock label, UIElement limit, UIElement debug, UIElement argus) =>
            Line((label, -92), (limit, 1), (debug, 1.35), (argus, 1.08));
        static Grid Rail(TextBlock label, UIElement request, UIElement measured, UIElement current, UIElement temp) =>
            Line((label, -92), (request, 1), (measured, 1), (current, 1), (temp, 1));

        panel.Children.Add(Note("本次查询取自同一份 PM 表。字段含义和单位待独立核验，不能据此判断是否触发限制。"));
        panel.Children.Add(Row(Limits(Caption("项目"), Right("上限 · 共同索引"), Right("当前 · SMUDebugTool"),
            Right("当前 · Argus")), 29));
        panel.Children.Add(Row(Limits(Text("PPT (W)", 13, Mint), Reading(2, Ink), Reading(7, Blue), Reading(3, Blue)), height));
        panel.Children.Add(Row(Limits(Text("TDC (A)", 13, Mint), Reading(8, Ink), Reading(9, Blue), Reading(9, Blue)), height));
        var unmapped = Right("未映射");
        unmapped.ToolTip = "Argus 未提供 EDC 当前值的映射。";
        panel.Children.Add(Row(Limits(Text("EDC (A)", 13, Mint), Reading(63, Ink), Reading(64, Blue), unmapped), height));
        panel.Children.Add(Note("PPT 当前值有两种映射，SMUDebugTool 对应 d[7]，Argus 对应 d[3]。"));

        var title = Line((Text("SVI3 供电轨", 15, Ink, true), 1), (Caption("ZenStates-Core 候选映射"), 0));
        title.Margin = new Thickness(0, 8, 0, 3);
        panel.Children.Add(title);
        panel.Children.Add(Row(Rail(Caption("供电轨"), Right("请求电压 (V)"), Right("测量电压 (V)"),
            Right("电流 (A)"), Right("VRM 温度 (°C)")), 29));
        foreach (var (name, first) in new[] { ("VDD", 48), ("SOC", 53), ("MISC", 58) })
            panel.Children.Add(Row(Rail(Text(name, 13, Mint), Reading(first, Cyan, "0.000"),
                Reading(first + 1, Cyan, "0.000"), Reading(first + 2, Ink), Reading(first + 4, Thermal, "0.#")), height));
        panel.Children.Add(Note("ZenStates-Core 将 d[58] 解释为 MISC 请求电压，Argus 将它归入内存 I/O 电压。"));
        int missing = power.Cells.Count(c => !c.Value.HasValue);
        panel.Children.Add(Note($"共 {cells.Count} 项，缺测 {missing} 项。悬停查看原码、映射来源和缺测原因。"));
        return card;
    }
}
