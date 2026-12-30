using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

internal sealed record CoreWorkspace(CoreTrial Trial, string? Sha256, CoreMappingReport Mapping,
    SingleCoreBaseline.Report Baseline, CoreQualityReport Quality, CoreSlotReport? Slots, string? SlotReason)
{
    public static CoreWorkspace Open(string? path, CancellationToken token = default)
    {
        var file = path == null ? null : CoreTrialFile.Open(path);
        var trial = file?.Trial ?? CoreTrialSample.Create(adaptive: true);
        token.ThrowIfCancellationRequested();
        var map = CoreMapping.Analyze(trial);
        var quality = CoreQuality.Analyze(trial, out var baseline);
        token.ThrowIfCancellationRequested();
        CoreSlotReport? slots = null;
        string? reason = null;
        // A valid work record need not have the supported mask or stable EMI sources.
        try { slots = CoreSlots.Analyze(trial) with { Sha256 = file?.Sha256 }; }
        catch (InvalidDataException ex) { reason = ex.Message; }
        token.ThrowIfCancellationRequested();
        return new(trial, file?.Sha256, map, baseline, quality, slots, reason);
    }

    public object Analysis()
    {
        if (Sha256 == null) throw new InvalidOperationException("模拟实验仅供预览。");
        return new
        {
            ReportType = "TayaGioc.CoreReview", SchemaVersion = 1, SourceSha256 = Sha256,
            SourceVersion = Trial.SchemaVersion, Mapping, Baseline, Quality, Slots, SlotReason
        };
    }
}

public partial class MainWindow
{
    private CoreWorkspace? _coreData;
    private int _corePulseIndex, _coreView;

    private void AddCoreTabs()
    {
        _sources.Add(AddLink(Sources, "\uE9D2", "单核实验", () =>
        {
            if (_coreData == null) _ = LoadCoreAsync(null);
            else ImportCore();
        }));
        string[] names = ["单核矩阵", "重复与干扰", "能量与原码", "槽位对照", "基线检查"];
        foreach (var (index, name) in names.Index())
        {
            var tab = new Button { Content = name, Style = (Style)FindResource("PageTab") };
            tab.Click += (_, _) => SelectCorePulse(_corePulseIndex, index);
            CoreTabs.Children.Add(tab);
        }
    }

