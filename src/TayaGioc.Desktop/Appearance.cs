using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private static readonly (string Key, string Dark, string Light)[] Roles =
    [
        ("Chrome", "#111922", "#F0F5F9"), ("Backdrop", "#0E141D", "#F6F8FB"),
        ("Surface", "#171F2A", "#FFFFFF"), ("Stroke", "#2A3645", "#DAE2EC"),
        ("Ink", "#EDF3FC", "#132333"), ("Quiet", "#A2B4C9", "#526578"),
        ("Control", "#1D2938", "#FFFFFF"), ("ControlLine", "#324358", "#CAD6E2"),
        ("ScrollThumb", "#465971", "#9BADBE"), ("InputSurface", "#101822", "#F4F7FA"),
        ("Hover", "#213042", "#ECF3FA"), ("Selected", "#193C37", "#DCF4EE"),
        ("Accent", "#5FE6C1", "#007461"), ("AccentLine", "#2A6257", "#A2D9CC"),
        ("Blue", "#94B9FF", "#2F5DB4"), ("Thermal", "#FFAD77", "#AC4C12"),
        ("Violet", "#BBA2FF", "#7452BC"), ("Rose", "#F58DB8", "#B53167"),
        ("Network", "#71D69D", "#21764A"), ("Disk", "#F4BF64", "#945900"),
        ("Cyan", "#58D5EE", "#046F89"), ("AlertBg", "#382A21", "#FFF0DA")
    ];

    // One role per color keeps owned windows and live charts on the same palette.
    private static readonly Dictionary<string, SolidColorBrush> ColorsByRole =
        Roles.ToDictionary(r => r.Key, r => new SolidColorBrush((Color)ColorConverter.ConvertFromString(r.Dark)));
    private static SolidColorBrush Mint => ColorsByRole["Accent"];
    private static SolidColorBrush Blue => ColorsByRole["Blue"];
    private static SolidColorBrush Thermal => ColorsByRole["Thermal"];
    private static SolidColorBrush Violet => ColorsByRole["Violet"];
    private static SolidColorBrush Rose => ColorsByRole["Rose"];
    private static SolidColorBrush Cyan => ColorsByRole["Cyan"];
    private static SolidColorBrush NetworkTint => ColorsByRole["Network"];
    private static SolidColorBrush DiskTint => ColorsByRole["Disk"];
    private static SolidColorBrush Ink => ColorsByRole["Ink"];
    private static SolidColorBrush Muted => ColorsByRole["Quiet"];
    private static SolidColorBrush Divider => ColorsByRole["Stroke"];
    private static SolidColorBrush Surface => ColorsByRole["Surface"];
    private static SolidColorBrush Backdrop => ColorsByRole["Backdrop"];
    private static SolidColorBrush Selected => ColorsByRole["Selected"];
    private static SolidColorBrush Hover => ColorsByRole["Hover"];
    private static SolidColorBrush InputSurface => ColorsByRole["InputSurface"];

    private static Brush MetricTint(string key)
    {
        if (key.EndsWith("TempC", StringComparison.Ordinal)) return Thermal;
        if (key is "PackageWatts" or "CorePowerW" or "GpuWatts" || key.EndsWith("PowerW", StringComparison.Ordinal))
            return Blue;
        return MetricInfo.For(key).Group switch
        {
            MetricGroup.Cpu or MetricGroup.Core => Cyan,
            MetricGroup.Gpu => Rose,
            MetricGroup.Memory => Violet,
            MetricGroup.Network => NetworkTint,
            _ => Mint
        };
    }

    private readonly bool _verifying;
    private DisplayPreferences _preferences = new();
    private bool Compact => _preferences.Compact;
    private bool _light;
    private static string PreferencePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TayaGioc", "display.json");

    private void LoadPreferences()
    {
        if (!_verifying)
        {
            try { _preferences = DisplayPreferences.Read(PreferencePath); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Status.Text = "显示设置无法读取，使用默认布局。";
            }
            SystemEvents.UserPreferenceChanged += PreferenceChanged;
        }
        _favorites.UnionWith(_preferences.Favorites);
        _intervalMs = _preferences.IntervalSeconds * 1000;
        _timer.Interval = TimeSpan.FromMilliseconds(_intervalMs);
        _sensorDetailsOpen = _preferences.DetailsOpen;
        _sensorDetailsWidth = _preferences.DetailsWidth;
        _windowSeconds = _preferences.WindowSeconds;
        ApplyAppearance();
    }

    private void PreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_preferences.Theme == "system" && _light != SystemIsLight()) ApplyAppearance();
        });
    }

    private void SavePreferences()
    {
        if (_verifying) return;
        _preferences = _preferences with
        {
            IntervalSeconds = _intervalMs / 1000, WindowSeconds = _windowSeconds,
            DetailsOpen = _sensorDetailsOpen, DetailsWidth = _sensorDetailsWidth,
            Favorites = _favorites.ToArray()
        };
        try { _preferences.Write(PreferencePath); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Warn("本次设置已生效，无法保存显示偏好。"); }
    }

    private static bool SystemIsLight()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int n && n != 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    private void ApplyTitleTheme(Window? window = null)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        int enable = _light ? 0 : 1;
        var handle = new WindowInteropHelper(window ?? this).Handle;
        if (handle != 0) DwmSetWindowAttribute(handle, 20, ref enable, sizeof(int));
    }

    private void ApplyAppearance()
    {
        _light = _preferences.Theme == "light" || (_preferences.Theme == "system" && SystemIsLight());
        var resources = Application.Current.Resources;
        foreach (var (key, dark, light) in Roles)
        {
            var color = (Color)ColorConverter.ConvertFromString(_light ? light : dark);
            var brush = ColorsByRole[key];
            if (brush.IsFrozen) ColorsByRole[key] = new SolidColorBrush(color);
            else brush.Color = color;
            // WPF freezes brushes retrieved from application resources.
            // Keep the role used directly by live plots outside that dictionary.
            var resource = new SolidColorBrush(color);
            resource.Freeze();
            resources[key] = resource;
        }
        resources["CardInsets"] = Compact ? new Thickness(13, 10, 13, 10) : new Thickness(17, 14, 17, 14);
        Workspace.Margin = Compact ? new Thickness(13, 10, 13, 8) : new Thickness(20, 15, 20, 10);
        foreach (var plot in OverviewPlots())
        {
            plot.IntervalMs = plot == _diskChart ? 15000 : _intervalMs;
            plot.AnimationFps = _verifying ? 0 : _preferences.AnimationFps;
        }
        ApplyTitleTheme();
        foreach (var graph in _graphs.Values) ApplyTitleTheme(graph);
        UpdateRail();
        if (AppearanceBar.Visibility == Visibility.Visible) FillAppearanceBar();
        Navigate(_page);
    }

    private void ChangeAppearance(DisplayPreferences options)
    {
        _preferences = options;
        SavePreferences();
        ApplyAppearance();
    }

    internal void PreviewAppearance(string theme, bool compact, bool hide = false)
    {
        if (!_verifying) throw new InvalidOperationException();
        AppearanceBar.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ChangeAppearance(_preferences with { Theme = theme, Compact = compact, HideDevices = hide });
    }

    private void Rail_Click(object sender, RoutedEventArgs args) =>
        ChangeAppearance(_preferences with { HideDevices = !_preferences.HideDevices });

    private void Appearance_Click(object sender, RoutedEventArgs args)
    {
        AppearanceBar.Visibility = AppearanceBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (AppearanceBar.Visibility == Visibility.Visible) FillAppearanceBar();
    }

    private void FillAppearanceBar()
    {
        var layout = new WrapPanel();
        void Choose(string label, bool active, Func<DisplayPreferences> apply)
        {
            var button = SmallButton(label, active);
            button.Margin = new Thickness(4, 0, 0, 0);
            button.Click += (_, _) => ChangeAppearance(apply());
            layout.Children.Add(button);
        }
        void Title(string label) => layout.Children.Add(Caption(label));
        Title("主题 ");
        Choose("深色", _preferences.Theme == "dark", () => _preferences with { Theme = "dark" });
        Choose("浅色", _preferences.Theme == "light", () => _preferences with { Theme = "light" });
        Choose("跟随系统", _preferences.Theme == "system", () => _preferences with { Theme = "system" });
        Title("       密度 ");
        Choose("标准", !Compact, () => _preferences with { Compact = false });
        Choose("紧凑", Compact, () => _preferences with { Compact = true });
        Title("       实时曲线 ");
        foreach (int fps in new[] { 0, 30, 60 })
            Choose(fps == 0 ? "随采样" : $"{fps} FPS", _preferences.AnimationFps == fps, () => _preferences with { AnimationFps = fps });
        AppearanceBar.Child = layout;
    }
}
