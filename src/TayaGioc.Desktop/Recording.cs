using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private readonly DispatcherTimer _playback = new() { Interval = TimeSpan.FromSeconds(1) };
    private MetricHistory.Replay? _replay;
    private MetricLog? _log;
    private Task _logDrain = Task.CompletedTask;
    private Task _exportDrain = Task.CompletedTask;
    private bool _closing, _closeFailed;
    private enum ReplayView { Timeline, Statistics, Comparison, Workload, Series }
    private ReplayView _replayView;

    private string MonitorStatus() => $"每 {_intervalMs / 1000} 秒采样    ·    " +
        (_log == null ? "配置按需刷新" : $"正在写入 CSV    /    {_log.Frames} 帧");

    private void StopWorkbench()
    {
        ResetExperiment();
        _playback.Stop();
        _replay = null;
        _replayView = ReplayView.Timeline;
        ResetBaseline();
        ResetWorkload();
        ResetSeries();
        _statGroup = _statOffset = 0;
        _query = "";
        foreach (var graph in _graphs.Values.ToArray()) graph.Close();
        _graphs.Clear();
        FinishLog();
    }

    private async void FlushBeforeClose(object? sender, CancelEventArgs args)
    {
        if (_closing) { args.Cancel = true; return; }
        if (IsEnabled && !CanLeaveDrafts()) { args.Cancel = true; return; }
        if (_log == null && _logDrain.IsCompleted && _exportDrain.IsCompleted) return;
        args.Cancel = true;
        _closing = true;
        _closeFailed = false;
        IsEnabled = false;
        _timer.Stop();
        _playback.Stop();
        FinishLog();
        Status.Text = "正在保存最近的采样…";
        await Task.WhenAll(_logDrain, _exportDrain);
        // Even a synchronous finish must unwind the original Closing event.
        await Dispatcher.InvokeAsync(() =>
        {
            _closing = false;
            if (!_closeFailed) { Close(); return; }
            IsEnabled = true;
            Status.Text = "保存失败，已取消关闭";
            if (IsLive && IsVisible) _timer.Start();
            Navigate(_page);
        });
    }

    private void SaveFailed(int generation, string message)
    {
        if (_closing) _closeFailed = true;
        if (generation == _generation || _closing) Warn(message);
    }

    private void RecordFrame()
    {
        if (_log == null) return;
        _log.AppendLatest();
        Status.Text = MonitorStatus();
    }

    private void FinishLog()
    {
        if (_log is not { } log) return;
        _log = null;
        _ = log.FinishAsync();
    }

    private async Task WatchLog(MetricLog log)
    {
        int generation = _generation;
        try { await log.Completion; }
        catch (Exception ex) { SaveFailed(generation, "记录已停止，文件可能不完整 · " + ex.Message); }
        if (_log == log) _log = null;
        if (generation == _generation && IsLive && !_closing)
        {
            Status.Text = MonitorStatus();
            if (_page == 4) Navigate(4);
        }
    }

    private void ToggleLog()
    {
        if (_closing || _history == null || !IsLive) return;
        if (_log != null)
        {
            FinishLog();
            Status.Text = "正在保存上次记录…";
            return;
        }
        if (!_logDrain.IsCompleted) { Status.Text = "正在保存上次记录…"; return; }
        if (_history.Count == 0) return;
        int generation = _generation;
        var dialog = new SaveFileDialog
        {
            Filter = "传感器记录 (*.csv)|*.csv", DefaultExt = ".csv",
            FileName = $"TayaGioc-log-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            Title = "新建连续记录文件", OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true || generation != _generation || _closing) return;
        if (File.Exists(dialog.FileName)) { Warn("请选择新的文件名，已有记录不会被覆盖。"); return; }
        _log = new MetricLog(dialog.FileName, _history);
        RecordFrame();
        _logDrain = WatchLog(_log);
        Navigate(4);
    }

    private async void ImportCsv()
    {
        if (_reading) return;
        var dialog = new OpenFileDialog { Filter = "TayaGioc 传感器记录 (*.csv)|*.csv", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        _readingExperiment?.Cancel();
        _reading = true;
        Sources.IsEnabled = Reload.IsEnabled = false;
        try
        {
            string path = dialog.FileName;
            var replay = await Task.Run(() => MetricHistory.Replay.Open(path));
            if (!Dispatcher.HasShutdownStarted) ShowReplay(replay, dialog.SafeFileName);
        }
        catch (Exception ex) { Warn("CSV 未载入 · " + ex.Message); }
        finally
        {
            _reading = false;
            Sources.IsEnabled = true;
            Reload.IsEnabled = IsLive || Current == null && _replay == null;
        }
    }

    internal void ShowReplay(MetricHistory.Replay replay, string name)
    {
        if (!CanLeaveDrafts()) return;
        _timer.Stop();
        StopMonitoring();
        Current = null;
        _mode = DataMode.Replay;
        _replay = replay;
        _replayName = name;
        _history = replay.History;
        _history.SetWindow(_windowSeconds);
        replay.Seek(replay.Count - 1);
        for (int i = 0; i < _tabs.Count; i++) _tabs[i].IsEnabled = i == 4;
        SelectLink(_sources, (int)_mode);
        UpdateRail();
        Reload.IsEnabled = Save.IsEnabled = false;
        Csv.IsEnabled = _exportDrain.IsCompleted;
        ModeText.Text = "离线回放";
        Subtitle.Text = $"{name}    /    {replay.Count} 帧";
        Stamp.Text = $"{replay.Start:yyyy-MM-dd HH:mm:ss}   –   {replay.End:yyyy-MM-dd HH:mm:ss}";
        Status.Text = "显示 CSV 文件中的读数    ·    本机采样已暂停";
        Warn("");
        Navigate(4);
    }

    private void SeekReplay(int position)
    {
        if (_replay == null) return;
        _replay.Seek(position);
        if (position == _replay.Count - 1) _playback.Stop();
        UpdateVisibleFields();
    }

    internal void AdvanceReplay()
    {
        if (_replay != null) SeekReplay((_replay.Position + 1) % _replay.Count);
    }

    private FrameworkElement ReplayControls(MetricHistory.Replay replay)
    {
        var play = SmallButton("播放");
        play.IsEnabled = replay.Count > 1;
        play.Click += (_, _) =>
        {
            if (_playback.IsEnabled) _playback.Stop();
            else
            {
                if (replay.Position == replay.Count - 1) SeekReplay(0);
                _playback.Start();
            }
            UpdateVisibleFields();
        };
        var slider = new Slider
        {
            Style = (Style)FindResource("PlaybackSlider"),
            Minimum = 0, Maximum = replay.Count - 1, Value = replay.Position, TickFrequency = 1,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(15, 0, 15, 0), ToolTip = "拖动定位到指定帧，播放速度为每秒一帧"
        };
        slider.ValueChanged += (_, _) =>
        {
            if ((int)slider.Value == replay.Position) return;
            _playback.Stop();
            SeekReplay((int)slider.Value);
        };
        _updates.Add(() =>
        {
            play.Content = _playback.IsEnabled ? "暂停" : "播放";
            slider.Value = replay.Position;
        });
        return Line((play, 0), (slider, 1), (Live(() =>
            $"{replay.History.LatestTime:HH:mm:ss.fff}     {replay.Position + 1} / {replay.Count}", 13, Mint), 0));
    }
}
