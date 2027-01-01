using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class App : Application
{
    internal static Snapshot Sample()
    {
        using var file = Assembly.GetExecutingAssembly().GetManifestResourceStream("TayaGioc.Sample")
            ?? throw new FileNotFoundException("没有找到内置样本。");
        using var reader = new StreamReader(file);
        return SnapshotCodec.Parse(reader.ReadToEnd());
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--windows-fields" or "--windows-diff", ..])
        {
            Shutdown(await FieldCommands.RunAsync(e.Args));
            return;
        }
        if (e.Args is ["--cpu-worker"])
        {
            Shutdown(SensorWorker.Run());
            return;
        }
        if (e.Args is ["--series", ..])
        {
            // Offline batch import never creates a monitoring window or opens a device.
            Shutdown(await ExportSeriesAsync(e.Args));
            return;
        }
        if (e.Args.Any(arg => arg.StartsWith("--power", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(await PowerCommands.RunAsync(e.Args));
            return;
        }
        var comparer = StringComparer.OrdinalIgnoreCase;
        var verify = e.Args.Contains("--verify", comparer);
        try
        {
            if (verify) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var window = new MainWindow(verify);
            if (verify)
            {
                if (e.Args is ["--verify", var target, "--core-trial", ..] && e.Args.Length <= 4 &&
                    !target.StartsWith("--", StringComparison.Ordinal) &&
                    e.Args.ElementAtOrDefault(3)?.StartsWith("--", StringComparison.Ordinal) != true)
                {
                    Directory.CreateDirectory(target);
                    if (Directory.EnumerateFileSystemEntries(target).Any())
                        throw new IOException("单核验证需要新目录或空目录，避免混用报告与截图。");
                    await window.VerifyCoreAsync(e.Args.ElementAtOrDefault(3), target, (name, compact) =>
                        Draw(window.FrameRoot, compact ? new Size(910, 600) : new Size(1210, 808), target, name, createNew: true));
                    Shutdown(0);
                    return;
                }
                if (e.Args is ["--verify", var emiOutput, "--emi"] && !emiOutput.StartsWith("--", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(emiOutput);
                    await window.VerifyEnergyAsync(emiOutput, (root, name) => Draw(root, new Size(924, 350), emiOutput, name));
                    Shutdown(0);
                    return;
                }
                if (e.Args is ["--verify", var timeOutput, "--experiment", var source] &&
                    !new[] { timeOutput, source }.Any(p => p.StartsWith("--", StringComparison.Ordinal)))
                {
                    Directory.CreateDirectory(timeOutput);
                    await window.LoadExperimentAsync(source);
                    window.VerifyTimeline((name, compact) =>
                        Draw(window.FrameRoot, compact ? new Size(910, 600) : new Size(1210, 808), timeOutput, name));
                    Shutdown(0);
                    return;
                }
                if (e.Args is ["--verify", var output, "--experiment", var probe, var phase] &&
                    !new[] { output, probe, phase }.Any(p => p.StartsWith("--", StringComparison.Ordinal)))
                {
                    Directory.CreateDirectory(output);
                    await window.VerifyPhaseAsync(probe, phase, (name, compact) =>
                    {
                        var size = compact ? new Size(910, 600) : new Size(1210, 808);
                        Draw(window.FrameRoot, size, output, name);
                    });
                    Shutdown(0);
                    return;
                }
                int index = Array.FindIndex(e.Args, s => comparer.Equals(s, "--verify"));
                string? folder = e.Args.ElementAtOrDefault(index + 1);
                if (folder?.StartsWith("--", StringComparison.Ordinal) == true) folder = null;
                var options = new HashSet<string>(comparer);
                foreach (var (i, option) in e.Args.Index())
                {
                    if (i == index || (i == index + 1 && folder != null)) continue;
                    if (option.ToLowerInvariant() is not ("--sample" or "--platform" or "--minute" or "--save-snapshot")
                        || !options.Add(option))
                        throw new ArgumentException("未知或重复的验证参数，已取消验证。");
                }
                bool sampleOnly = options.Contains("--sample");
                if (sampleOnly && options.Count != 1)
                    throw new ArgumentException("离线样本验证不能与实机采集参数同时使用。");
                await VerifyAsync(window, folder, options.Contains("--minute") ? 60 : 4, options.Contains("--platform"),
                    options.Contains("--save-snapshot"), sampleOnly);
                Shutdown(0);
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow = window;
            window.Show();
            if (e.Args.Contains("--core-trial", comparer))
            {
                if (!comparer.Equals(e.Args[0], "--core-trial") || e.Args.Length > 2 ||
                    e.Args.Skip(1).Any(p => p.StartsWith("--", StringComparison.Ordinal)))
                    throw new ArgumentException("用法：--core-trial [单核实验原码.json]");
                await window.LoadCoreAsync(e.Args.ElementAtOrDefault(1));
            }
            else if (e.Args.Contains("--experiment", comparer))
            {
                if (!comparer.Equals(e.Args[0], "--experiment") || e.Args.Length > 3 ||
                    e.Args.Skip(1).Any(p => p.StartsWith("--", StringComparison.Ordinal)))
                    throw new ArgumentException("用法：--experiment [供电实验原始报告.json [相位记录.json]]");
                await window.LoadExperimentAsync(e.Args.ElementAtOrDefault(1), e.Args.ElementAtOrDefault(2));
            }
            else if (e.Args.Contains("--sample", comparer)) window.LoadSample();
            else await window.LoadLiveAsync();
        }
        catch (Exception ex)
        {
            if (verify) Console.Error.WriteLine(ex);
            else MessageBox.Show(ex.Message, "TayaGioc", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static async Task<int> ExportSeriesAsync(string[] args)
    {
        if (args.Length < 5 || args.Length > 4 + WorkloadSeries.MaxRuns)
        {
            Console.Error.WriteLine("用法：--series 记录.csv 快照.json 新摘要.json 结果1.json [结果2.json …]");
            return 2;
        }
        try
        {
            var series = await Task.Run(() => WorkloadReport.Import(WorkloadSeries.Empty,
                MetricHistory.Replay.Open(args[1]), args[2], args[4..]));
            await WorkloadReport.ExportAsync(series, args[3]);
            Console.WriteLine($"已导出 {series.Runs.Count} 次测量，其中 {series.JoulesPerUnit.Count} 次功耗完整覆盖。");
            int sparse = series.Runs.Count(r => r.SparsePower);
            if (sparse > 0) Console.WriteLine($"{sparse} 次测量的时段内功耗采样不足 2 个时刻，能耗依赖边界插值。");
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("未导出测量摘要 · " + ex.Message);
            return 1;
        }
    }

    // Render without showing a window. Safe in a non-interactive SSH session.
    private static async Task VerifyAsync(MainWindow window, string? folder, int samples, bool platform, bool saveSnapshot,
        bool sampleOnly)
    {
        if (folder != null) Directory.CreateDirectory(folder);
        int rendered = 0;
        bool hasPower = false;
        window.LoadSample();
        for (int page = 0; page < Desktop.MainWindow.PageCount; page++) Page(page, $"sample-{page}");
        await window.VerifyWindowsAsync(false, folder, (name, compact) => Page(7, name, compact: compact));
        await window.VerifyCurveAsync((name, compact) => Page(1, name, compact: compact));
        window.LoadTimingText("MCLK=2400\nUCLK 2400\nFCLK: 2000\ntCL=40\ntRFC=500");
        window.LoadComparisonText("MCLK=2600\ntCL=42\ntRRD_S=6\ntRFC=520");
        try
        {
            window.LoadComparisonText("tCL=40\ntcl=36");
            throw new InvalidOperationException("Duplicate timings were accepted.");
        }
        catch (InvalidDataException) { }
        Page(2, "timings");
        window.CompareSnapshot(Sample() with { Bios = "模拟版本 B", ActivePowerPlan = "模拟节能计划" }, "模拟对照.json");
        Page(6, "comparison");
        void SampleCard(FrameworkElement card, string name)
        {
            Draw(card, new Size(650, 430), folder, name);
            rendered++;
        }
        window.VerifyCppcCards(SampleCard);
        Draw(CurvePage.VerifyMixed(Sample()), new Size(650, 625), folder, "curve-mixed");
        rendered++;
        window.VerifyPowerSerialization();
        window.VerifyPowerCards(SampleCard);
        window.PreviewAppearance("light", true);
        window.VerifyPowerCards((card, name) => SampleCard(card, name + "-light"));
        window.PreviewAppearance("dark", false);
        await window.VerifyExperimentAsync((name, compact, bottom) => Page(0, name, compact: compact, bottom: bottom));
        if (!window.NoLiveData) throw new InvalidOperationException("Sample mode started live monitoring.");
        if (sampleOnly)
        {
            Console.WriteLine($"离线样本验证通过，已渲染 {rendered} 个状态。");
            return;
        }
        await window.LoadLiveAsync(throwOnError: true);
        window.BeginVerificationLog(folder);
        for (int i = 0; i < samples; i++)
        {
            await Task.Delay(1050);
            window.SampleNow();
        }
        await window.VerifyLogAsync(samples + 1);
        var machine = window.Current ?? throw new InvalidOperationException("No live snapshot.");
        if (machine.PhysicalCores == 0 || machine.Cores.Count != machine.PhysicalCores ||
            machine.Dimms.Count == 0 || !window.HasLoad)
            throw new InvalidDataException("Live topology, DIMMs or load metrics unavailable. " +
                string.Join(", ", machine.Warnings));
        string captured = SnapshotCodec.Serialize(machine);
        var roundtrip = SnapshotCodec.Parse(captured);
        if (roundtrip.CpuName != machine.CpuName || roundtrip.Dimms.Count != machine.Dimms.Count)
            throw new InvalidDataException("Snapshot round trip failed.");
        string? snapshotSha256 = null;
        if (saveSnapshot && folder != null)
        {
            var path = Path.Combine(folder, "snapshot.json");
            await MetricLog.ExportTextAsync(path, () => captured);
            var saved = await Task.Run(() => SnapshotCodec.Open(path));
            if (SnapshotCodec.Serialize(saved.Configuration) != captured)
                throw new InvalidDataException("配置快照与本次采集不符。");
            snapshotSha256 = saved.Sha256;
        }
        if (platform)
        {
            var path = folder == null ? null : Path.Combine(folder, "platform.json");
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException("平台结果文件已存在，请使用新目录。未发起平台查询。");
            await window.WaitForPlatformAsync();
            Page(1, "query-platform", compact: true, focus: true);
            Page(2, "query-channels", compact: true, focus: true);
            var snapshot = await window.QueryPlatformAsync().WaitAsync(TimeSpan.FromSeconds(20))
                ?? throw new InvalidDataException("未收到平台查询结果。");
            // Preserve the single response before UI and replay validation.
            if (path != null) await MetricLog.ExportTextAsync(path, () => JsonSerializer.Serialize(snapshot));
            hasPower = snapshot.Layout?.PowerCandidates != null;
        }
        await window.ReadEvents(1);
        await window.ReadEvents(30);
        await window.ReadEvents(7);
        await window.VerifyWindowsAsync(true, folder, (name, compact) => Page(7, name, compact: compact));
        for (int page = 0; page < Desktop.MainWindow.PageCount; page++) Page(page, $"live-{page}");
        foreach (int page in new[] { 2, 4 }) Page(page, $"compact-{page}", compact: true);
        foreach (int page in new[] { 1, 2, 3, 6 }) Page(page, $"details-{page}", true);
        if (platform)
        {
            Page(1, "cpu-platform", focus: true);
            Page(1, "curve-live-compact", compact: true);
            window.VerifyCurveReadback((name, compact) => Page(1, name, compact: compact));
            Page(1, "cpu-power", power: true);
            Page(2, "ddr-channels", focus: true);
            Page(1, "compact-platform", compact: true, focus: true);
            Page(1, "compact-power", compact: true, power: true);
            Page(2, "compact-channels", compact: true, focus: true);
        }
        if (window.FirmwareText() is { } text && folder != null)
            File.WriteAllText(Path.Combine(folder, "timings.txt"), text);
        if (window.ShowExpoComparison()) Page(2, "expo");
        for (int group = 1; group <= 6; group++)
        {
            window.SelectStatGroup(group);
            Page(4, $"stats-{group}");
            if (group == 3) window.VerifySensorTable();
        }
        window.SelectSensor("CpuTempC");
        Page(4, "sensor-detail");
        Page(4, "sensor-compact", compact: true);
        window.PreviewAppearance("light", false);
        if (platform)
        {
            Page(1, "light-platform", focus: true);
            Page(1, "curve-live-light");
            Page(1, "light-power", power: true);
            Page(1, "compact-light-power", compact: true, power: true);
            Page(2, "light-channels", focus: true);
        }
        Page(0, "light-overview");
        Page(0, "compact-overview", compact: true);
        Page(4, "light-sensor");
        window.PreviewAppearance("light", true, hide: true);
        Page(2, "compact-light", compact: true);
        if (platform) Page(2, "dense-channels", compact: true, focus: true);
        window.PreviewAppearance("dark", false);
        var loadOk = window.HasLoad;
        var monitoring = window.CheckMonitoring(folder);
        window.VerifyPlatform(platform, folder);
        var csv = window.VerificationCsv();
        var replay = MetricHistory.Replay.Parse(csv);
        if (replay.History.ToCsv() != csv) throw new InvalidDataException("CSV did not round trip.");
        window.SetInterval(2);
        window.ChangeWindow(300);
        window.CheckFilters();
        Page(4, "favorites");
        window.ShowReplay(replay, "TayaGioc.csv");
        window.AdvanceReplay();
        if (replay.Position != 0 || replay.History.Count != 1) throw new InvalidDataException("Replay rewind failed.");
        window.ChangeWindow(60);
        replay.Seek(replay.Count - 1);
        Page(4, "replay");
        window.JumpReplayPeak(false);
        if (replay.LoadPeakPosition is int loadIndex && loadIndex != replay.Position)
            throw new InvalidDataException("Load peak selection mismatch.");
        Page(4, "peak-load");
        window.JumpReplayPeak(true);
        if (replay.TemperaturePeakPosition is int tempIndex && tempIndex != replay.Position)
            throw new InvalidDataException("Temperature peak selection mismatch.");
        Page(4, "peak-temperature");
        Page(4, "compact-replay", compact: true);
        window.PreviewAppearance("light", false);
        Page(4, "light-replay");
        var baseline = await window.VerifyBaselineAsync(folder, (name, compact) => Page(4, name, compact: compact));
        var workloads = await window.VerifyWorkloadsAsync(folder, machine,
            (name, compact, bottom) => Page(4, name, bottom: bottom, compact: compact));
        window.SelectStatGroup(3);
        Page(4, "replay-table");
        window.VerifySensorTable();
        Page(4, "compact-table", compact: true);
        window.PreviewAppearance("dark", false);
        replay.Seek(replay.Count - 1);
        window.VerifyGraph((root, name) =>
        {
            Draw(root, new Size(720, 380), folder, name);
            rendered++;
        });
        await window.VerifyBaselineResetAsync();
        if (window.HasLoad || !window.NoLiveData) throw new InvalidDataException("Live data leaked into sample mode.");
        await window.VerifyCsvCloseAsync(folder, csv);
        var report = JsonSerializer.Serialize(new
        {
            machine.CpuName, machine.PhysicalCores, machine.LogicalCount,
            Dimms = machine.Dimms.Count, machine.PowerPlans, SnapshotSha256 = snapshotSha256,
            PagesRendered = rendered, LiveMetrics = loadOk, machine.Warnings, monitoring,
            Replay = new { replay.Count, replay.LoadPeakPosition, replay.TemperaturePeakPosition, Baseline = baseline, Workloads = workloads }
        });
        if (folder != null) File.WriteAllText(Path.Combine(folder, "verification.json"), report);
        Console.WriteLine(report);

        void Page(int page, string name, bool bottom = false, bool compact = false, bool focus = false, bool power = false)
        {
            if (power && !hasPower) return;
            window.Navigate(page);
            var root = window.FrameRoot;
            var size = compact ? new Size(910, 600) : new Size(1210, 808);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            window.Scroll.ScrollToVerticalOffset(bottom ? window.Scroll.ScrollableHeight : 0);
            root.UpdateLayout();
            if (page == 7 && window.OptimizationBody.Content is WindowsPage settings)
            {
                settings.RevealDetails();
                root.UpdateLayout();
            }
            if (focus || power)
            {
                window.ScrollToPlatform(power);
                root.UpdateLayout();
            }
            Draw(root, size, folder, name);
            rendered++;
        }
    }

    private static void Draw(FrameworkElement root, Size size, string? folder, string name, bool createNew = false)
    {
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        if (folder is null) return;
        using var stream = new FileStream(Path.Combine(folder, name + ".png"),
            createNew ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, FileShare.None);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }
}
