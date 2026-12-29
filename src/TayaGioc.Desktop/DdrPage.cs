using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private Ddr5Spd? _importedSpd;
    private int? _expoComparison;

    internal bool ShowExpoComparison()
    {
        if (_modules?.Ddr?.Expo.Count is not > 0) return false;
        _expoComparison = 0;
        Navigate(2);
        return true;
    }

    private void DdrPage(Snapshot data)
    {
        if (_importedSpd != null || data.Dimms.Any(d => d.MemoryType == 34)) DdrProfiles();
        DdrChannelPage();
    }

    private void DdrProfiles()
    {
        var firmware = _modules?.Ddr;
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string label, Action action)
        {
            var button = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(9, 0, 9, 0) };
            button.Click += (_, _) => action();
            actions.Children.Add(button);
        }
        if (firmware != null && _importedSpd == null)
        {
            if (firmware.Timings.Count > 0 && _timingB == null && _timingA?.Firmware != true)
            {
                Add(_timingA == null ? "设为记录 A" : "设为记录 B", () =>
                {
                    var values = firmware.Timings.ToDictionary(t => t.Key, t => (decimal)t.Value);
                    if (firmware.MclkMHz is int mclk) values.Add("MCLK", mclk);
                    if (firmware.FclkMHz is int fclk) values.Add("FCLK", fclk);
                    var record = new TimingRecord("AMD_ACPI · 固件读回", values, Firmware: true);
                    if (_timingA == null) _timingA = record;
                    else _timingB = record;
                    _expoComparison = null;
                    Navigate(2);
                });
            }
            if (firmware.Timings.Count > 0) Add("导出时序", () => ExportTimings(null));
            for (int i = 0; i < firmware.Expo.Count; i++)
            {
                int slot = i;
                Add(_expoComparison == slot ? "返回时序" : $"对照 {firmware.Expo[i].Profile.Name}",
                    () => { _expoComparison = _expoComparison == slot ? null : slot; Navigate(2); });
            }
        }
        Add(_importedSpd is null ? "导入 SPD" : "替换 SPD", ImportSpd);
        if (_importedSpd != null) Add("关闭档案", () => { _importedSpd = null; Navigate(2); });
        string title = _importedSpd != null ? "DDR5 SPD  ·  外部文件" :
            firmware == null ? "DDR5 档案" : "DDR5 时序  ·  AMD_ACPI";
        var header = Line((Text(title, 16, Ink, true), 1), (actions, 0));
        header.Margin = new Thickness(0, 0, 0, 10);
        var panel = Column(header);
        if (_importedSpd is { } spd) SpdTable(panel, spd);
        else if (firmware != null)
        {
            if (_expoComparison is int slot && slot < firmware.Expo.Count)
                ExpoTable(panel, firmware, firmware.Expo[slot]);
            else FirmwareTable(panel, firmware);
            if (firmware.Note.Length > 0) panel.Children.Add(Note(firmware.Note));
        }
        else panel.Children.Add(Note(!IsLive ? "快照不含时序，可打开 DDR5 SPD 二进制文件查看档案。" :
            _modules == null ? "正在读取内存配置…" : "未获得 AM5 DDR5 的活动固件接口，可导入 SPD 文件查看档案。"));
        Section(Card(panel));
    }

    private static void FirmwareTable(StackPanel panel, DdrFirmware ddr)
    {
        Grid Values(params (string Name, string Value)[] cells)
        {
            var row = new List<(UIElement, double)>();
            foreach (var cell in cells)
            {
                var label = Text(cell.Name, 12, Muted);
                label.ToolTip = cell.Name;
                row.Add((Line((label, 1.3), (Text(cell.Value, 14, Mint, true), 1)), 1));
            }
            return Line(row.ToArray());
        }
        string Format(int? n) => n?.ToString() ?? "—";
        var strip = Values(("MCLK · MHz", Format(ddr.MclkMHz)), ("推算 MT/s", Format(ddr.DataRateMTs)),
            ("FCLK · MHz", Format(ddr.FclkMHz)), ("UCLK DIV1", Format(ddr.UclkDiv1Code)));
        strip.Height = 32;
        panel.Children.Add(strip);
        foreach (var group in ddr.Timings.Chunk(5))
        {
            var cells = group.Select(pair => (pair.Key, pair.Value.ToString())).ToList();
            while (cells.Count < 5) cells.Add(("—", "—"));
            panel.Children.Add(Row(Values(cells.ToArray()), 30));
        }
        if (ddr.RttCodes.Count > 0)
            panel.Children.Add(Row(Values(ddr.RttCodes.Select(pair => (pair.Key, pair.Value.ToString())).ToArray()), 30));
        foreach (var profile in ddr.Expo)
            panel.Children.Add(Row(Text($"{profile.Profile.Name}   ·   档案 {profile.ClockMHz * 2} MT/s   /   CL {profile.Cas}   ·   CRC 通过，启用状态未知", 13, Blue), 34));
        panel.Children.Add(Note("本表取自固件 Current，时序单位为周期。速率由 MCLK × 2 推算。UCLK DIV1 与 RTT 仅显示原始码。"));
        panel.Children.Add(Note((ddr.FclkMHz == null ? "FCLK 未报告有效枚举值。" : "") +
            "UCLK 实际频率与实时电压仍未知。下方模组速度和电压均为 SMBIOS 配置值。"));
    }

    private static void ExpoTable(StackPanel panel, DdrFirmware ddr, DdrExpo expo)
    {
        Grid Cells(string label, string cycles, string actual, string spec, string delta) =>
            Line((Text(label, 13, Muted), 1.1), (Text(cycles, 13, Mint), 1), (Text(actual, 13), 1.3),
                (Text(spec, 13, Blue), 1.4), (Text(delta, 13), 1));
        var profile = expo.Profile;
        panel.Children.Add(Note($"固件 MCLK {Units(ddr.MclkMHz, "MHz")}    /    {profile.Name} 档案 {expo.ClockMHz} MHz  ·  CL {expo.Cas}    /    CRC 通过"));
        panel.Children.Add(Row(Cells("时序", "固件周期", "换算 ns", "档案最小 ns", "差值 ns"), 32));
        void Add(string key, decimal? limit)
        {
            int? n = ddr.Timings.TryGetValue(key, out int cycles) ? cycles : null;
            decimal? ns = n * 1000m / ddr.MclkMHz;
            panel.Children.Add(Row(Cells(key == "tCL" ? "tCL / tAA" : key, n?.ToString() ?? "—",
                ns?.ToString("F3") ?? "—", limit?.ToString("F3") ?? "—",
                (ns - limit)?.ToString("+0.000;-0.000;0.000") ?? "—"), 30));
        }
        Add("tCL", profile.AaNs); Add("tRCD", profile.RcdNs); Add("tRP", profile.RpNs);
        Add("tRAS", profile.RasNs); Add("tRC", profile.RcNs); Add("tWR", profile.WrNs);
        Add("tRFC", profile.Rfc1Ns); Add("tRFC2", profile.Rfc2Ns); Add("tRFCsb", profile.RfcSbNs);
        panel.Children.Add(Note("差值 = 固件周期按 MCLK 换算的时间 − EXPO 档案最小时间。数值相近不能证明已启用该档案或系统稳定。"));
    }

    private static string TimingText(int? mclkMHz, int? fclkMHz, IReadOnlyDictionary<string, int> timings)
    {
        var values = new Dictionary<string, int>();
        if (mclkMHz is int mclk) values.Add("MCLK", mclk);
        if (fclkMHz is int fclk) values.Add("FCLK", fclk);
        foreach (var pair in timings) values.Add(pair.Key, pair.Value);
        string text = string.Join("\r\n", values.Select(p => FormattableString.Invariant($"{p.Key}={p.Value}"))) + "\r\n";
        var check = ParseTimings(text);
        if (check.Count != values.Count || values.Any(kv => check[kv.Key] != kv.Value))
            throw new InvalidDataException("时序未通过导出格式校验。");
        return text;
    }

    internal string? FirmwareText() => _modules?.Ddr is { Timings.Count: > 0 } ddr
        ? TimingText(ddr.MclkMHz, ddr.FclkMHz, ddr.Timings) : null;

    // Do not mix clocks or missing values from other sources into a UMC record.
    private static string ChannelText(DdrChannel channel) => TimingText(channel.MclkMHz, null, channel.Timings);

    private void ExportTimings(DdrChannel? channel)
    {
        string source = channel == null ? "固件" : $"UMC {channel.Controller} · P{channel.State}";
        string tag = channel == null ? "" : $"UMC{channel.Controller}-P{channel.State}-";
        var dialog = new SaveFileDialog
        {
            Title = $"导出{source}时序", Filter = "时序记录 (*.txt)|*.txt", DefaultExt = ".txt",
            FileName = $"TayaGioc-timings-{tag}{DateTime.Now:yyyyMMdd-HHmmss}.txt", OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var text = channel == null ? FirmwareText() : ChannelText(channel);
            if (text == null) return;
            File.WriteAllText(dialog.FileName, text);
            Status.Text = $"已导出{source}时钟与时序    ·    " + Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex) { Warn("时序导出失败 · " + ex.Message); }
    }

    private void ImportSpd()
    {
        var dialog = new OpenFileDialog { Title = "打开 DDR5 SPD 原始文件", Filter = "DDR5 SPD (*.bin, *.spd)|*.bin;*.spd" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var file = File.OpenRead(dialog.FileName);
            long length = file.Length;
            if (length is not (512 or 1024)) throw new InvalidDataException("只支持 512 或 1024 字节的 SPD 原始文件。");
            var buffer = new byte[length];
            try
            {
                file.ReadExactly(buffer);
                _importedSpd = Ddr5Spd.Parse(buffer);
            }
            finally { Array.Clear(buffer); }
            Navigate(2);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "SPD 导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void SpdTable(StackPanel panel, Ddr5Spd spd)
    {
        panel.Children.Add(Note($"SPD {spd.Revision}    /    基础 CRC 通过    /    PMIC 0 ID  {spd.PmicId ?? "—"}    /    DRAM ID  {spd.DramId ?? "—"}（不在 CRC 覆盖区）"));
        panel.Children.Add(Note("JEDEC 支持的 CL     " + string.Join("  ·  ", spd.Cas)));
        Grid Cells(params string[] text) => Line(text.Select((value, i) =>
            ((UIElement)Text(value, 12, i == 0 ? Mint : Ink), i == 0 ? 1.2 : 1d)).ToArray());
        panel.Children.Add(Row(Cells("档案", "tCK / ps", "tAA", "tRCD", "tRP", "tRAS", "tRC", "tWR", "tRFC1", "tRFC2", "tRFCsb"), 32));
        string Ns(decimal? value) => value?.ToString("0.###") ?? "—";
        foreach (var p in spd.Profiles)
            panel.Children.Add(Row(Cells(p.Name, p.ClockPeriodPs.ToString(), Ns(p.AaNs), Ns(p.RcdNs),
                Ns(p.RpNs), Ns(p.RasNs), Ns(p.RcNs), Ns(p.WrNs), Ns(p.Rfc1Ns), Ns(p.Rfc2Ns), Ns(p.RfcSbNs)), 30));
        panel.Children.Add(Note("仅展示文件里的时序下限。除 tCK 外单位均为 ns，横线表示未提供有效字段。档案与本机插槽或运行时序无关联。"));
        if (spd.Note != "") panel.Children.Add(Note(spd.Note));
    }
}
