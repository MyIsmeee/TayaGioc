using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private readonly HashSet<string> _favorites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MetricGraph> _graphs = new(StringComparer.Ordinal);
    private int _statGroup, _statOffset, _windowSeconds = 60;
    private string _query = "";
    private string? _sensorKey;
    private bool _sensorDetailsOpen;
    private double _sensorDetailsWidth = 302;

    private static Button SmallButton(string text, bool selected = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 0, 10, 0), Height = 31 };
        if (selected)
        {
            button.Background = Selected;
            button.BorderBrush = Divider;
            button.Foreground = Mint;
        }
        return button;
    }

    private static TextBox Entry(string text, string tip, int limit) => new()
    {
        Text = text, ToolTip = tip, MaxLength = limit, VerticalContentAlignment = VerticalAlignment.Center,
        Foreground = Ink, CaretBrush = Mint, SelectionBrush = Blue, Background = Brushes.Transparent,
        FontSize = 13, BorderThickness = new Thickness(0), Padding = new Thickness(2), Height = 30
    };

    private static Border InputBox(UIElement child) => new()
    {
        Child = child, CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 0, 9, 0),
        Background = InputSurface, BorderBrush = Divider, BorderThickness = new Thickness(1)
    };

    internal void SelectStatGroup(int group)
    {
        if (_replay != null) _replayView = ReplayView.Statistics;
        _statGroup = group;
        _statOffset = 0;
        Navigate(4);
    }

    internal void SelectSensor(string key)
    {
        if (_history?.Statistics().FirstOrDefault(m => m.Key == key) is not { } metric) return;
        if (!IncludeMetric(metric))
        {
            _query = "";
            if (!IncludeMetric(metric)) _statGroup = 3;
        }
        if (_replay != null) _replayView = ReplayView.Statistics;
        _sensorKey = key;
        _sensorDetailsOpen = true;
        Navigate(4);
    }

    internal void SetInterval(int seconds)
    {
        if (seconds is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(seconds));
        _intervalMs = seconds * 1000;
        foreach (var trace in OverviewPlots())
            if (trace != _diskChart) trace.IntervalMs = _intervalMs;
        _timer.Interval = TimeSpan.FromSeconds(seconds);
        Status.Text = MonitorStatus();
        SavePreferences();
        Navigate(4);
    }

    internal void ChangeWindow(int seconds)
    {
        _history!.SetWindow(seconds);
        _windowSeconds = seconds;
        _replay?.Seek(_replay.Position);
        SavePreferences();
        Navigate(4);
    }

    private FrameworkElement SamplingControls(MetricHistory history)
    {
        var options = new StackPanel { Orientation = Orientation.Horizontal };
        void Label(string value) => options.Children.Add(Caption(value));
        void Choice(string value, bool selected, Action action)
        {
            var option = SmallButton(value, selected);
            option.Margin = new Thickness(5, 0, 0, 0);
            option.Click += (_, _) => action();
            options.Children.Add(option);
        }

        Label("统计");
        foreach (int seconds in new[] { 60, 300, 900 })
            Choice($"{seconds / 60} 分", _windowSeconds == seconds, () => ChangeWindow(seconds));
        var custom = Entry(_windowSeconds.ToString(), "输入 10 – 900 秒，按 Enter 确认。缩短窗口会移除更早的帧。", 3);
        custom.Width = 34;
        custom.TextAlignment = TextAlignment.Center;
        custom.GotKeyboardFocus += (_, _) => custom.SelectAll();
        custom.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (int.TryParse(custom.Text, out int seconds) && seconds is >= 10 and <= MetricHistory.MaxWindowSeconds)
                ChangeWindow(seconds);
            else { custom.Foreground = Thermal; custom.SelectAll(); }
        };
        custom.LostKeyboardFocus += (_, _) => { custom.Text = _windowSeconds.ToString(); custom.Foreground = Ink; };
        var box = InputBox(Line((custom, 0), (Caption("秒"), 0)));
        box.Margin = new Thickness(6, 0, 0, 0);
        options.Children.Add(box);
        if (IsLive)
        {
            Label("       采样");
            foreach (int interval in new[] { 1, 2, 3 })
                Choice($"{interval} s", _intervalMs == interval * 1000, () => SetInterval(interval));
        }
        var count = Live(() => $"{history.Count} 帧    ·    单击详情    ·    双击曲线", 12, Muted);
        count.HorizontalAlignment = HorizontalAlignment.Right;
        return Line((options, 0), (count, 1));
    }

    private bool IncludeMetric(MetricStatistic info)
    {
        bool inGroup = _statGroup switch
        {
            0 => info.Info.Overview,
            1 => info.Info.Group == MetricGroup.Core,
            2 => info.Info.Group == MetricGroup.Gpu,
            4 => _favorites.Contains(info.Key),
            5 => info.Info.Group == MetricGroup.Cpu,
            6 => info.Info.Group is MetricGroup.Network or MetricGroup.Memory,
            _ => true
        };
        return inGroup && info.Matches(_query.Trim());
    }

    private string? _verificationLog;

    internal void BeginVerificationLog(string? folder)
    {
        if (folder == null) return;
        _verificationLog = System.IO.Path.Combine(folder, $"log-{Guid.NewGuid():N}.csv");
        _log = new MetricLog(_verificationLog, _history!);
        RecordFrame();
    }

    internal async Task VerifyLogAsync(int expected)
    {
        if (_log == null || _verificationLog == null) return;
        await _log.FinishAsync();
        _log = null;
        Status.Text = MonitorStatus();
        var loaded = await Task.Run(() => MetricHistory.Replay.Open(_verificationLog));
        if (loaded.Count != expected || loaded.History.ToCsv() != VerificationCsv())
            throw new System.IO.InvalidDataException("Continuous CSV does not match live data.");
    }

    internal string VerificationCsv() => _history!.ToCsv();

    internal async Task VerifyCsvCloseAsync(string? folder, string csv)
    {
        if (folder == null) return;
        var window = new MainWindow(verifying: true);
        var replay = MetricHistory.Replay.Parse(csv);
        window.ShowReplay(replay, "TayaGioc.csv");
        var path = System.IO.Path.Combine(folder, $"export-{Guid.NewGuid():N}.csv");
        var export = MetricLog.CaptureExport(replay.History);
        // Force a failure while Closing is suspended. The user must be able
        // to see the error and choose a different destination.
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.IsEnabledChanged += (_, _) => { if (window.IsEnabled) resumed.TrySetResult(); };
        window.StartExport(path, _ => failure.Task);
        window.Close();
        failure.SetException(new System.IO.IOException("模拟写入失败"));
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (!window.Csv.IsEnabled || window._closing || !window.NoticeText.Text.Contains("模拟写入失败"))
            throw new InvalidOperationException("Failed CSV export did not cancel closing.");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.StartExport(path, async file => { await gate.Task; await export(file); });
        window.AdvanceReplay();
        window.LoadSample();
        window.Close();
        window.Close();
        if (closed.Task.IsCompleted || window.Csv.IsEnabled || !window._closing)
            throw new InvalidOperationException("Close did not wait for the pending CSV export.");
        gate.SetResult();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var saved = await Task.Run(() => MetricHistory.Replay.Open(path));
        if (saved.History.ToCsv() != csv || !window.NoLiveData)
            throw new System.IO.InvalidDataException("CSV export changed after a source switch or close.");
    }

    internal void CheckFilters()
    {
        _favorites.Add("CpuPercent");
        _favorites.Add("GpuPercent");
        _favorites.Add("ReceiveKiBps");
        _query = "%";
        SelectStatGroup(4);
        if (_history!.Statistics().Count(IncludeMetric) != 2) throw new InvalidOperationException("Sensor filters failed.");
    }

    private void StatisticsPage()
    {
        if (_history is not { } history)
        {
            Section(Note("选择「检测本机」开始采样，或用「回放 CSV」查看之前的传感器记录。配置快照不含时间序列。"));
            return;
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        if (_replay != null)
        {
            foreach (var (label, view) in new[] { ("时间轴", ReplayView.Timeline), ("统计表", ReplayView.Statistics),
                ("区间对照", ReplayView.Comparison), ("负载结果", ReplayView.Workload), ("重复测量", ReplayView.Series) })
            {
                var choice = SmallButton(label, _replayView == view);
                choice.Margin = new Thickness(actions.Children.Count == 0 ? 0 : 5, 0, 0, 0);
                choice.Click += async (_, _) => await SwitchReplayView(view);
                actions.Children.Add(choice);
            }
            if (_replayView == ReplayView.Series)
            {
                WorkloadSeriesPage(_replay, actions);
                return;
            }
            if (_replayView == ReplayView.Workload)
            {
                WorkloadPage(_replay, actions);
                return;
            }
            if (_replayView == ReplayView.Comparison)
            {
                BaselinePage(_replay, actions);
                return;
            }
            if (_replayView == ReplayView.Timeline)
            {
                Section(actions);
                Section(ReplayControls(_replay));
                Section(ReplayAnalysis(_replay));
                return;
            }
        }

        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (id, name) in new[] { (0, "总览"), (5, "CPU"), (1, "分核"), (2, "显卡"), (6, "系统"), (3, "全部"), (4, "收藏") })
        {
            var option = SmallButton(name, _statGroup == id);
            option.Margin = new Thickness(0, 0, 5, 0);
            option.Click += (_, _) => SelectStatGroup(id);
            filters.Children.Add(option);
        }

        var search = Entry(_query, "在当前分组中按名称、来源、单位或 CSV 列名搜索，Esc 清空", 60);
        var hint = Caption("搜索传感器");
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(4, 0, 0, 0);
        hint.Visibility = _query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var input = new Grid();
        input.Children.Add(hint);
        input.Children.Add(search);
        var lens = new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 13, Foreground = Muted, Margin = new Thickness(0, 0, 4, 0) };
        var field = InputBox(Line((lens, 0), (input, 1)));
        field.MaxWidth = 250;
        field.Margin = new Thickness(5, 0, 6, 0);
        if (IsLive)
        {
            var log = SmallButton(_log == null ? "连续记录" : "停止记录", _log != null);
            log.ToolTip = "首帧到达后可从当前帧起写入新 CSV，刷新配置或切换数据源时自动停止。";
            _updates.Add(() => log.IsEnabled = _log != null || history.Count > 0);
            log.Click += (_, _) => ToggleLog();
            var reset = SmallButton("重置");
            reset.ToolTip = "清除本次统计和趋势图，连续记录不受影响。";
            reset.Click += (_, _) =>
            {
                history.Reset();
                ResetPlots();
                Csv.IsEnabled = false;
                UpdateVisibleFields();
            };
            foreach (var b in new[] { log, reset })
            {
                b.Margin = new Thickness(8, 0, 0, 0);
                actions.Children.Add(b);
            }
        }
        // The outer page is a StackPanel measured with infinite height. Give the
        // list a finite viewport so only its on-screen item containers are created.
        var viewport = new DockPanel { MinHeight = 270 };
        viewport.SetBinding(HeightProperty, new Binding(nameof(ActualHeight)) { Source = Scroll });
        void Toolbar(FrameworkElement controls)
        {
            controls.Margin = new Thickness(0, 0, 0, Compact ? 7 : 12);
            DockPanel.SetDock(controls, Dock.Top);
            viewport.Children.Add(controls);
        }
        if (_replay != null)
        {
            Toolbar(actions);
            Toolbar(Line((filters, 0), (field, 1)));
        }
        else Toolbar(Line((filters, 0), (field, 1), (actions, 0)));
        if (_replay != null) Toolbar(ReplayControls(_replay));
        Toolbar(SamplingControls(history));
        var tableView = new SensorTableView(this, history);
        viewport.Children.Add(tableView);
        _updates.Add(tableView.Refresh);
        search.KeyDown += (_, e) => { if (e.Key == Key.Escape) search.Clear(); };
        search.TextChanged += (_, _) =>
        {
            _query = search.Text;
            hint.Visibility = _query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _statOffset = 0;
            tableView.Filter();
        };
        Section(viewport);
    }

    private string MissingReason(MetricStatistic metric)
    {
        if (!IsLive) return "文件的这一帧没有有效读数。";
        if (_history?.Count == 0) return "等待采样。";
        if (metric.Key == "TachometerRpm" && _gpu?.TachometerNote is { Length: > 0 } note) return note;
        return metric.Info.Group switch
        {
            MetricGroup.Gpu => _gpu?.Note is { Length: > 0 } gpu ? gpu : "驱动未返回此项有效读数，或设备未提供此通道。",
            MetricGroup.Network => "未连接、采样不足或网卡计数器中断。",
            MetricGroup.Cpu or MetricGroup.Core when metric.Info.Source.StartsWith("LHM") =>
                _cpu.Note.Length > 0 ? _cpu.Note : "处理器提供方未返回完整有效的读数。",
            _ => "Windows 尚未返回此项有效读数。"
        };
    }
}
