using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;
using Observation = TayaGioc.Core.SingleCoreBaseline.Observation;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void CoreTrialPage(CoreWorkspace data, int view)
    {
        if (view == 0) CoreMatrix(data);
        else
        {
            var pulse = data.Baseline.Pulses[_corePulseIndex];
            Button Round(int round)
            {
                int index = Array.FindIndex(data.Baseline.Pulses, p => p.Logical == pulse.Logical && p.Round == round);
                var button = SmallButton($"第 {round + 1} 轮", round == pulse.Round);
                button.Margin = new Thickness(5, 0, 0, 0);
                button.Click += (_, _) => SelectCorePulse(index);
                AutomationProperties.SetAutomationId(button, $"CoreRound{round}");
                return button;
            }
            Section(Line((CoreSelection(pulse, _corePulseIndex), 1), (Round(0), 0), (Round(1), 0), (Round(2), 0),
                (CoreJump("返回矩阵", "CoreBack", 0), 0),
                (view == 1 ? CoreJump("查看原码", "CoreOpenRaw", 2) : CoreJump("重复统计", "CoreOpenRepeat", 1), 0)));
            if (view == 1) CoreRepeats(data, pulse);
            else CoreRaw(data, pulse);
        }
    }

    private Button CoreJump(string name, string id, int view)
    {
        var button = SmallButton(name);
        button.Margin = new Thickness(9, 0, 0, 0);
        button.Click += (_, _) => SelectCorePulse(_corePulseIndex, view);
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    private static string CoreLabel(Observation pulse, int index) =>
        $"LP {pulse.Logical}    /    第 {pulse.Round + 1} 轮    /    #{index:00}";

    private static TextBlock CoreSelection(Observation pulse, int index)
    {
        var label = Text(CoreLabel(pulse, index), 15, Mint, true);
        label.ToolTip = "轮次从 1 起，# 为从 0 起的原始采集索引";
        AutomationProperties.SetAutomationId(label, "CoreSelection");
        return label;
    }

    private static string CoreNumber(double? value, string format = "0.000") => value is double v
        ? v.ToString(Math.Abs(v) is > 0 and < .001 or >= 100000 ? "G4" : format, CultureInfo.InvariantCulture)
        : "—";

    private static TextBlock CoreCell(string value, Brush brush, bool heading = false)
    {
        var text = Text(value, heading ? 12 : 13, brush);
        text.TextAlignment = TextAlignment.Right;
        text.ToolTip = value;
        return text;
    }

    private Border CoreRow(double[] widths, string[] values, Brush? accent = null, bool heading = false)
    {
        var row = Line([.. values.Select((v, i) =>
        {
            var cell = CoreCell(v, heading ? Muted : i == 0 ? accent ?? Ink : Ink, heading);
            if (i == 0) cell.TextAlignment = TextAlignment.Left;
            return ((UIElement)cell, widths[i]);
        })]);
        var border = Row(row, Compact ? 24 : 28);
        if (heading) border.BorderThickness = new Thickness(0);
        return border;
    }

    private static bool CoreConflict(Observation p) =>
        p.OrderCheck.EmiAgrees == false || p.OrderCheck.SmuAgrees == false;

    private static string CoreVote(string domain, int? winner, bool? agrees) =>
        domain + (winner?.ToString() ?? "—") + (agrees == false ? "!" : "");

    private Button CoreMatrixButton(Observation p, int index, CorePulseQuality quality)
    {
        var check = p.OrderCheck;
        bool quiet = p.Activity.LowInterference;
        TextBlock Vote(string domain, int? winner, bool? agrees, Brush tint) =>
            CoreCell(CoreVote(domain, winner, agrees), agrees == false ? Thermal : agrees == true ? tint : Muted);
        var cells = Line((Text(quality.Comparable ? "◆" : quiet ? "●" : "×", 13,
                quality.Comparable ? Mint : quiet ? Cyan : Muted), -15),
            (CoreCell(CoreNumber(p.Clock.EffectiveMHz, "0"), p.Clock.EffectiveMHz.HasValue ? Ink : Muted), 1.1),
            (Vote("E", check.EmiWinner, check.EmiAgrees, Blue), 1),
            (Vote("S", check.SmuWinner, check.SmuAgrees, Violet), 1));
        cells.IsHitTestVisible = false;
        string tip = $"{CoreLabel(p, index)}    {CoreNumber(p.Clock.EffectiveMHz, "0.00")} MHz    " +
            $"{CoreNumber(p.MillionIterationsPerSecond, "0.00")} 百万次/秒\n" +
            $"EMI {CoreVote("", check.EmiWinner, check.EmiAgrees)}   /   AMD 排位 {check.AmdRank}       " +
            $"SMU {CoreVote("", check.SmuWinner, check.SmuAgrees)}   /   推导槽 {check.DerivedSlot}\n" +
            (p.Clock.Reason == null ? "" : p.Clock.Reason + "\n") +
            (quality.Comparable ? "双窗合格" : string.Join("、", quality.Reasons)) +
            "\n方向键选格，Home / End 定位首末格，Enter 查看原码";
        var button = new Button
        {
            Content = cells, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(3, 1, 3, 1), Padding = new Thickness(7, 0, 7, 0), Height = Compact ? 22 : 28,
            ToolTip = new TextBlock { Style = null, Text = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 390 }
        };
        AutomationProperties.SetName(button, tip);
        AutomationProperties.SetAutomationId(button, $"CorePulse{index}");
        return button;
    }

    private void CoreMatrix(CoreWorkspace data)
    {
        var report = data.Baseline;
        var pulses = report.Pulses;
        var selected = CoreSelection(pulses[_corePulseIndex], _corePulseIndex);
        var detail = new Border();
        var next = SmallButton("下一反例");
        next.IsEnabled = pulses.Any(CoreConflict);
        next.ToolTip = "按采集顺序查找 EMI 或 SMU 强响应与排序假设不符的记录";
        AutomationProperties.SetAutomationId(next, "CoreNextConflict");
        var status = Text("—", 12, Muted);
        var usable = SmallButton("双窗合格");
        usable.IsEnabled = data.Quality.Comparable > 0;
        usable.ToolTip = "按采集顺序定位下一段前窗安静、工作窗低干扰且频率有效的记录";
        usable.Margin = new Thickness(0, 0, 9, 0);
        AutomationProperties.SetAutomationId(usable, "CoreNextUsable");
        var matrix = Column(Line((selected, 0), (new Border(), -15), (status, 1), (usable, 0), (next, 0),
            (CoreJump("重复统计", "CoreOpenRepeat", 1), 0), (CoreJump("查看原码", "CoreOpenRaw", 2), 0)));
        AutomationProperties.SetAutomationId(matrix, "CoreMatrix");
        static TextBlock Center(string text, Brush brush, int size = 12)
        {
            var cell = Text(text, size, brush, size > 12);
            cell.TextAlignment = TextAlignment.Center;
            return cell;
        }
        static Grid Columns(UIElement lp, UIElement a, UIElement b, UIElement c, UIElement count) =>
            Line((lp, -38), (a, 1), (b, 1), (c, 1), (count, -52));
        var header = Line((Center("Win 核", Muted), -48), (Columns(Center("LP", Muted), Center("第 1 轮", Muted),
            Center("第 2 轮", Muted), Center("第 3 轮", Muted), Center("双窗", Muted)), 1));
        header.Height = Compact ? 26 : 32;
        matrix.Children.Add(header);

        // Matrix order follows Windows cores and sibling pairs. All navigation keeps the original pulse index.
        var byLp = Enumerable.Range(0, pulses.Length).ToLookup(i => pulses[i].Logical);
        int[] order = data.Mapping.Cores.SelectMany(c => c.Logical).SelectMany(lp => byLp[lp]).ToArray();
        var buttons = pulses.Select((p, i) => CoreMatrixButton(p, i, data.Quality.Pulses[i])).ToArray();
        usable.Click += (_, _) =>
        {
            var rows = data.Quality.Pulses;
            int index = Array.FindIndex(rows, _corePulseIndex + 1, q => q.Comparable);
            Seek(index < 0 ? Array.FindIndex(rows, q => q.Comparable) : index);
            buttons[_corePulseIndex].BringIntoView();
        };
        next.Click += (_, _) =>
        {
            int index = Array.FindIndex(pulses, _corePulseIndex + 1, CoreConflict);
            Seek(index < 0 ? Array.FindIndex(pulses, CoreConflict) : index);
            buttons[_corePulseIndex].BringIntoView();
        };
        foreach (var core in data.Mapping.Cores)
        {
            var pair = Column();
            foreach (int lp in core.Logical)
            {
                var row = byLp[lp].Select(i => buttons[i]).ToArray();
                var quality = data.Quality.Processors[lp];
                var count = CoreCell(data.Quality.IdleKnown == 0 ? "—" : $"{quality.Comparable} / 3", quality.Repeated ? Mint : Muted);
                count.ToolTip = $"工作低干扰 {quality.LowInterference}    双窗合格 {quality.Comparable}    同步子集 {quality.Synchronized}";
                count.Margin = new Thickness(0, 0, 6, 0);
                pair.Children.Add(Columns(Center($"{lp}", Ink, 13), row[0], row[1], row[2], count));
            }
            var name = Center($"{core.WindowsCore}", Cyan, 16);
            name.ToolTip = $"Windows 组 {core.Group} 核 {core.WindowsCore}    AMD {core.AmdCore}    推导槽 {core.DerivedSlot}";
            matrix.Children.Add(new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Divider,
                Child = Line((name, -48), (pair, 1)) });
        }
        foreach (var (pos, index) in order.Index())
        {
            var button = buttons[index];
            button.Click += (_, _) => Seek(index);
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; SelectCorePulse(index, 2); return; }
                int to = e.Key switch
                {
                    Key.Left => pos % 3 == 0 ? pos : pos - 1,
                    Key.Right => pos % 3 == 2 ? pos : pos + 1,
                    Key.Up => pos < 3 ? pos : pos - 3,
                    Key.Down => pos >= order.Length - 3 ? pos : pos + 3,
                    Key.Home => 0, Key.End => order.Length - 1, _ => -1
                };
                if (to < 0) return;
                e.Handled = true;
                Seek(order[to]);
                buttons[order[to]].Focus();
            };
        }
        var legend = Line((Text("◆ 双窗合格", 12, Mint), 0), (Center("● 低干扰", Cyan), 1), (Center("× 排除", Muted), 1),
            (Center("有效 MHz", Ink), 1),
            (Center("E  通道", Blue), 1), (Center("S  槽位", Violet), 1),
            (Center("!  排序反例", Thermal), 1.25), (Caption("—  缺测或无强响应"), 0));
        legend.Margin = new Thickness(0, 7, 0, 0);
        matrix.Children.Add(legend);
        var coverage = Note(data.Quality.IdleKnown == 0 ? "缺少前窗计时，无法判断双窗复现。" :
            $"双窗合格 {data.Quality.Comparable} / 36    ·    至少两次合格 {data.Quality.RepeatedProcessors} / 12 LP" +
            (data.Trial.SchemaVersion == 3 ? $"    ·    同步子集 {data.Quality.Synchronized} 段    ·    至少两次同步 {data.Quality.RepeatedSynchronized} / 12 LP" :
            "    ·    无独立 PM 起点"));
        AutomationProperties.SetAutomationId(coverage, "CoreRepeatCount");
        matrix.Children.Add(coverage);
        Section(Card(matrix));
        Section(Card(detail));
        Section(CoreTopology(data.Mapping));
        Seek(_corePulseIndex);

        void Seek(int index)
        {
            _corePulseIndex = index;
            var p = pulses[index];
            selected.Text = CoreLabel(p, index);
            status.Text = $"{CoreNumber(p.Clock.EffectiveMHz, "0.00")} MHz   ·   " +
                (data.Quality.Pulses[index].Comparable ? "双窗合格" : p.Activity.LowInterference ? "低干扰" : "已排除");
            status.ToolTip = status.Text;
            foreach (var (i, button) in buttons.Index())
            {
                button.IsTabStop = index == i;
                button.Background = index == i ? Selected : CoreConflict(pulses[i]) ? ColorsByRole["AlertBg"] : InputSurface;
                button.BorderBrush = index == i ? Mint : Brushes.Transparent;
            }
            detail.Child = CoreResponseDetail(data, p, index);
        }
    }

    private StackPanel CoreResponseDetail(CoreWorkspace data, Observation p, int index)
    {
        var core = data.Mapping.Cores.Single(c => c.Logical.Contains(p.Logical));
        var row = data.Mapping.Pulses[index];
        var check = p.OrderCheck;
        var panel = Column(Heading($"LP {p.Logical}    /    APIC {core.Apic[Array.IndexOf(core.Logical, p.Logical)]}",
            $"Win {core.WindowsCore}    ·    同胞 LP {p.Activity.Sibling}    ·    AMD {core.AmdCore}    ·    排位 {check.AmdRank}    ·    推导槽 {core.DerivedSlot}"));
        double[] widths = [1.2, 1, 1, 1, 1.8, 1];
        panel.Children.Add(CoreRow(widths, ["域", "最大增量", "领先量", "强响应", "排序对照", "核内票数"], heading: true));
        void Add(string name, CoreResponse r, CoreConsensus consensus, bool? matched, Brush tint)
        {
            string state = matched switch { true => "一致", false => "反例", _ => "未投票" };
            var line = CoreRow(widths, [name, CoreNumber(r.Peak), CoreNumber(r.Margin),
                r.Winner?.ToString() ?? "—", state, string.Join(" + ", consensus.VotesByLogical)], tint);
            panel.Children.Add(line);
            var notes = new[] { r.Reason, consensus.Reason }.OfType<string>();
            if (notes.Any()) panel.Children.Add(Note($"{name}    {string.Join("  ", notes)}"));
        }
        Add("EMI  W", row.EmiWatts, core.Emi, check.EmiAgrees, Blue);
        Add("SMU  GHz", row.SmuGHz, core.Smu, check.SmuAgrees, Violet);
        if (p.Clock.Reason != null) panel.Children.Add(Note(p.Clock.Reason));
        if (!p.Activity.LowInterference) panel.Children.Add(Note(string.Join("。", p.Activity.Exclusions)));
        return panel;
    }

    private Border CoreTopology(CoreMappingReport map)
    {
        string State(string? reason) => reason == null ? "六核通过" : "未通过";
        var table = Column(Heading("同核对应", $"组 0    /    Die 0       EMI {State(map.EmiReason)}       SMU {State(map.SmuReason)}"));
        AutomationProperties.SetAutomationId(table, "CoreTopology");
        double[] widths = [-42, -56, 2.3, -46, -55, 1.1, 1.1, 1.1];
        table.Children.Add(CoreRow(widths, ["Win", "LP", "APIC", "AMD", "推导槽", "通道候选", "槽候选", "全局 E / S"], heading: true));
        foreach (var c in map.Cores)
        {
            static string Id(int? n) => n?.ToString() ?? "—";
            var row = CoreRow(widths, [c.WindowsCore.ToString(), string.Join(" / ", c.Logical), string.Join(" / ", c.Apic),
                c.AmdCore.ToString(), c.DerivedSlot.ToString(), Id(c.Emi.Candidate), Id(c.Smu.Candidate),
                $"{Id(c.EmiCore)} / {Id(c.SmuSlot)}"], Cyan);
            table.Children.Add(row);
        }
        if (map.EmiReason != null) table.Children.Add(Note("EMI    " + map.EmiReason));
        if (map.SmuReason != null) table.Children.Add(Note("SMU    " + map.SmuReason));
        table.Children.Add(Note(map.Selection));
        table.Children.Add(Note("排序对照按 AMD Core ID 从小到大，以从零起的排位对照 EMI 通道，以启用槽顺序对照 SMU。结果仅适用于本次实验，不能确认 BIOS 编号。"));
        return Card(table);
    }
}
