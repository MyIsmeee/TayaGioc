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
        if (e.Args is ["--cpu-worker"])
        {
            Shutdown(SensorWorker.Run());
            return;
        }
        var verify = e.Args.Contains("--verify");
        try
        {
            if (verify) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var window = new MainWindow();
            if (verify)
            {
                var index = Array.IndexOf(e.Args, "--verify");
                var folder = e.Args.ElementAtOrDefault(index + 1);
                await VerifyAsync(window, folder, e.Args.Contains("--minute") ? 60 : 4);
                Shutdown(0);
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow = window;
            window.Show();
            if (e.Args.Contains("--sample")) window.LoadSample();
            else await window.LoadLiveAsync();
        }
        catch (Exception ex)
        {
            if (verify) Console.Error.WriteLine(ex);
            else MessageBox.Show(ex.Message, "TayaGioc", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    // Render without showing a window. Safe in a non-interactive SSH session.
    private static async Task VerifyAsync(MainWindow window, string? folder, int samples)
    {
        if (folder != null) Directory.CreateDirectory(folder);
        window.LoadSample();
        for (int page = 0; page < Desktop.MainWindow.PageCount; page++) Render(window, page, folder, $"sample-{page}");
        window.LoadTimingText("MCLK=2400\nUCLK 2400\nFCLK: 2000\ntCL=40\ntRFC=500");
        window.LoadComparisonText("MCLK=2600\ntCL=42\ntRRD_S=6\ntRFC=520");
        try
        {
            window.LoadComparisonText("tCL=40\ntcl=36");
            throw new InvalidOperationException("Duplicate timings were accepted.");
        }
        catch (InvalidDataException) { }
        Render(window, 2, folder, "timings");
        if (!window.NoLiveData) throw new InvalidOperationException("Sample mode started live monitoring.");
        await window.LoadLiveAsync(throwOnError: true);
        for (int i = 0; i < samples; i++)
        {
            await Task.Delay(1050);
            window.SampleNow();
        }
        var machine = window.Current ?? throw new InvalidOperationException("No live snapshot.");
        if (machine.PhysicalCores == 0 || machine.Cores.Count != machine.PhysicalCores ||
            machine.Dimms.Count == 0 || !window.HasLoad)
            throw new InvalidDataException("Live topology, DIMMs or load metrics unavailable. " +
                string.Join(", ", machine.Warnings));
        var roundtrip = SnapshotCodec.Parse(SnapshotCodec.Serialize(machine));
        if (roundtrip.CpuName != machine.CpuName || roundtrip.Dimms.Count != machine.Dimms.Count)
            throw new InvalidDataException("Snapshot round trip failed.");
        await window.ReadEvents(1);
        await window.ReadEvents(30);
        await window.ReadEvents(7);
        for (int page = 0; page < Desktop.MainWindow.PageCount; page++) Render(window, page, folder, $"live-{page}");
        for (int group = 1; group <= 3; group++)
        {
            window.SelectStatGroup(group);
            Render(window, 4, folder, $"stats-{group}");
        }
        var loadOk = window.HasLoad;
        var monitoring = window.CheckMonitoring(folder);
        window.LoadSample();
        if (window.HasLoad || !window.NoLiveData) throw new InvalidDataException("Live data leaked into sample mode.");
        var report = JsonSerializer.Serialize(new
        {
            machine.CpuName, machine.PhysicalCores, machine.LogicalCount,
            Dimms = machine.Dimms.Count, machine.PowerPlans,
            PagesRendered = 2 * Desktop.MainWindow.PageCount + 4, LiveMetrics = loadOk, machine.Warnings, monitoring
        });
        if (folder != null) File.WriteAllText(Path.Combine(folder, "verification.json"), report);
        Console.WriteLine(report);
    }

    private static void Render(MainWindow window, int page, string? folder, string name)
    {
        window.Navigate(page);
        var root = window.FrameRoot;
        var size = new Size(1210, 808);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        if (folder is null) return;
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }
}
