using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private enum ExperimentView { Power, Difference, Exceptions, Phase, Timeline }
    private PowerTimeline? _timeline;
    private PowerExperiment? _experiment;
    private PowerPhases.Review? _phase;
    private EdcAnalysis.Review? _edc;
    private CancellationTokenSource? _readingExperiment;
    private ExperimentView _experimentView;
    private int _experimentIndex;

    private void AddExperimentTabs()
    {
        string[] titles = ["供电实验", "候选差值", "异常帧", "相位对照", "多源时间轴"];
        foreach (var (index, title) in titles.Index())
        {
            var button = new Button { Content = title, Style = (Style)FindResource("PageTab") };
            button.Click += (_, _) => SelectExperimentView((ExperimentView)index);
            ExperimentTabs.Children.Add(button);
        }
    }

    private void SelectExperimentView(ExperimentView view)
    {
        if (view == ExperimentView.Phase && _phase == null && _edc == null)
        {
            string kind = _experiment?.Probe.ExtraWords.Count > 0 ? "相位或 EDC 对照" : "相位";
            var dialog = new OpenFileDialog { Title = $"关联当前 v2 报告的{kind}记录",
                Filter = $"{kind}记录 (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) _ = LoadExperimentAsync(null, dialog.FileName);
            return;
        }
        _experimentView = view;
        Navigate(0);
    }

    private void ExperimentSample_Click(object sender, RoutedEventArgs args) => _ = LoadExperimentAsync(null);
    private void ExperimentFile_Click(object sender, RoutedEventArgs args) => ImportExperiment();

    private async void ImportExperiment()
    {
        if (_reading || _closing) return;
        var dialog = new OpenFileDialog { Filter = "供电实验原始报告 (*.json)|*.json",
            Title = "打开完整的 16 帧 PowerProbe 报告", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) await LoadExperimentAsync(dialog.FileName);
    }

    internal async Task LoadExperimentAsync(string? path, string? phasePath = null)
    {
        if (_reading || _closing) return;
        var current = path == null && phasePath != null ? _experiment : null;
        _readingExperiment?.Cancel();
        using var request = new CancellationTokenSource();
        _readingExperiment = request;
        try
        {
            var (data, phase, edc, timeline) = await Task.Run(() =>
            {
                var experiment = current ?? (path == null ? PowerExperimentSample.Create() : PowerExperiment.Open(path));
                request.Token.ThrowIfCancellationRequested();
                var attachment = phasePath == null ? null : PowerAttachment.Open(experiment.Probe, phasePath);
                return (experiment, attachment?.Phase, attachment?.Edc, PowerTimeline.Create(experiment, attachment?.Markers));
            }, request.Token);
            if (request.IsCancellationRequested || _readingExperiment != request ||
                _reading || _closing || Dispatcher.HasShutdownStarted) return;
            if (current == null && (!CanLeaveDrafts() || request.IsCancellationRequested || _readingExperiment != request)) return;
            _readingExperiment = null;
            if (current == null) ShowExperiment(data, path == null ? null : Path.GetFileName(path));
            _timeline = timeline;
            if (phase != null || edc != null)
            {
                Warn("");
                _phase = phase;
                _edc = edc;
                ((Button)ExperimentTabs.Children[(int)ExperimentView.Phase]).Content = edc == null ? "相位对照" : "EDC 对照";
                SelectExperimentView(ExperimentView.Phase);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (request.IsCancellationRequested || _closing || Dispatcher.HasShutdownStarted) return;
            if (Current == null && _replay == null && _experiment == null && _coreData == null)
            {
                ModeText.Text = "离线";
                Status.Text = "未启动本机监测";
                Navigate(0);
            }
            Warn("供电实验未载入 · " + ex.Message);
        }
        finally { if (_readingExperiment == request) _readingExperiment = null; }
    }

    private void ResetExperiment()
    {
        _readingExperiment?.Cancel();
        _readingExperiment = null;
        _experiment = null;
        _coreData = null;
        CoreTabs.Visibility = CoreActions.Visibility = Visibility.Collapsed;
        _phase = null;
        _edc = null;
        _timeline = null;
        ExperimentTabs.Visibility = ExperimentActions.Visibility = Visibility.Collapsed;
        Navigation.Visibility = SourceActions.Visibility = Visibility.Visible;
    }

    private void ShowExperiment(PowerExperiment data, string? name)
    {
        _timer.Stop();
        StopMonitoring();
        Current = null;
        _mode = DataMode.Experiment;
        _experiment = data;
        _experimentView = ExperimentView.Power;
        _experimentIndex = data.Frames.FirstOrDefault(f => f.IsException)?.Index ?? 0;
        Navigation.Visibility = SourceActions.Visibility = Visibility.Collapsed;
        ExperimentTabs.Visibility = ExperimentActions.Visibility = Visibility.Visible;
        var tab = (Button)ExperimentTabs.Children[(int)ExperimentView.Phase];
        tab.Content = "关联记录";
        tab.Visibility = name != null && data.SchemaVersion == 2 ? Visibility.Visible : Visibility.Collapsed;
        SelectLink(_sources, (int)_mode);
        Reload.IsEnabled = Save.IsEnabled = false;
        ExportAnalysis.IsEnabled = name != null;
        ExportAnalysis.ToolTip = name == null ? "模拟实验仅供预览" : "将这份原始报告的完整分析保存到新文件";
        UpdateRail();
        ModeText.Text = name == null ? "模拟数据" : "离线文件";
        Subtitle.Text = $"{name ?? "模拟阶跃"}    /    PowerProbe v{data.SchemaVersion}    /    {data.Frames.Count} 帧";
        Stamp.Text = $"首帧   {data.Frames[0].PmStart:yyyy-MM-dd  HH:mm:ss zzz}";
        Status.Text = "按原始帧索引对照    ·    候选含义与单位待核实    ·    本机采样已暂停";
        Warn("");
        Navigate(0);
    }

    private void ExportAnalysis_Click(object sender, RoutedEventArgs args)
    {
        if (_experiment is not { } data || _closing || !ExportAnalysis.IsEnabled) return;
        if (!_exportDrain.IsCompleted) { Warn("请等待文件保存完成。"); return; }
        (string type, string label, object? report) = _experimentView switch
        {
            ExperimentView.Phase when _edc != null => ("edc", "EDC 对照", _edc.Report),
            ExperimentView.Phase => ("phase", "相位分析", _phase?.Report),
            ExperimentView.Timeline => ("timeline", "多源时间轴", _timeline),
            _ => ("power", "供电分析", null)
        };
        var dialog = new SaveFileDialog { Filter = "分析报告 (*.json)|*.json", DefaultExt = ".json",
            FileName = $"TayaGioc-{type}-{data.Probe.Sha256[..10]}.json", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true || _experiment != data || _closing) return;
        Warn("");
        StartExport(dialog.FileName, file => MetricLog.ExportTextAsync(file,
            () => PowerCommands.AnalysisJson(data.Probe, report)), label);
    }

    private void ExperimentRail(PowerExperiment data)
    {
        var probe = data.Probe;
        void Add(string key, string value)
        {
            var label = Text(value, 14, Ink, true);
            label.ToolTip = value;
            if (key == "处理器") label.TextWrapping = TextWrapping.Wrap;
            label.Margin = new Thickness(0, 4, 0, 0);
            var item = Column(Caption(key), label);
            item.Margin = new Thickness(11, 5, 5, 11);
            Devices.Children.Add(item);
        }
        Add("处理器", ShortCpu(probe.CpuName));
        Add("SMU 固件", $"0x{probe.SmuVersion:X8}");
        Add("PM 表", $"0x{probe.TableVersion:X8}");
        Add("文件指纹   /   SHA-256", probe.Sha256[..16] + "…");
        Devices.Children[^1].SetValue(ToolTipProperty, probe.Sha256);
        Add("能量参考", data.SchemaVersion == 2 ? "L3 CCX  ·  分窗" : "L3 CCX  ·  整段");
    }

    internal async Task VerifyExperimentAsync(Action<string, bool, bool> render)
    {
        await LoadExperimentAsync(null);
        if (_experiment is not { } data || !NoLiveData || Current != null || ExportAnalysis.IsEnabled ||
            data.Exceptions < 2 || data.Excluded == 0 || !data.Frames[_experimentIndex].IsException)
            throw new InvalidDataException("Offline experiment initialization failed.");
        render("experiment", false, false);
        SelectExperimentView(ExperimentView.Timeline);
        render("experiment-timeline", false, false);
        int cursor = _experimentIndex;
        SelectExperimentView(ExperimentView.Difference);
        render("experiment-difference", false, false);
        PreviewAppearance("light", true);
        AppearanceBar.Visibility = Visibility.Collapsed;
        SelectExperimentView(ExperimentView.Exceptions);
        if (_experimentIndex != cursor) throw new InvalidDataException("Lost experiment selection.");
        render("experiment-exceptions", true, false);
        _experimentIndex = data.Frames.First(f => f.IsExcluded).Index;
        render("experiment-excluded", true, true);
        PreviewAppearance("dark", false);
        var pending = LoadExperimentAsync(null);
        LoadSample();
        await pending;
        if (_experiment != null || Current == null || ExperimentActions.Visibility != Visibility.Collapsed ||
            Navigation.Visibility != Visibility.Visible || !NoLiveData)
            throw new InvalidDataException("A late experiment replaced the sample.");
    }
}
