using System.Windows;
using System.Windows.Controls;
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

    private static Button SmallButton(string text, bool selected = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 0, 10, 0), Height = 31 };
        if (selected)
        {
            button.Background = Paint("#193834");
            button.BorderBrush = Paint("#275149");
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
        Background = Paint("#111924"), BorderBrush = Paint("#344257"), BorderThickness = new Thickness(1)
    };

    internal void SelectStatGroup(int group)
    {
        _statGroup = group;
        _statOffset = 0;
        Navigate(4);
    }

    internal void SetInterval(int seconds)
    {
        if (seconds is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(seconds));
        _intervalMs = seconds * 1000;
        _timer.Interval = TimeSpan.FromSeconds(seconds);
        foreach (var plot in new[] { _cpuChart, _memoryChart, _gpuChart, _vramChart }) plot.IntervalMs = _intervalMs;
        Status.Text = MonitorStatus();
        Navigate(4);
    }

    internal void ChangeWindow(int seconds)
    {
        _history!.SetWindow(seconds);
        _windowSeconds = seconds;
        _replay?.Seek(_replay.Position);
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
            else { custom.Foreground = Paint("#FFC27B"); custom.SelectAll(); }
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
        else Label("       播放速度    1 帧 / 秒");
        var count = Live(() => $"{history.Count} 帧    ·    双击查看曲线", 12, Muted);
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
        field.Margin = new Thickness(5, 0, 0, 0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        if (IsLive)
        {
            var log = SmallButton(_log == null ? "连续记录" : "停止记录", _log != null);
            log.ToolTip = "从当前帧起写入新 CSV，刷新配置或切换数据源时自动停止。";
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
        Section(Line((filters, 0), (field, 1), (actions, 0)));
        if (_replay != null) Section(ReplayControls(_replay));
        Section(SamplingControls(history));

        var table = Column();
        var card = Card(table);
        card.Padding = new Thickness(12, 6, 16, 8);
        Section(card);
        var refreshRows = new List<Action<IReadOnlyList<MetricStatistic>>>();
        void Refresh() { var stats = history.Statistics(); foreach (var update in refreshRows) update(stats); }
        _updates.Add(Refresh);

        Grid Cells(UIElement star, UIElement name, UIElement source, params TextBlock[] values)
        {
            foreach (var value in values) value.HorizontalAlignment = HorizontalAlignment.Right;
            return Line((star, -29), (name, 2.25), (source, 1), (values[0], 1.35), (values[1], 1.3),
                (values[2], 1.3), (values[3], 1.3), (values[4], .54));
        }

        void BuildRows()
        {
            refreshRows.Clear();
            table.Children.Clear();
            var header = Cells(new Border(), Caption("传感器"), Caption("来源"), Caption("当前值"),
                Caption("最小值"), Caption("最大值"), Caption("平均值"), Caption("样本"));
            header.Height = 32;
            table.Children.Add(header);
            var stats = history.Statistics();
            var indices = Enumerable.Range(0, stats.Count).Where(i => IncludeMetric(stats[i]))
                .OrderBy(i => stats[i].Info.Group).ToArray();
            const int pageSize = 60;
            if (_statOffset >= indices.Length) _statOffset = 0;
            foreach (int index in indices.Skip(_statOffset).Take(pageSize))
            {
                var metric = stats[index];
                var source = metric.Info;
                var star = SmallButton("");
                star.FontFamily = new FontFamily("Segoe UI Symbol");
                star.FontSize = 17;
                star.Padding = new Thickness(0);
                star.Width = 24;
                star.Height = 25;
                star.Background = Brushes.Transparent;
                star.BorderBrush = Brushes.Transparent;
                star.HorizontalAlignment = HorizontalAlignment.Left;
                void Star()
                {
                    bool pinned = _favorites.Contains(metric.Key);
                    star.Content = pinned ? "★" : "☆";
                    star.Foreground = pinned ? Paint("#F5C67E") : Paint("#75879F");
                    star.ToolTip = pinned ? "取消收藏" : "本次运行中收藏";
                }
                Star();
                star.Click += (_, _) =>
                {
                    if (!_favorites.Add(metric.Key)) _favorites.Remove(metric.Key);
                    if (_statGroup == 4) { BuildRows(); Refresh(); }
                    else Star();
                };
                var name = Text(metric.Name, 13);
                var origin = Text(source.Source, 12, Muted);
                var current = Text("—", 13, Mint, true);
                var min = Text("—", 13, Muted);
                var max = Text("—", 13, Muted);
                var mean = Text("—", 13, Blue);
                var samples = Text("—", 13, Muted);
                var row = Row(Cells(star, name, origin, current, min, max, mean, samples), 31);
                row.Cursor = Cursors.Hand;
                row.Background = Brushes.Transparent;
                row.MouseEnter += (_, _) => row.Background = Paint("#202E3F");
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                row.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount != 2 || star.IsMouseOver) return;
                    ShowGraph(metric.Key);
                    e.Handled = true;
                };
                table.Children.Add(row);
                string Format(double? n) => Units(n, metric.Unit, metric.Decimals);
                string detail = $"{metric.Name}   /   {metric.Key}\n{source.Detail}";
                refreshRows.Add(collection =>
                {
                    var s = collection[index];
                    current.Text = Format(s.Current);
                    min.Text = Format(s.Minimum);
                    max.Text = Format(s.Maximum);
                    mean.Text = Format(s.Average);
                    samples.Text = s.Samples.ToString();
                    row.ToolTip = s.Current != null ? detail : detail + "\n" + MissingReason(s);
                });
            }
            if (indices.Length == 0)
            {
                var note = Note(_statGroup == 4 && _favorites.Count == 0 ? "点击传感器左侧的星标，将它加入本次收藏。" : "当前分组没有匹配项，试试「全部」或清空搜索。");
                note.Margin = new Thickness(29, 22, 0, 28);
                table.Children.Add(note);
            }
            if (indices.Length > pageSize)
            {
                var prev = SmallButton("上一页");
                var next = SmallButton("下一页");
                prev.IsEnabled = _statOffset > 0;
                next.IsEnabled = _statOffset + pageSize < indices.Length;
                prev.Click += (_, _) => { _statOffset -= pageSize; Navigate(4); };
                next.Click += (_, _) => { _statOffset += pageSize; Navigate(4); };
                table.Children.Add(Line((Caption($"第 {_statOffset / pageSize + 1} 页    ·    共 {indices.Length} 项"), 1),
                    (prev, 0), (new Border(), -8), (next, 0)));
            }
        }
        BuildRows();
        search.KeyDown += (_, e) => { if (e.Key == Key.Escape) search.Clear(); };
        search.TextChanged += (_, _) =>
        {
            _query = search.Text;
            hint.Visibility = _query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _statOffset = 0;
            BuildRows();
            Refresh();
        };
        Section(Note(_statGroup == 1 ? "PDH 按 Windows 索引统计，LHM 使用独立编号。映射依据见「处理器核心」。" :
            "平均值仅统计有效样本。悬停查看读数来源与缺测原因，双击任意一行打开独立曲线。"));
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
