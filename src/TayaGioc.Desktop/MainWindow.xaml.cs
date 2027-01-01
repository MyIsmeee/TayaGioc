using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class MainWindow : Window
{
    private enum DataMode { Live, Sample, File, Replay, Experiment, CoreTrial }
    private static readonly string[] Titles = ["硬件总览", "处理器核心", "内存信息", "显卡监测", "传感器统计", "硬件错误", "系统与主板", "Windows 手动优化"];
    internal static int PageCount => Titles.Length;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private LoadSampler _sampler = new();
    private readonly LoadTrace _cpuChart = new(Cyan);
    private readonly LoadTrace _memoryChart = new(Violet);
    private readonly TextBlock _cpuValue = ValueLabel();
    private readonly TextBlock _memoryValue = ValueLabel();
    private readonly List<Button> _tabs = [];
    private readonly List<Button> _sources = [];
    private int _page;
    private DataMode _mode;
    private bool _reading;
    internal Snapshot? Current { get; private set; }
    internal bool HasLoad { get; private set; }

    public MainWindow() : this(false) { }

    internal MainWindow(bool verifying)
    {
        _verifying = verifying;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        string[] labels = ["总览", "处理器", "内存", "显卡", "传感器", "硬件错误", "系统", "优化"];
        for (int i = 0; i < Titles.Length; i++)
        {
            int index = i;
            var tab = new Button { Content = labels[i], Style = (Style)FindResource("PageTab"), ToolTip = Titles[i] };
            tab.Click += (_, _) => { _focusNetwork = false; Navigate(index); };
            Navigation.Children.Add(tab);
            _tabs.Add(tab);
        }
        VersionLabel.Text = "v" + typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        AppearanceButton.Content = LabelWithIcon("\uE790", "外观");
        _sources.Add(AddLink(Sources, "\uE895", "检测本机", async () => await LoadLiveAsync()));
        _sources.Add(AddLink(Sources, "\uE8B7", "内置样本", LoadSample));
        _sources.Add(AddLink(Sources, "\uE8E5", "打开快照", Import));
        _sources.Add(AddLink(Sources, "\uE916", "回放 CSV", ImportCsv));
        _sources.Add(AddLink(Sources, "\uE9D9", "供电实验", () =>
        {
            if (_experiment == null) _ = LoadExperimentAsync(null);
            else ImportExperiment();
        }));
        AddExperimentTabs();
        AddCoreTabs();
        _playback.Tick += (_, _) => AdvanceReplay();
        Closing += FlushBeforeClose;
        Reload.Content = LabelWithIcon("\uE72C", "刷新");
        Csv.Content = LabelWithIcon("\uE896", "导出 CSV");
        Save.Content = LabelWithIcon("\uE74E", "导出快照");
        Save.ToolTip = "仅导出硬件快照。Windows 优化原值请用「保存备份」。";
        Save.IsEnabled = false;
        _timer.Tick += (_, _) => SampleNow();
        Closed += (_, _) =>
        {
            if (!_verifying) SystemEvents.UserPreferenceChanged -= PreferenceChanged;
            _timer.Stop();
            StopMonitoring();
        };
        SourceInitialized += (_, _) => ApplyTitleTheme();
        LoadPreferences();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    private Button AddLink(Panel panel, string glyph, string caption, Action action)
    {
        var button = new Button { Content = LabelWithIcon(glyph, caption), Style = (Style)FindResource("Navigation") };
        System.Windows.Automation.AutomationProperties.SetName(button, caption);
        button.Click += (_, _) => action();
        panel.Children.Add(button);
        return button;
    }

    private static StackPanel LabelWithIcon(string icon, string caption)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Style = null, Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Style = null, Text = caption, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static void SelectLink(List<Button> buttons, int index)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            var selected = i == index;
            buttons[i].Background = selected ? Selected : Brushes.Transparent;
            buttons[i].Foreground = selected ? Mint : Muted;
            buttons[i].FontWeight = selected ? FontWeights.Medium : FontWeights.Normal;
        }
    }

    private void ToggleSourcesClick(object sender, RoutedEventArgs args)
    {
        Sources.Visibility = Sources.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ToggleSources.Content = Sources.Visibility == Visibility.Visible ? "收起数据来源  ▴" : "切换数据来源  ▾";
    }

    internal void Navigate(int page)
    {
        _page = page;
        if (page != 6) _focusNetwork = false;
        bool optimization = page == 7 && _mode is DataMode.Live or DataMode.Sample && Current != null &&
            _coreData == null && _experiment == null && _replay == null;
        bool showGroups = optimization && !_preferences.HideDevices;
        if (showGroups != (ToggleSources.Visibility == Visibility.Visible))
        {
            Sources.Visibility = showGroups ? Visibility.Collapsed : Visibility.Visible;
            ToggleSources.Content = "切换数据来源  ▾";
        }
        ToggleSources.Visibility = showGroups ? Visibility.Visible : Visibility.Collapsed;
        SourceHeading.Visibility = showGroups || _preferences.HideDevices ? Visibility.Collapsed : Visibility.Visible;
        OptimizationSearch.Visibility = optimization ? Visibility.Visible : Visibility.Collapsed;
        OptimizationRail.Visibility = showGroups ? Visibility.Visible : Visibility.Collapsed;
        DeviceScroll.Visibility = showGroups ? Visibility.Collapsed : Visibility.Visible;
        OptimizationBody.Visibility = optimization ? Visibility.Visible : Visibility.Collapsed;
        Scroll.Visibility = optimization ? Visibility.Collapsed : Visibility.Visible;
        if (!optimization) OptimizationBody.Content = OptimizationSearch.Content = OptimizationRail.Content = null;
        _adapterSection = null;
        if (_coreData != null)
        {
            DrawCoreTrial(_coreData);
            return;
        }
        if (_experiment != null)
        {
            DrawExperiment(_experiment);
            return;
        }
        SourceActions.Visibility = optimization ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = _replay == null ? Titles[page] : "传感器回放";
        for (int i = 0; i < _tabs.Count; i++)
        {
            bool selected = i == page;
            _tabs[i].BorderBrush = selected ? Mint : Brushes.Transparent;
            _tabs[i].Foreground = selected ? Ink : Muted;
            _tabs[i].FontWeight = selected ? FontWeights.Medium : FontWeights.Normal;
        }
        HighlightDevice();
        Scroll.ScrollToTop();
        _updates.Clear();
        Body.Children.Clear();
        if (_replay != null)
        {
            StatisticsPage();
            UpdateVisibleFields();
            return;
        }
        if (Current is not { } data)
        {
            Body.Children.Add(Text(_reading ? "正在读取本机配置…" : "可检测本机、打开快照或查看内置样本。", 15, Muted));
            return;
        }
        // Load history stays alive when moving between pages.
        Detach(_cpuChart, _memoryChart, _cpuValue, _memoryValue, _gpuChart, _vramChart, _gpuValue, _vramValue);
        switch (page)
        {
            case 0: Overview(data); break;
            case 1: CpuPage(data); break;
            case 2: MemoryPage(data); break;
            case 3: GpuPage(data); break;
            case 4: StatisticsPage(); break;
            case 5: EventsPage(); break;
            case 6: SystemPage(data); break;
            case 7:
                if (_mode == DataMode.File)
                    Section(Note("硬件快照不含 Windows 偏好。请检测本机读取当前值，或选择内置样本演练。"));
                else
                {
                    _windows ??= new WindowsPage(IsLive);
                    OptimizationSearch.Content = _windows.SearchBar;
                    OptimizationRail.Content = _windows.Sidebar;
                    _windows.UseRail(showGroups);
                    OptimizationBody.Content = _windows;
                }
                break;
        }
        UpdateVisibleFields();
    }

    private static void Detach(params FrameworkElement[] elements)
    {
        foreach (var element in elements)
            if (element.Parent is Panel parent) parent.Children.Remove(element);
    }

    internal async Task LoadLiveAsync(bool throwOnError = false)
    {
        if (_reading) return;
        _readingExperiment?.Cancel();
        _reading = true;
        Reload.IsEnabled = Save.IsEnabled = Sources.IsEnabled = false;
        Status.Text = "正在读取处理器、内存和系统配置…";
        if (Current is null && _experiment == null && _coreData == null) Navigate(_page);
        try
        {
            var snapshot = await Task.Run(MachineReader.Capture).WaitAsync(TimeSpan.FromSeconds(30));
            if (!Dispatcher.HasShutdownStarted) Display(snapshot, DataMode.Live);
        }
        catch (Exception ex) when (!throwOnError)
        {
            Warn(ex is TimeoutException ? "硬件查询超时，请稍后重试。" : $"本机检测失败 · {ex.Message}");
            Status.Text = _experiment != null || _coreData != null ? "保留离线实验" :
                Current is null ? "可查看内置样本" : "保留上次成功读取的配置";
        }
        finally
        {
            _reading = false;
            Sources.IsEnabled = true;
            Reload.IsEnabled = _replay == null && _coreData == null && _experiment == null &&
                (Current is null || _mode == DataMode.Live);
            Save.IsEnabled = Current != null;
            if (Current is null && _replay == null && _experiment == null && _coreData == null)
            { ModeText.Text = "读取失败"; Navigate(_page); }
        }
    }

    internal void LoadSample() => Display(App.Sample(), DataMode.Sample);

    private void Display(Snapshot data, DataMode mode)
    {
        SnapshotCodec.Validate(data);
        if (!CanLeaveDrafts())
        {
            if (_reading) Status.Text = "已取消切换，保留当前方案与会话";
            return;
        }
        bool live = mode == DataMode.Live;
        _timer.Stop();
        StopMonitoring();
        foreach (var tab in _tabs) tab.IsEnabled = true;
        Current = data;
        _mode = mode;
        if (live) StartMonitoring(data);
        SelectLink(_sources, (int)mode);
        UpdateRail();
        ModeText.Text = mode switch { DataMode.Live => "本机监测", DataMode.Sample => "模拟数据", _ => "本地快照" };
        Subtitle.Text = string.Join("   /   ", new[] { ShortCpu(data.CpuName), data.Board }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var when = DateTimeOffset.TryParse(data.CapturedOn, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var time)
            ? time.ToLocalTime().ToString(live ? "yyyy-MM-dd  HH:mm:ss" : "yyyy-MM-dd") : "未知";
        Stamp.Text = "配置采集   " + when;
        Save.IsEnabled = true;
        Reload.IsEnabled = live;
        Status.Text = live ? MonitorStatus() : "查看已保存的配置    ·    实时采样已暂停";
        Warn(string.Join("  ·  ", data.Warnings));
        Navigate(_page);
        if (live)
        {
            SampleNow();
            if (IsVisible) _timer.Start();
        }
    }

    internal void SampleNow()
    {
        if (Current is null || _mode != DataMode.Live) return;
        var sample = _sampler.Read();
        HasLoad = sample.CpuPercent.HasValue && sample.MemoryPercent.HasValue;
        _cpuValue.Text = Percent(sample.CpuPercent);
        _memoryValue.Text = Percent(sample.MemoryPercent);
        _cpuChart.Push(sample.CpuPercent);
        _memoryChart.Push(sample.MemoryPercent);
        CollectMetrics(sample);
    }

    private static string Percent(double? value) => value is double percent ? $"{percent:F1}%" : "—";

    private void Warn(string message)
    {
        NoticeText.Text = message;
        NoticeText.ToolTip = message;
        Notice.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadLiveAsync();

    private void Import()
    {
        var dialog = new OpenFileDialog { Filter = "硬件快照 (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Display(ReadSnapshot(dialog.FileName), DataMode.File);
        }
        catch (Exception ex) { Warn($"快照未载入 · {ex.Message}"); }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Current == null) return;
        var dialog = new SaveFileDialog { Filter = "硬件快照 (*.json)|*.json", DefaultExt = ".json",
            FileName = $"TayaGioc-{DateTime.Now:yyyyMMdd-HHmmss}.json", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, SnapshotCodec.Serialize(Current));
            Status.Text = $"已导出硬件配置    ·    {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex) { Warn($"导出失败 · {ex.Message}"); }
    }
}
