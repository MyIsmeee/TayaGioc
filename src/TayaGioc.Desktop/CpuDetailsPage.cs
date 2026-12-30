using System.Windows;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private CpuDetails? _cpuDetails;

    internal async Task VerifyCurveAsync(Action<string, bool> draw)
    {
        if (!_verifying || !NoLiveData) throw new InvalidOperationException();
        Navigate(1);
        var page = _curve ?? throw new InvalidOperationException("缺少分核页面。");
        page.VerifyEditing();
        Navigate(0);
        draw("curve-edited", false);
        PreviewAppearance("light", true);
        draw("curve-compact", true);
        PreviewAppearance("dark", false);
        page.VerifyTargets();
        await page.VerifyFilesAsync(draw);
        var canceled = page.VerifyCancellationAsync();
        LoadSample();
        await canceled;
        if (ReferenceEquals(page, _curve)) throw new InvalidOperationException("切源后复用了旧页面。");
    }

    internal void VerifyCurveReadback(Action<string, bool> draw)
    {
        if (!_verifying || !IsLive || _platform?.Configuration == null) return;
        var page = _curve ?? throw new InvalidOperationException();
        page.VerifyReadback(_platform.Configuration, SmuSlots, draw);
    }

    private async Task LoadCpuDetails(Snapshot data, int generation)
    {
        CpuDetails details;
        try { details = await CpuDetailsReader.ReadAsync(data.Cores); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { details = new(null, [], [], []); }
        if (generation != _generation || !IsLive) return;
        _cpuDetails = details;
        if (_page == 1 || _page == 2 && SupportsPlatform) Navigate(_page);
    }

    private void CpuDetailsPage(Snapshot data)
    {
        if (!IsLive) return;
        Section(EnergyCard());
        var temperatures = Live(() => _cpu.CcdTemperatures.Count == 0 ? "—" :
            string.Join("     ", _cpu.CcdTemperatures.OrderBy(p => p.Key).Select(p => $"CCD {p.Key}   {Temp(p.Value)}")),
            14, Blue, true);
        temperatures.TextWrapping = TextWrapping.Wrap;
        Section(Card(Line(
            (Column(Caption("总线频率 · 估算"), Live(() => Units(_cpu.BusMHz, "MHz", 2), 17, Mint, true)), 1),
            (Column(Caption("分核功耗 · 完整合计"), Live(() => Power(_cpu.CorePowerW), 17, Mint, true)), 1),
            (Column(Caption("芯片温度 · LHM"), temperatures), 1.45))));
        if (_cpuDetails is not { } details)
        {
            Section(Note("正在读取处理器标识、缓存与逻辑处理器映射…"));
            return;
        }

        CpuPlatformPage(details);
        var signature = details.Signature;
        string identity = signature is null ? "CPUID 不可用" :
            $"{signature.Vendor}   {signature.Family:X2}h / {signature.Model:X2}h / {signature.Stepping}";
        bool known = signature?.Matches9600X(data.CpuName) == true;
        var product = known
            ? Facts("处理器规格", "AMD 产品资料", ("架构 / 代号", "Zen 5   /   Granite Ridge"),
                ("核心 / IOD", "TSMC 4 nm   /   6 nm"), ("基础 / 加速", "3.9 GHz   /   最高 5.4 GHz"),
                ("默认 TDP", "65 W"), ("Tjmax", "95 °C"))
            : Facts("处理器规格", "Windows", ("型号", data.CpuName), ("插槽", data.Socket),
                ("架构 / 工艺", "未匹配厂商规格"));
        string Cache(int level, int type)
        {
            var entries = details.Caches.Where(c => c.Level == level && c.Type == type).ToArray();
            if (entries.Length == 0) return "—";
            static string Size(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.##} MiB" : $"{bytes / 1024d:0.##} KiB";
            string total = Size(entries.Sum(c => (long)c.Bytes));
            return entries.Length > 1 && entries.All(c => c.Bytes == entries[0].Bytes)
                ? $"{entries.Length} × {Size(entries[0].Bytes)}    /    {total}" : total;
        }
        var cache = Facts("缓存与标识", "Windows · CPUID",
            ("厂商 / F·M·S", identity), ("L1 数据", Cache(1, 2)), ("L1 指令", Cache(1, 1)),
            ("L2 统一", Cache(2, 0)), ("L3 统一", Cache(3, 0)));
        Section(Pair(product, cache));
        Section(Note("进程可用指令集（节选）    " +
            (details.Extensions.Length == 0 ? "未读取" : string.Join("  ·  ", details.Extensions))));
        if (details.Map.Length > 0)
        {
            var rows = Column(Heading("逻辑处理器与 APIC", "按 Windows 线程顺序对应"));
            var order = new Dictionary<int, int>();
            _updates.Add(() => order = details.SensorOrder(data.CpuName, _cpu.Cores.Select(c => c.Number)));
            static System.Windows.Controls.Grid Labels(UIElement a, UIElement b, UIElement c, UIElement d, UIElement e, UIElement f) =>
                Line((a, 1.1), (b, 1.2), (c, 1.2), (d, 1), (e, .85), (f, 1.25));
            var header = Labels(Caption("组 / 核心索引"), Caption("逻辑处理器"), Caption("APIC ID"),
                Caption("AMD Core ID"), Caption("Die ID"), Caption("LHM 编号 · 推导"));
            header.Height = 26;
            rows.Children.Add(header);
            foreach (var core in details.Map)
            {
                var sensor = Live(() => order.TryGetValue(core.WindowsCore, out int id) ? $"#{id}" : null, 13, Blue);
                rows.Children.Add(Row(Labels(Text($"{core.Group} / {core.WindowsCore}", 13, Mint),
                    Text(string.Join("、", core.Logical), 13), Text(string.Join("、", core.Apic), 13),
                    Text(core.AmdCore?.ToString() ?? "—", 13), Text(core.Die?.ToString() ?? "—", 13), sensor), 30));
            }
            Section(Card(rows));
        }
        else Section(Note("未获得完整一致的 Windows 与 CPUID 线程映射，已隐藏 APIC 对照。"));
        Section(Note("Die ID 来自 AMD 扩展拓扑，不能直接当作温度编号。仅在 9600X 核心与传感器齐全时按 LHM 0.9.6 的顺序推导编号。横线表示缺测或无法确认。"));
        Section(Note("BIOS 编号、逐核 VID、实际供电与 BIOS 的 PBO 模式尚未核验。分核功耗合计不含其他封装单元，不能当作 PPT。"));
    }
}
