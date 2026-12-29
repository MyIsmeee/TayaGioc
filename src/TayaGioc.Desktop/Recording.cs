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
    private bool _closing, _replayTable;

    private string MonitorStatus() => $"每 {_intervalMs / 1000} 秒采样    ·    " +
        (_log == null ? "配置按需刷新" : $"正在写入 CSV    /    {_log.Frames} 帧");

    private void StopWorkbench()
    {
        _playback.Stop();
        _replay = null;
        _replayTable = false;
        _statGroup = _statOffset = 0;
        _query = "";
        foreach (var graph in _graphs.Values.ToArray()) graph.Close();
        _graphs.Clear();
        FinishLog();
    }

    private async void FlushBeforeClose(object? sender, CancelEventArgs args)
    {
        if (_log == null && _logDrain.IsCompleted) return;
        args.Cancel = true;
        if (_closing) return;
        _closing = true;
        IsEnabled = false;
        _timer.Stop();
        FinishLog();
        Status.Text = "正在保存最近的采样…";
        await _logDrain;
        await Dispatcher.InvokeAsync(Close);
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
        try { await log.Completion; }
        catch (Exception ex) { Warn("记录已停止，文件可能不完整 · " + ex.Message); }
        if (_log == log) _log = null;
        if (IsLive && !_closing)
        {
            Status.Text = MonitorStatus();
            if (_page == 4) Navigate(4);
        }
    }

    private void ToggleLog()
    {
        if (_history == null || !IsLive) return;
        if (_log != null)
        {
            FinishLog();
            Status.Text = "正在保存上次记录…";
            return;
        }
        if (!_logDrain.IsCompleted) { Status.Text = "正在保存上次记录…"; return; }
        var dialog = new SaveFileDialog
        {
            Filter = "传感器记录 (*.csv)|*.csv", DefaultExt = ".csv",
            FileName = $"TayaGioc-log-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            Title = "新建连续记录文件", OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true) return;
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
        _timer.Stop();
        StopMonitoring();
        Current = null;
        _mode = DataMode.Replay;
        _replay = replay;
        _history = replay.History;
        _history.SetWindow(_windowSeconds);
        replay.Seek(replay.Count - 1);
        for (int i = 0; i < _tabs.Count; i++) _tabs[i].IsEnabled = i == 4;
        SelectLink(_sources, (int)_mode);
        UpdateRail();
        Reload.IsEnabled = Save.IsEnabled = false;
        Csv.IsEnabled = true;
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