    private void CoreSample_Click(object sender, RoutedEventArgs args) => _ = LoadCoreAsync(null);
    private void CoreFile_Click(object sender, RoutedEventArgs args) => ImportCore();
    private void ImportCore()
    {
        if (_reading || _closing) return;
        var dialog = new OpenFileDialog { Title = "打开单核实验原码 · CoreTrial v1–v4（可能含进程名）",
            Filter = "单核实验原码 (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) _ = LoadCoreAsync(dialog.FileName);
    }

    internal async Task LoadCoreAsync(string? path)
    {
        if (_reading || _closing) return;
        _readingExperiment?.Cancel();
        using var request = new CancellationTokenSource();
        _readingExperiment = request;
        bool Obsolete() => request.IsCancellationRequested || _readingExperiment != request || _reading ||
            _closing || Dispatcher.HasShutdownStarted;
        try
        {
            var data = await Task.Run(() => CoreWorkspace.Open(path, request.Token), request.Token);
            if (Obsolete() || !CanLeaveDrafts() || Obsolete()) return;
            _readingExperiment = null;
            _timer.Stop();
            StopMonitoring();
            Current = null;
            _mode = DataMode.CoreTrial;
            _coreData = data;
            _coreView = data.Trial.SchemaVersion >= 4 ? 4 : 0;
            _slotPartition = 0;
            _slotScaled = false;
            _slotFocus = null;
            _corePulseIndex = Math.Max(0, Array.FindIndex(data.Baseline.Pulses, CoreConflict));
            Navigation.Visibility = SourceActions.Visibility = Visibility.Collapsed;
            CoreTabs.Visibility = CoreActions.Visibility = Visibility.Visible;
            SelectLink(_sources, (int)_mode);
            Csv.IsEnabled = Reload.IsEnabled = Save.IsEnabled = false;
            ExportCore.IsEnabled = path != null;
            ExportCore.ToolTip = path == null ? "模拟实验仅供预览" : "导出完整的映射、基线、质量与槽位分析";
            UpdateRail();
            ModeText.Text = path == null ? "模拟数据" : "离线文件";
            Subtitle.Text = $"{(path == null ? "模拟测量" : Path.GetFileName(path))}    /    CoreTrial v{data.Trial.SchemaVersion}    /    {data.Trial.Pulses.Length} 段";
            Stamp.Text = "本机采样已暂停";
            Status.Text = "按原始采集索引联动    ·    通道能量包含同核其他活动";
            Warn("");
            Navigate(0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Obsolete()) return;
            if (Current == null && _replay == null && _experiment == null && _coreData == null)
            {
                ModeText.Text = "离线";
                Status.Text = "未启动本机监测";
                Navigate(0);
            }
            Warn("单核实验未载入 · " + ex.Message);
        }
        finally { if (_readingExperiment == request) _readingExperiment = null; }
    }

    private void ExportCore_Click(object sender, RoutedEventArgs args)
    {
        if (_coreData is not { Sha256: { } digest } data || _closing) return;
        if (!_exportDrain.IsCompleted) { Warn("请等待文件保存完成。"); return; }
        var dialog = new SaveFileDialog { Title = "导出完整单核分析", Filter = "分析报告 (*.json)|*.json",
            DefaultExt = ".json", FileName = $"TayaGioc-core-{digest[..10]}.json", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true || !ReferenceEquals(_coreData, data) || _closing) return;
        Warn("");
        StartExport(dialog.FileName, file => MetricLog.ExportTextAsync(file, () => PowerCommands.CoreJson(data)), "单核分析");
    }

    private void SelectCorePulse(int index, int? view = null, (int Window, int Core)? focus = null)
    {
        if (_coreData == null || index < 0 || index >= _coreData.Trial.Pulses.Length) return;
        _slotFocus = focus;
        _corePulseIndex = index;
        _coreView = view ?? _coreView;
        Navigate(0);
    }

    private void DrawCoreTrial(CoreWorkspace data)
    {
        Scroll.ScrollToTop();
        Body.Children.Clear();
        _updates.Clear();
        PageTitle.Text = "单核实验";
        foreach (Button tab in CoreTabs.Children)
        {
            bool active = CoreTabs.Children.IndexOf(tab) == _coreView;
            tab.BorderBrush = active ? Mint : Brushes.Transparent;
            tab.Foreground = active ? Ink : Muted;
            tab.FontWeight = active ? FontWeights.Medium : FontWeights.Normal;
        }
        if (_coreView == 4) CoreReadinessPage(data);
        else if (_coreView == 3) CoreSlotPage(data);
        else CoreTrialPage(data, _coreView);
    }

    private void CoreRail(CoreWorkspace data)
    {
        void Item(string label, string value, Brush? color = null, string? tooltip = null)
        {
            var text = Text(value, Compact ? 13 : 15, color ?? Ink, true);
            if (label == "处理器") text.TextWrapping = TextWrapping.Wrap;
            text.ToolTip = tooltip ?? value;
            text.Margin = new Thickness(0, 4, 0, 0);
            var item = Column(Caption(label), text);
            item.Margin = new Thickness(11, Compact ? 1 : 4, 4, Compact ? 4 : 13);
            Devices.Children.Add(item);
        }
        Item("处理器", ShortCpu(data.Trial.CpuName));
        Item("工作窗低干扰", $"{data.Baseline.LowInterferencePulseCount} / {data.Trial.Pulses.Length} 段", Cyan);
        Item("双窗合格", data.Quality.IdleKnown == 0 ? "—" : $"{data.Quality.Comparable} / {data.Trial.Pulses.Length} 段",
            Mint, data.Quality.Selection);
        Item("至少两次双窗合格", data.Quality.IdleKnown == 0 ? "—" : $"{data.Quality.RepeatedProcessors} / 12 LP");
        Item("有效频率中位数", $"{CoreNumber(data.Baseline.All.EffectiveMHz.Median, "0.00")} MHz", Violet,
            "各 LP 的有效中位数等权汇总");
        if (data.Sha256 is { } hash) Item("文件指纹   /   SHA-256", hash[..14] + "…", null, hash);
    }
}
