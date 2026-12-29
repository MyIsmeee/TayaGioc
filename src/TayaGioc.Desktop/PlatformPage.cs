using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private PlatformSnapshot? _platform;
    private bool _platformPending, _platformFailed;
    private bool SupportsPlatform => IsLive && Current is { PhysicalCores: 6, LogicalCount: 12 } data &&
        data.Dimms.Count > 0 && data.Dimms.All(d => d.MemoryType == 34) &&
        _cpuDetails is { Map.Length: 6 } details && details.Signature?.Matches9600X(data.CpuName) == true &&
        details.Map.All(c => c.Group == 0 && c.Die == 0 && c.AmdCore != null && c.Apic.Length == 2);

    private Dictionary<int, int> SmuSlots => _platform?.Layout != null && SupportsPlatform
        ? _platform.Layout.SlotOrder(_cpuDetails!, Current!.CpuName) : [];

    private Dictionary<int, CppcCapabilities> Cppc => _platform != null && SupportsPlatform
        ? CppcCapabilities.Map(_cpuDetails!, Current!.CpuName, _platform.ByApic) : [];

    private FrameworkElement PlatformQuery()
    {
        if (_platform != null) return Caption($"查询时间   {_platform.Time:HH:mm:ss}     ·     刷新本机后可重新读取");
        if (_platformFailed) return Note("CPU 采集通道不可用，请检查 PawnIO 或刷新本机。");
        if (_platformPending) return Caption("正在读取平台数据…");
        var button = SmallButton("读取 SMU 与 UMC");
        button.ToolTip = "本次会话读取一次 SMU 表、核心位图、CPPC 能力与两个 DDR5 通道。通过 PawnIO 选择 PCI 地址并请求遥测副本，不修改调校参数。";
        button.Click += async (_, _) => await QueryPlatformAsync();
        var tip = Caption("    PawnIO  ·  含 CPPC 能力");
        _updates.Add(() => button.IsEnabled = _sensors != null);
        return Line((button, 0), (tip, 1));
    }

    internal async Task QueryPlatformAsync()
    {
        if (!SupportsPlatform || _platformPending || _platformFailed || _platform != null || _sensors == null) return;
        int generation = _generation;
        _platformPending = true;
        RedrawPlatform();
        var result = await _sensors.QueryPlatformAsync();
        if (generation != _generation || !IsLive) return;
        _platformPending = false;
        _platformFailed = result == null;
        _platform = result;
        RedrawPlatform();
    }

    private void RedrawPlatform()
    {
        if (_page is not (1 or 2)) return;
        Navigate(_page);
        Scroll.UpdateLayout();
        ScrollToPlatform();
    }

    internal void VerifyPlatform(bool requested, string? folder)
    {
        if (!requested)
        {
            if (_platform != null || _platformPending || _platformFailed)
                throw new InvalidOperationException("Unexpected platform query.");
            return;
        }
        if (_platform is not { SmuVersion: not null, TableVersion: SmuLayout.TableVersion, Channels.Length: 2 } ||
            SmuSlots.Count != 6 || Cppc.Count != 6 || _platform.Channels.Select(c => c.Controller).Distinct().Count() != 2)
            throw new InvalidOperationException("Incomplete 9600X platform read. Check CPU identity, SMU, CPPC and both DDR5 channels. " +
                _platform?.CpuNote + _platform?.MemoryNote);
        if (ChannelFields.Length != 26 || ChannelFields.Distinct().Count() != ChannelFields.Length ||
            new ChannelReading("tCL", null, null, null).Matches || new ChannelReading("tCL", 32, null, 32).Differs ||
            !new ChannelReading("tCL", null, 32, 34).Differs || !new ChannelReading("tCL", 32, 32, 32).Matches)
            throw new InvalidOperationException("Invalid channel comparison or layout.");
        foreach (var channel in _platform.Channels)
        {
            var text = ChannelText(channel);
            if (channel.Controller is < 0 or > 1 || channel.Timings.Keys.Except(ChannelFields).Any())
                throw new InvalidOperationException("Unmapped UMC timing or controller.");
            if (folder != null)
                System.IO.File.WriteAllText(System.IO.Path.Combine(folder, $"timings-umc{channel.Controller}.txt"), text);
        }
    }

    internal void ScrollToPlatform()
    {
        var panel = _page == 2 ? ChannelPanel : Body.Children.OfType<FrameworkElement>()
            .FirstOrDefault(item => item.Name == "CpuPlatform");
        if (panel != null) Scroll.ScrollToVerticalOffset(panel.TranslatePoint(new Point(), Body).Y);
    }

    private void CpuPlatformPage(CpuDetails details)
    {
        if (!SupportsPlatform) return;
        var panel = Column(Line((Text("核心能力与槽位", 16, Ink, true), -155), (PlatformQuery(), 1)));
        if (_platform is { } snapshot)
        {
            var slots = SmuSlots;
            var caps = Cppc;
            static string Hex(uint? value) => value.HasValue ? $"0x{value:X8}" : "—";
            string mask = snapshot.Layout is { } layout ? $"0x{layout.DisabledMask:X2}" : "—";
            panel.Children.Add(Note($"SMU   {Hex(snapshot.SmuVersion)}      PM 表   {Hex(snapshot.TableVersion)}      核心禁用掩码   {mask}"));
            if (snapshot.CpuNote.Length > 0) panel.Children.Add(Note(snapshot.CpuNote));
            if (slots.Count == 0 && snapshot.Layout != null) panel.Children.Add(Note("核心标识与启用槽位无法对应。"));
            if (caps.Count == 0) panel.Children.Add(Note("未能在完整拓扑上确认 CPPC 能力与同核双线程的一致性。"));
            if (slots.Count != 0 || caps.Count != 0)
            {
                static Grid Values(bool header, params string[] values) =>
                    Line(values.Select((value, i) =>
                    {
                        var cell = Text(value, header ? 12 : 13, header ? Muted : i switch
                        {
                            0 => Mint, 2 => Blue, 3 => Cyan, _ => Ink
                        });
                        if (i > 0) cell.TextAlignment = TextAlignment.Right;
                        return ((UIElement)cell, i is 2 or 5 ? 1.3 : 1d);
                    }).ToArray());
                panel.Children.Add(Row(Values(true, "系统索引", "Core ID", "槽位 · 推导", "最高", "标称", "最低非线性", "最低"), 30));
                foreach (var core in details.Map)
                {
                    var cppc = caps.GetValueOrDefault(core.WindowsCore);
                    panel.Children.Add(Row(Values(false, core.WindowsCore.ToString(), core.AmdCore?.ToString() ?? "—",
                        slots.TryGetValue(core.WindowsCore, out var slot) ? slot.ToString() : "—",
                        cppc?.Highest.ToString() ?? "—", cppc?.Nominal.ToString() ?? "—",
                        cppc?.LowestNonlinear.ToString() ?? "—", cppc?.Lowest.ToString() ?? "—"), 29));
                }
                panel.Children.Add(Note("右侧四列为 CPPC CAP1 相对性能等级，无单位。槽位从 0 起，按启用位与 AMD Core ID 顺序推导，不能用作 BIOS 编号。"));
            }
        }
        panel.Children.Add(Note("PPT 与 TDC 的当前值和上限尚未独立核验。"));
        var card = Card(panel);
        card.Name = "CpuPlatform";
        Section(card);
    }
}
