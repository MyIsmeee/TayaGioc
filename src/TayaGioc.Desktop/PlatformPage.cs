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

    private Dictionary<int, CppcThreadLimit[]> CppcMaxima => _platform != null && SupportsPlatform
        ? CppcLimits.Map(_cpuDetails!, Current!.CpuName, _platform.ByApic, _platform.Cap2ByApic) : [];

    private FrameworkElement PlatformQuery()
    {
        if (_platform != null) return Caption($"查询时间   {_platform.Time:HH:mm:ss}     ·     刷新本机后可重新读取");
        if (_platformFailed) return Note("CPU 采集通道不可用，请检查 PawnIO 或刷新本机。");
        if (_platformPending) return Caption("正在读取平台数据…");
        var button = SmallButton("读取 SMU 与 UMC");
        button.ToolTip = "本次会话读取一次 SMU 表、核心位图和两个 DDR5 通道。\n" +
            "已核对的 9600X B0 同时查询 CO、PBO 出厂限制、倍率及加速上限。\n" +
            "同时查询 CPPC CAP1 核心能力及支持的 CAP2 逐线程受限最高等级。\n" +
            "通过 PawnIO 选择 PCI 地址并请求遥测副本，不修改调校参数。";
        button.Click += async (_, _) => await QueryPlatformAsync();
        var tip = Caption("    PawnIO  ·  含 CPPC CAP1 与 CAP2");
        _updates.Add(() => button.IsEnabled = _sensors != null);
        return Line((button, 0), (tip, 1));
    }

    internal async Task WaitForPlatformAsync()
    {
        if (!_verifying || !IsLive) throw new InvalidOperationException();
        // The CPU worker starts only after memory initialization. Wait for
        // session state, never retry a platform request.
        long deadline = Environment.TickCount64 + 15000;
        while (IsLive && (_cpuDetails == null || _modules == null) && Environment.TickCount64 < deadline)
            await Task.Delay(100);
        if (!SupportsPlatform || _sensors == null)
            throw new InvalidOperationException("9600X 平台或采集进程未就绪，未发起平台查询。");
    }

    internal async Task<PlatformSnapshot?> QueryPlatformAsync(bool fromCurve = false)
    {
        if (!SupportsPlatform || _platformPending || _platformFailed || _platform != null || _sensors == null) return null;
        int generation = _generation;
        _platformPending = true;
        RedrawPlatform(fromCurve);
        var result = await _sensors.QueryPlatformAsync();
        if (generation != _generation || !IsLive) return null;
        _platformPending = false;
        _platformFailed = result == null;
        _platform = result;
        if (!_verifying) RedrawPlatform(fromCurve);
        return result;
    }

    private void RedrawPlatform(bool fromCurve)
    {
        if (_page is not (1 or 2)) return;
        Navigate(_page);
        Scroll.UpdateLayout();
        if (!fromCurve || _page != 1) ScrollToPlatform();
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
        if (_cpuDetails?.Signature?.Stepping == 0)
        {
            var power = _platform.Layout?.PowerCandidates;
            if (power == null || !power.IsComplete() || power.Cells.Any(c =>
                c.Mapping.Length == 0 || c.Candidate.Length == 0 ||
                c.Value.HasValue != string.IsNullOrWhiteSpace(c.Reason)) ||
                _platform.SmuQueryStart == null || _platform.SmuQueryEnd == null ||
                _platform.SmuQueryEnd < _platform.SmuQueryStart)
                throw new InvalidOperationException("Incomplete PM candidates, missing reason or invalid SMU query interval.");
            if (_platform.SmuVersion == SmuConfiguration.Firmware &&
                (_platform.Configuration is not { } config || !config.Matches(_platform.Layout!) ||
                config.Margins.Any(m => m.Steps.HasValue != (m.Reason == null))))
                throw new InvalidOperationException("配置读回或槽位不完整。" + _platform.ConfigurationNote);
            var maxima = CppcMaxima;
            if (maxima.Count != 6 || _cpuDetails.Map.Any(core =>
                !maxima.TryGetValue(core.WindowsCore, out var pair) ||
                !pair.Select(t => t.Apic).SequenceEqual(core.Apic) ||
                pair.Any(t => t.Maximum.HasValue != string.IsNullOrWhiteSpace(t.Reason))))
                throw new InvalidOperationException("Incomplete per-thread CAP2 result or missing reason.");
        }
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

    internal void ScrollToPlatform(bool power = false)
    {
        var panel = _page == 2 ? ChannelPanel : Body.Children.OfType<FrameworkElement>()
            .FirstOrDefault(item => item.Name == (power ? "CpuPower" : "CpuPlatform"));
        if (panel != null) Scroll.ScrollToVerticalOffset(panel.TranslatePoint(new Point(), Body).Y);
        else if (power && _verifying)
            throw new InvalidOperationException("Missing power candidate card.");
    }

    private static SmuPower? PowerFor(PlatformSnapshot? snapshot, int? stepping, int slots) =>
        stepping == 0 && slots == 6 &&
        snapshot is { TableVersion: SmuLayout.TableVersion, Layout.PowerCandidates: { } power } &&
        power.IsComplete() ? power : null;

    private void CpuPlatformPage(CpuDetails details)
    {
        if (!SupportsPlatform) return;
        var slots = SmuSlots;
        var status = PlatformQuery();
        Border? power = null;
        if (_platform is { } snapshot && PowerFor(snapshot, details.Signature?.Stepping, slots.Count) is { } fields)
        {
            var jump = SmallButton("查看供电候选");
            jump.ToolTip = "定位到本次查询的功耗与供电对照表，不重新读取硬件。";
            jump.Click += (_, _) => ScrollToPlatform(power: true);
            status = Line((status, 1), (jump, 0));
            power = PowerCard(fields, $"查询于 {snapshot.SmuQueryEnd ?? snapshot.Time:HH:mm:ss}    ·    PM 表 0x{snapshot.TableVersion:X8}");
        }
        Section(PlatformCard(details, _platform, status, slots, Cppc, CppcMaxima));
        if (power != null) Section(power);
    }

    private Border PlatformCard(CpuDetails details, PlatformSnapshot? snapshot, FrameworkElement status,
        Dictionary<int, int> slots, Dictionary<int, CppcCapabilities> caps, Dictionary<int, CppcThreadLimit[]> maxima)
    {
        var panel = Column(Line((Text("核心能力与槽位", 16, Ink, true), -155), (status, 1)));
        if (snapshot != null)
        {
            static string Hex(uint? value) => value.HasValue ? $"0x{value:X8}" : "—";
            string mask = snapshot.Layout is { } layout ? $"0x{layout.DisabledMask:X2}" : "—";
            panel.Children.Add(Note($"SMU   {Hex(snapshot.SmuVersion)}      PM 表   {Hex(snapshot.TableVersion)}      核心禁用掩码   {mask}"));
            if (snapshot.CpuNote.Length > 0) panel.Children.Add(Note(snapshot.CpuNote));
            if (slots.Count == 0 && snapshot.Layout != null) panel.Children.Add(Note("核心标识与启用槽位无法对应。"));
            if (caps.Count == 0) panel.Children.Add(Note("未能核对完整拓扑与同核双线程的 CAP1 能力，无法确认 CAP2。"));
            if (slots.Count != 0 || caps.Count != 0)
            {
                static Grid Values(bool header, params string[] values) =>
                    Line(values.Select((value, i) =>
                    {
                        var cell = Text(value, header ? 12 : 13, header ? Muted : i switch
                        {
                            0 => Mint, 2 => Blue, 3 or 7 => Cyan, _ => Ink
                        });
                        if (i > 0) cell.TextAlignment = TextAlignment.Right;
                        return ((UIElement)cell, i switch { 2 or 3 or 5 => 1.2, 4 or 6 => .75, 7 => 1.65, _ => 1d });
                    }).ToArray());
                panel.Children.Add(Row(Values(true, "系统索引", "Core ID", "槽位 · 推导", "CAP1 最高", "标称",
                    "最低非线性", "最低", "CAP2 受限最高"), 29));
                var missing = new List<string>();
                string unavailable = caps.Count == 0 ? "CAP1 能力未确认" :
                    details.Signature?.Stepping != 0 ? "当前步进尚未核验 CAP2" : "CAP2 与 APIC 映射不完整";
                foreach (var core in details.Map)
                {
                    var cppc = caps.GetValueOrDefault(core.WindowsCore);
                    var limits = maxima.GetValueOrDefault(core.WindowsCore);
                    string[] values = new string[2], lines = new string[2];
                    for (int i = 0; i < 2; i++)
                    {
                        var thread = limits?[i];
                        var reason = thread?.Reason ?? unavailable;
                        var value = thread?.Maximum?.ToString();
                        if (value == null) missing.Add(reason);
                        values[i] = value ?? "—";
                        string logical = core.Logical is { Length: 2 } ? core.Logical[i].ToString() : "—";
                        lines[i] = $"Windows 逻辑处理器 {logical}    ·    APIC {core.Apic[i]}    ·    {value ?? reason}";
                    }
                    var row = Values(false, core.WindowsCore.ToString(), core.AmdCore?.ToString() ?? "—",
                        slots.TryGetValue(core.WindowsCore, out var slot) ? slot.ToString() : "—",
                        cppc?.Highest.ToString() ?? "—", cppc?.Nominal.ToString() ?? "—",
                        cppc?.LowestNonlinear.ToString() ?? "—", cppc?.Lowest.ToString() ?? "—", string.Join(" / ", values));
                    row.Background = System.Windows.Media.Brushes.Transparent;
                    row.ToolTip = "CPPC CAP2  ·  查询时的受限最高等级\n" + string.Join("\n", lines);
                    panel.Children.Add(Row(row, Compact ? 24 : 27));
                }
                if (missing.Count > 0 && caps.Count > 0)
                    panel.Children.Add(Note(missing.Count == details.Map.Length * 2 && missing.Distinct().Count() == 1
                        ? $"受限最高等级全部缺测 · {missing[0]}" : $"CAP2 有 {missing.Count} 个线程缺测，悬停各行查看原因。"));
                panel.Children.Add(Note("CAP1 为核心能力。CAP2 显示查询时两条线程各自的上限，悬停查看逻辑处理器与 APIC。"));
                panel.Children.Add(Note("相对等级不能换算为 MHz，也不能判断是否受 PPT 或温度限制。"));
                panel.Children.Add(Note("槽位从 0 起，按启用位与 AMD Core ID 顺序推导，不能用作 BIOS 编号。"));
            }
        }
        if (snapshot == null)
            panel.Children.Add(Note("9600X B0 可在查询后核对 PPT、TDC、EDC 与 SVI3 供电候选。"));
        else if (details.Signature?.Stepping != 0)
            panel.Children.Add(Note("当前步进尚未核验功耗与供电映射。"));
        else if (PowerFor(snapshot, details.Signature.Stepping, slots.Count) == null)
            panel.Children.Add(Note("未能核对 PM 表、槽位或候选字段，已跳过供电对照。"));
        var card = Card(panel);
        card.Name = "CpuPlatform";
        return card;
    }
}
