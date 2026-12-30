using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private sealed record EnergyView(EmiFrame? Before, EmiFrame Current, EmiPower[] Rows, long Received);
    private readonly SemaphoreSlim _meterLease = new(1, 1);
    private EnergyView? _energyView;
    private string? _meterError;

    private async Task MonitorEnergy(int generation, CancellationToken token)
    {
        try { await _meterLease.WaitAsync(token); }
        catch (OperationCanceledException) { return; }
        try
        {
            await Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                using var session = new EmiSession();
                EmiFrame? previous = null;
                while (!token.IsCancellationRequested)
                {
                    var frame = session.Read(token);
                    var view = new EnergyView(previous, frame, EmiEnergy.Difference(previous, frame), Stopwatch.GetTimestamp());
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (generation == _generation && !token.IsCancellationRequested) _energyView = view;
                    });
                    if (frame.Readings.Length == 0) return;
                    previous = frame;
                    await Task.Delay(_intervalMs, token);
                }
            }, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (generation == _generation)
            {
                _energyView = null;
                _meterError = "EMI 采集已结束，重新检测可重试。";
            }
        }
        finally { _meterLease.Release(); }
    }

    private static string EnergyName(EmiPower p) => p.Package is not int id ? $"设备 {p.Reading.Device} / {p.Reading.Channel}" :
        p.Core is int core ? $"P{id}   ·   核心 {core}" : $"P{id}   ·   封装";

    private static string EnergyNumber(double? value) => value?.ToString("0.0000") ?? "—";

    private FrameworkElement EnergyTable(EmiPower[] rows, long frequency)
    {
        var table = new StackPanel();
        static Grid Cells(string[] fields, bool header, bool package = false)
        {
            double[] widths = [1.22, 1, 1, 1, 1.35, 1.36];
            return Line([.. fields.Select((s, i) =>
            {
                var t = Text(s, header ? 12 : 13, header ? Muted : i == 3 ? Blue : package ? Mint : Ink, package && !header);
                t.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
                t.ToolTip = s;
                return ((UIElement)t, widths[i]);
            })]);
        }
        var head = Cells(["EMI 通道", "设备间隔 ms", "能量差 J", "均功率 W", "主机读取 μs", "计数状态"], true);
        head.Margin = new Thickness(0, 6, 0, 6);
        table.Children.Add(head);
        foreach (var p in rows.OrderBy(p => p.Package ?? int.MaxValue).ThenBy(p => p.Core ?? -1))
        {
            var r = p.Reading;
            var row = Cells([EnergyName(p), EnergyNumber(p.Delta100ns / 10000d), EnergyNumber(p.DeltaPWh * 3.6e-9),
                EnergyNumber(p.Watts), r.EndQpc == 0 ? "—" : ((r.EndQpc - r.StartQpc) * 1e6 / frequency).ToString("0.0"),
                p.Reason ?? "有效"], false, p.Package != null && p.Core == null);
            foreach (TextBlock t in row.Children)
                t.ToolTip = $"{r.Name}    {r.Oem} {r.Model} r{r.Revision}    EMI v{r.Version}   设备 {r.Device}.{r.Channel}\n" +
                    $"{r.EnergyPWh?.ToString() ?? "—"} pWh    ·    {r.Time100ns?.ToString() ?? "—"} × 100 ns\n" +
                    $"QPC  {r.StartQpc} – {r.EndQpc}\n{p.Reason ?? "通道编号取自设备名称，不推断 APIC 或物理槽位。"}";
            table.Children.Add(Row(row, Compact ? 26 : 31));
        }
        return table;
    }

    private Border EnergyCard()
    {
        var save = SmallButton("保存两轮原码");
        var stamp = Caption("正在枚举能量计…");
        var content = new Border();
        var top = Line((Text("Windows EMI  ·  能量计", 16, Ink, true), 1), (stamp, 0), (new Border(), -14), (save, 0));
        var card = Card(Column(top, content, Note("封装包含部分子域，核心与封装不相加。EMI 通道名不代表已核实的物理核心编号。")));
        EnergyView? shown = null;
        bool wasStale = false;
        _updates.Add(() =>
        {
            var view = _energyView;
            if (view == null)
            {
                save.IsEnabled = false;
                stamp.Text = _meterError ?? "正在枚举能量计…";
                content.Child = null;
                return;
            }
            bool stale = Stopwatch.GetElapsedTime(view.Received).TotalMilliseconds > 3 * _intervalMs;
            if (shown == view && wasStale == stale) return;
            shown = view;
            wasStale = stale;
            save.IsEnabled = !stale && view.Before != null;
            stamp.Text = $"第 {view.Current.Sequence} 轮   ·   {view.Rows.Count(p => p.Watts != null)} / {view.Rows.Length} 有效";
            content.Child = view.Rows.Length == 0 ? Note(view.Current.Reason ?? "无可用通道") :
                stale ? Note("尚未取得新的能量计数，已隐藏过期读数。") : EnergyTable(view.Rows, view.Current.Frequency);
        });
        save.Click += (_, _) =>
        {
            if (shown is not { Before: not null } view || !IsLive || _closing) return;
            if (!_exportDrain.IsCompleted) { Warn("请等待文件保存完成。"); return; }
            int generation = _generation;
            var dialog = new SaveFileDialog { Filter = "EMI 计数 (*.json)|*.json", FileName = "TayaGioc-EMI.json",
                DefaultExt = ".json", OverwritePrompt = false };
            if (dialog.ShowDialog(this) != true || generation != _generation || _closing) return;
            StartExport(dialog.FileName, file => MetricLog.ExportTextAsync(file, () => JsonSerializer.Serialize(new
            {
                ReportType = "TayaGioc.EmiEnergy", SchemaVersion = 1, view.Before, view.Current, view.Rows
            }, new JsonSerializerOptions { WriteIndented = true })), "EMI 能量计数");
        };
        return card;
    }

    internal async Task VerifyEnergyAsync(string folder, Action<FrameworkElement, string> draw)
    {
        var view = await Task.Run(() =>
        {
            using var session = new EmiSession();
            var before = session.Read();
            Thread.Sleep(1050);
            var current = session.Read();
            return new EnergyView(before, current, EmiEnergy.Difference(before, current), Stopwatch.GetTimestamp());
        });
        _energyView = view;
        var card = EnergyCard();
        UpdateVisibleFields();
        draw(card, "emi-live");
        await MetricLog.ExportTextAsync(Path.Combine(folder, "emi.json"), () => JsonSerializer.Serialize(new
        {
            ReportType = "TayaGioc.EmiEnergy", SchemaVersion = 1, view.Before, view.Current, view.Rows
        }, new JsonSerializerOptions { WriteIndented = true }));
        LoadSample();
        if (_energyView != null || !NoLiveData) throw new InvalidDataException("EMI state survived a source change.");
    }
}
