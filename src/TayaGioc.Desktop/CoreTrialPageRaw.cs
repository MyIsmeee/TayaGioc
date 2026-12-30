using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TayaGioc.Core;
using Observation = TayaGioc.Core.SingleCoreBaseline.Observation;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void CoreRaw(CoreWorkspace data, Observation p)
    {
        var raw = data.Trial.Pulses[_corePulseIndex];
        var mapping = data.Mapping.Pulses[_corePulseIndex];
        int usable = data.Quality.Pulses[_corePulseIndex].EnergyWindows;
        var energy = Column(Heading("EMI 核心通道", $"空闲窗 {p.Channels.Count(c => c.Idle.Watts.HasValue)} / 6    ·    工作窗 {usable} / 6    ·    设备计时"));
        AutomationProperties.SetAutomationId(energy, "CoreEnergy");
        double[] widths = [-50, 1, 1, 1, 1, 1, 1.12, 1.12];
        energy.Children.Add(CoreRow(widths, ["通道", "空闲 W", "工作 W", "增量 W", "工作 J", "投票 ΔW", "空闲 ms", "工作 ms"], heading: true));
        var reasons = new List<string>();
        foreach (var channel in p.Channels)
        {
            int id = channel.EmiCore;
            var work = channel.Work;
            var idle = channel.Idle;
            var change = mapping.EmiWatts.Changes[id];
            var row = CoreRow(widths, [$"E{id}", CoreNumber(idle.Watts), CoreNumber(work.Watts), CoreNumber(channel.DeltaWatts),
                CoreNumber(work.Joules), CoreNumber(change.Reason == null ? change.Delta : null),
                CoreNumber(idle.DeviceMs), CoreNumber(work.DeviceMs)], work.Reason == null ? Blue : Thermal);
            if (mapping.EmiWatts.Winner == id) row.Background = Selected;
            energy.Children.Add(row);
            if (idle.Reason != null) reasons.Add($"E{id} 空闲    {idle.Reason}");
            if (work.Reason != null) reasons.Add($"E{id} 工作    {work.Reason}");
            if (change.Reason != null) reasons.Add($"E{id} 投票    {change.Reason}");
        }
        string winner = mapping.EmiWatts.Winner is int w ? $"E{w}" : mapping.EmiWatts.Reason ?? "—";
        string target = p.Energy.EmiCore is int core ? $"E{core}    {CoreNumber(p.Energy.Joules)} J" : p.Energy.Reason ?? "—";
        energy.Children.Add(Note($"最大增量 {CoreNumber(mapping.EmiWatts.Peak)} W    ·    领先 {CoreNumber(mapping.EmiWatts.Margin)} W    ·    强响应 {winner}"));
        energy.Children.Add(Note($"目标核心    {target}"));
        if (reasons.Count > 0) energy.Children.Add(Note(string.Join("    ·    ", reasons)));
        Section(Card(energy));
        Section(CoreTimingEvidence(data.Quality.Pulses[_corePulseIndex].Timing, raw));
        Section(CorePmEvidence(p, raw, mapping.SmuGHz));
        if (data.Slots is { } slots)
        {
            foreach (var window in slots.Windows.AsSpan(_corePulseIndex * 2, 2))
            {
                string period = window.Phase == "Low" ? "空闲" : "工作";
                var time = window.PreviousEnd is long previous
                    ? $"{(window.End - previous) * 1000d / slots.TickFrequency:0.000} ms" : "无前序";
                var fields = Column(Heading($"LP {p.Logical}    /    第 {p.Round + 1} 轮    /    {period}窗", $"两次 PM 更新结束间隔    {time}"));
                double[] sizes = [-54, 1.2, 1, 1, 1, 1, 1.1];
                fields.Children.Add(CoreRow(sizes, ["索引", "原码", "原值", "EMI W", "原值差", "缩放差", "主机 ms"], heading: true));
                foreach (var field in window.Channels)
                {
                    var row = CoreRow(sizes, [$"d[{field.Index}]", $"0x{field.RawBits:X8}",
                        CoreNumber(field.Raw), CoreNumber(field.Watts), CoreNumber(field.DirectError),
                        CoreNumber(field.ScaledError), CoreNumber(field.HostMs)], Violet);
                    if (_slotFocus == (window.Index, field.Core))
                    {
                        row.Background = ColorsByRole["AlertBg"];
                        AutomationProperties.SetAutomationId(row, "CoreFocusedSlot");
                    }
                    fields.Children.Add(row);
                    if (field.Reason != null) fields.Children.Add(Note($"E{field.Core}    {field.Reason}"));
                }
                if (window.Reason != null) fields.Children.Add(Note("该窗已排除    " + window.Reason));
                fields.Children.Add(Note("按固定顺序对照 E0–E5。槽位统计独立筛查缓存和设备时长，不要求进入同步子集，数差不能证明同步或量纲。"));
                var card = Card(fields);
                card.Tag = window.Index;
                Section(card);
            }
        }
        Section(CoreWindowEvidence(p));
        Section(CoreEmiEvidence(raw));
        Section(CoreWorkerEvidence(raw, p, data.Trial.TickFrequency));
    }

    private Border CoreTimingEvidence(CoreWindowSync timing, CorePulse raw)
    {
        var panel = Column(Heading("PM 与 EMI 对时", $"PM 空闲 / 工作间隔    {CoreNumber(timing.IdlePmMs)} / {CoreNumber(timing.WorkPmMs)} ms"));
        AutomationProperties.SetAutomationId(panel, "CoreTiming");
        double[] widths = [-56, 1, 1, 1, 1.12, 1.12];
        panel.Children.Add(CoreRow(widths, ["通道", "空闲前", "工作前", "工作后", "空闲时长差", "工作时长差"], heading: true));
        foreach (var c in timing.Channels)
            panel.Children.Add(CoreRow(widths, [$"E{c.Core}", CoreNumber(c.AnchorMs), CoreNumber(c.LowMs),
                CoreNumber(c.HighMs), CoreNumber(c.IdleSpanErrorMs), CoreNumber(c.WorkSpanErrorMs)], Blue));
        panel.Children.Add(Note("单位 ms。端点取 EMI 读取结束减 PM 更新结束，时长差取末端减首端。主机对时不能确定固件实际取样时间。"));
        panel.Children.Add(Note(timing.Aligned ? "三端时差均在 10 ms 内，低、高位缓存一致。" : string.Join("    ·    ", timing.Reasons)));
        if (raw.Preparation is { } prep)
            panel.Children.Add(Note($"独立 PM 起点    {prep.Anchor.Start} – {prep.Anchor.End}    ·    Tctl 原码    0x{prep.Before.Raw:X8} / 0x{prep.After.Raw:X8}"));
        else panel.Children.Add(Note("旧版空闲前对照上一段高位。首段缺少前序，不判断同步。"));
        return Card(panel);
    }

    private Border CorePmEvidence(Observation p, CorePulse raw, CoreResponse smu)
    {
        static string Cache(bool? match) => match switch { true => "一致", false => "冲突", _ => "无前序" };
        var panel = Column(Heading("d[64]    /    EDC 候选", $"缓存核对    低位 {Cache(p.LowPriorMatchesPrevious)}    ·    高位 {Cache(p.HighPriorMatchesPrevious)}"));
        AutomationProperties.SetAutomationId(panel, "CoreD64");
        var band = Line((Column(Caption("工作前"), Text(CoreNumber(p.Low64.Value, "0.0000"), 19, Violet, true)), 1),
            (Column(Caption("工作中"), Text(CoreNumber(p.High64.Value, "0.0000"), 19, Violet, true)), 1),
            (Column(Caption("高减低"), Text(CoreNumber(p.Effect64, "0.0000"), 19, Ink, true)), 1),
            (Column(Caption("更新后原码    /    低 · 高"), Text($"0x{p.Low64.RawBits:X8}    0x{p.High64.RawBits:X8}", 13, Ink)), 1.8));
        panel.Children.Add(band);
        if (p.Effect64Reason != null) panel.Children.Add(Note($"配对排除    {p.Effect64Reason}"));
        panel.Children.Add(Note($"更新前原码    0x{raw.Low.Prior[64]:X8}    /    0x{raw.High.Prior[64]:X8}。缓存冲突时保留原码，排除该对。"));
        var heading = Heading("SMU 活动时钟槽", "工作中减工作前    /    GHz");
        heading.Margin = new Thickness(0, 12, 0, 4);
        panel.Children.Add(heading);
        double[] widths = [-40, -65, 1, 1, 1, 1.45, 1.45];
        panel.Children.Add(CoreRow(widths, ["槽位", "索引", "工作前", "工作中", "增量", "前值原码", "中值原码"], heading: true));
        foreach (var change in smu.Changes)
        {
            int index = 325 + change.Index;
            var row = CoreRow(widths, [$"S{change.Index}", $"d[{index}]", CoreNumber(change.Low), CoreNumber(change.High),
                CoreNumber(change.Delta), $"0x{raw.Low.Current[index]:X8}", $"0x{raw.High.Current[index]:X8}"], Violet);
            if (smu.Winner == change.Index) row.Background = Selected;
            panel.Children.Add(row);
        }
        string winner = smu.Winner is int slot ? $"S{slot}" : smu.Reason ?? "—";
        panel.Children.Add(Note($"推导槽 S{p.OrderCheck.DerivedSlot}    ·    最大增量 {CoreNumber(smu.Peak)} GHz    ·    领先 {CoreNumber(smu.Margin)} GHz    ·    强响应 {winner}"));
        return Card(panel);
    }

    private Border CoreWindowEvidence(Observation p)
    {
        var panel = Column(Heading("EMI 窗口核对", "主机调用给出的最短与最长间隔    /    ms"));
        double[] widths = [-50, 1.55, 1, 1.55, 1];
        panel.Children.Add(CoreRow(widths, ["通道", "空闲主机范围", "空闲设备", "工作主机范围", "工作设备"], heading: true));
        static string Range(SingleCoreBaseline.Energy e) => e.HostMinMs == null ? "—" :
            $"{CoreNumber(e.HostMinMs)} – {CoreNumber(e.HostMaxMs)}";
        foreach (var c in p.Channels)
            panel.Children.Add(CoreRow(widths, [$"E{c.EmiCore}", Range(c.Idle), CoreNumber(c.Idle.DeviceMs),
                Range(c.Work), CoreNumber(c.Work.DeviceMs)], c.Idle.Reason == null && c.Work.Reason == null ? Blue : Thermal));
        panel.Children.Add(Note("计量要求设备时长与主机范围相差最多 1 ms，工作窗包围任务且单侧额外时长不超过 10 ms。投票另查设备时长与主机调用结束间隔，容差 5%，六通道都通过才比较增量。"));
        return Card(panel);
    }

    private Border CoreEmiEvidence(CorePulse raw)
    {
        var panel = Column(Heading("EMI 累计原码", "设备号与通道号仅在本会话有效"));
        AutomationProperties.SetAutomationId(panel, "CoreEmiRaw");
        double[] widths = [-75, 2, 1.8, 1.8];
        void Add(string label, EmiFrame frame)
        {
            panel.Children.Add(CoreRow(widths, [label, $"通道名    /    轮 {frame.Sequence}", "能量 pWh", "时间 100 ns"], heading: true));
            if (frame.Reason != null) panel.Children.Add(Note(frame.Reason));
            foreach (var r in frame.Readings)
            {
                var row = CoreRow(widths, [$"{r.Device} / {r.Channel}", r.Name.Length > 0 ? r.Name : "—",
                    r.EnergyPWh?.ToString() ?? "—", r.Time100ns?.ToString() ?? "—"], Blue);
                var labelCell = (TextBlock)((Grid)row.Child).Children[0];
                labelCell.ToolTip = $"设备 {r.Device}    通道 {r.Channel}    EMI v{r.Version}    {r.Oem} {r.Model}    修订 {r.Revision}\n" +
                    $"QPC    {r.StartQpc} – {r.EndQpc}";
                panel.Children.Add(row);
                if (r.Reason != null) panel.Children.Add(Note(r.Reason));
            }
        }
        Add("空闲前", raw.Idle);
        Add("工作前", raw.Before);
        Add("工作后", raw.After);
        panel.Children.Add(Note("悬停在设备号上查看来源与主机时标。通道由名称识别，封装与核心能量不可相加。"));
        return Card(panel);
    }

    private Border CoreWorkerEvidence(CorePulse raw, Observation p, long frequency)
    {
        var panel = Column(Heading("工作线程与计数", $"QPC    {frequency} Hz    /    整窗 {p.Clock.WindowMs:0.000} ms"));
        double[] widths = [-85, 1, 1, 1];
        panel.Children.Add(CoreRow(widths, ["计数", "起点", "终点", "增量"], heading: true));
        void Counter(string name, ulong? start, ulong? end, ulong? delta) =>
            panel.Children.Add(CoreRow(widths, [name, start?.ToString() ?? "—", end?.ToString() ?? "—", delta?.ToString() ?? "—"], Cyan));
        Counter("APERF", raw.Begin.Aperf, raw.Finish.Aperf, p.Clock.DeltaAperf);
        Counter("MPERF", raw.Begin.Mperf, raw.Finish.Mperf, p.Clock.DeltaMperf);
        if (p.Clock.Reason != null) panel.Children.Add(Note(p.Clock.Reason));
        panel.Children.Add(Note($"APERF 时标    {p.Clock.Start} – {p.Clock.Stop}    ·    工作时标    {p.Start} – {p.Stop}"));
        panel.Children.Add(Note($"低位请求    {raw.Low.Start} – {raw.Low.End}    ·    高位请求    {raw.High.Start} – {raw.High.End}"));
        panel.Children.Add(Note($"工作 {p.WorkMs:0.000} ms    ·    迭代 {p.Iterations} 次    ·    整数末值 0x{raw.Checksum:X8}    ·    吞吐 {CoreNumber(p.MillionIterationsPerSecond)} 百万次/秒"));
        return Card(panel);
    }
}
