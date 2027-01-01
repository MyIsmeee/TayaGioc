using System.IO;
using System.Windows;
using Microsoft.Win32;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private CancellationTokenSource? _pending;
    private PowerCapabilities? _powerSupport;
    private WindowsSupplement? _supplement;
    private CatalogObservations? _observations;
    private string? _archiveName;
    private bool _ended, _saving, _stale, _savedNotice;
    private static readonly SemaphoreSlim Reader = new(1, 1);

    internal void EndSession()
    {
        _ended = true;
        _pending?.Cancel();
    }

    internal bool CanLeave(Window owner)
    {
        if (_saving)
        {
            MessageBox.Show(owner, "正在保存文件，请稍后重试。", "Windows 手动优化");
            return false;
        }
        return !(_draft != null && ProfileModified || _invalid) ||
            MessageBox.Show(owner, "要放弃尚未保存的 Windows 优化方案吗？系统设置未更改。",
                "Windows 手动优化", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void Notice(string text, bool error = false)
    {
        _savedNotice = _profileNotice = false;
        Message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Message.Text = text;
        Message.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, error ? "Thermal" : "Accent");
    }

    private async void RefreshClick(object sender, RoutedEventArgs args) => await ReadAsync();

    private Task ReadAsync() => RunAsync("正在读取本次会话与用户配置…", async token =>
    {
        _stale = true;
        if (!_live) throw new InvalidOperationException("离线数据不能读取本机。");
        if (!Reader.Wait(0)) throw new InvalidOperationException("上次读取尚未完成，稍后再试。");
        var query = Task.Run(() =>
        {
            try
            {
                var preferences = WindowsPreferenceReader.Capture(token);
                var observations = new CatalogObservations(Environment.GetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT"));
                var catalog = CatalogReader.Capture(token, observations);
                token.ThrowIfCancellationRequested();
                return (preferences, catalog, PowerCapabilities.Read(), WindowsSupplement.Read(), observations);
            }
            finally { Reader.Release(); }
        });
        var (result, rules, power, supplement, observations) = await query.WaitAsync(TimeSpan.FromSeconds(10), token);
        token.ThrowIfCancellationRequested();
        new PreferenceBackup(1, PreferenceBackup.Format, result, []).Validate();
        if (_draft == null) _draft = new(result);
        else Draft.Refresh(result);
        Draft.Catalog.Refresh(rules);
        _powerSupport = power;
        _supplement = supplement;
        _observations = observations;
        _stale = false;
        Notice("");
    });

    private async void SaveClick(object sender, RoutedEventArgs args)
    {
        if (_draft == null || Draft.HasConflict || _invalid || _stale || _pending != null) return;
        int size = 0;
        await RunAsync("正在核对备份大小…", async token =>
        {
            var snapshot = Draft.Backup();
            size = await Task.Run(snapshot.MeasureBytes, token);
            token.ThrowIfCancellationRequested();
            if (size > PreferenceBackup.MaxBytes)
                Notice($"备份需要 {size:N0} 字节，超过 128 KiB。请减少目标数量后重试。", true);
            else Notice("");
        });
        if (size == 0 || size > PreferenceBackup.MaxBytes || _ended) return;
        var dialog = new SaveFileDialog
        {
            Title = $"保存原值与目标到新文件  ·  {size:N0} 字节", Filter = "Windows 优化备份 (*.winplan.json)|*.winplan.json",
            DefaultExt = ".winplan.json", OverwritePrompt = false,
            FileName = $"Windows-{(_live ? "" : "模拟-")}{DateTime.Now:yyyyMMdd-HHmmss}.winplan.json"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            string path = dialog.FileName;
            if (!path.EndsWith(".winplan.json", StringComparison.OrdinalIgnoreCase)) path += ".winplan.json";
            await SaveAsync(path);
        }
    }

    private async void OpenClick(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开备份进行恢复核对", Filter = "Windows 优化备份 (*.winplan.json)|*.winplan.json|JSON 文件 (*.json)|*.json"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await OpenAsync(dialog.FileName);
    }

    private Task SaveAsync(string path) => RunAsync("正在保存原值与目标…", async token =>
    {
        if (_stale) throw new InvalidDataException("请先重新读取设置。");
        var backup = Draft.Backup();
        await Task.Run(() => backup.SaveNew(path, token), token);
        token.ThrowIfCancellationRequested();
        Draft.MarkSaved();
        Notice("已保存本次读数及目标    " + Path.GetFileName(path));
        _savedNotice = true;
    }, save: true);

    private Task OpenAsync(string path) => RunAsync("正在核对备份…", async token =>
    {
        var archive = await Task.Run(() => PreferenceBackup.Open(path, token), token);
        token.ThrowIfCancellationRequested();
        _archive = archive;
        _archiveName = Path.GetFileName(path);
        _showAll = false;
        ClearSearch();
        _view = View.Restore;
        _returnTo = null;
        _bookmark = null;
        _listOffset = 0;
        PageScroll.ScrollToTop();
        AreaPicker.Visibility = Visibility.Collapsed;
        _selected = "";
        Notice("");
    });

    private async Task RunAsync(string status, Func<CancellationToken, Task> work, bool save = false)
    {
        if (_ended || _pending != null || _invalid) return;
        using var request = new CancellationTokenSource();
        _pending = request;
        _listOffset ??= ReviewScroll?.VerticalOffset;
        _saving = save;
        IsEnabled = false;
        Sidebar.IsEnabled = SearchBar.IsEnabled = false;
        Notice(status);
        try { await work(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_ended)
            {
                if (ex is TimeoutException) request.Cancel();
                string reason = ex is TimeoutException ? "读取超时" : ex is IOException && save ?
                    "无法写入，请选择有权限的新文件名。已有文件不会覆盖。" : ex.Message;
                Notice((_draft == null ? "读取失败。" : "操作未完成，保留上次结果。") + reason, true);
            }
        }
        finally
        {
            _saving = false;
            _pending = null;
            if (!_ended)
            {
                IsEnabled = true;
                Render();
            }
        }
    }
}
