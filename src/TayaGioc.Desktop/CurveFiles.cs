using System.IO;
using System.Windows;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class CurvePage
{
    private CancellationTokenSource? _request;
    private bool _saving;
    private string? _path;

    internal void EndSession()
    {
        _request?.Cancel();
        _request = null;
    }

    internal bool CanLeave(Window owner)
    {
        if (_saving)
        {
            MessageBox.Show(owner, "方案正在保存，请在保存完成后重试。", "分核负压");
            return false;
        }
        return !_session.Modified || MessageBox.Show(owner, "当前分核方案尚未保存。要放弃这些修改吗？",
            "分核负压", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void Notice(string message, bool error = false)
    {
        FileStatus.Text = message;
        FileStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        FileStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, error ? "Thermal" : "Quiet");
    }

    private void SyncPlan(string? path)
    {
        _path = path;
        PlanName.Text = _session.Name;
        All.Text = "";
        foreach (var row in _rows) row.Input.Text = row.Target.Text;
        RefreshPreview();
    }

    private void NewPlan(object sender, RoutedEventArgs args)
    {
        if (!CanLeave(Window.GetWindow(this))) return;
        _session.New();
        SyncPlan(null);
        Notice("");
        PlanName.Focus();
        PlanName.SelectAll();
    }

    private void CopyPlan(object sender, RoutedEventArgs args)
    {
        _session.Copy();
        SyncPlan(null);
        Notice("副本尚未保存，对照列保留复制前的候选。");
        PlanName.Focus();
        PlanName.SelectAll();
    }

    private void StopComparison(object sender, RoutedEventArgs args)
    {
        _session.Compare(null);
        Notice("");
        RefreshPreview();
    }

    private async void OpenPlan(object sender, RoutedEventArgs args) => await ChoosePlan(false);
    private async void ComparePlan(object sender, RoutedEventArgs args) => await ChoosePlan(true);

    private async Task ChoosePlan(bool compare)
    {
        var owner = Window.GetWindow(this);
        var dialog = new OpenFileDialog
        {
            Title = compare ? "选择对照方案" : "打开分核方案",
            Filter = "分核方案 (*.co.json)|*.co.json|JSON 文件 (*.json)|*.json"
        };
        if (dialog.ShowDialog(owner) != true || (!compare && !CanLeave(owner))) return;
        await ReadPlanAsync(dialog.FileName, compare);
    }

    private async void SavePlanFile(object sender, RoutedEventArgs args)
    {
        var owner = Window.GetWindow(this);
        string suggested = string.Concat(_session.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog
        {
            Title = "保存分核方案", Filter = "分核方案 (*.co.json)|*.co.json",
            DefaultExt = ".co.json", FileName = _path == null ? suggested + ".co.json" : Path.GetFileName(_path),
            InitialDirectory = _path == null ? "" : Path.GetDirectoryName(_path)!, OverwritePrompt = false
        };
        if (dialog.ShowDialog(owner) != true) return;
        string path = dialog.FileName;
        if (!path.EndsWith(".co.json", StringComparison.OrdinalIgnoreCase)) path += ".co.json";
        bool replace = File.Exists(path);
        if (replace && MessageBox.Show(owner, $"是否覆盖已有方案？\n{path}", "保存分核方案",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await SavePlanAsync(path, replace);
    }

    private Task ReadPlanAsync(string path, bool compare) => RunFileAsync(false, async token =>
    {
        var plan = await Task.Run(() => CurvePlan.Open(path, _draft, token), token);
        token.ThrowIfCancellationRequested();
        if (compare)
        {
            _session.Compare(plan);
            RefreshPreview();
            Notice("");
        }
        else
        {
            _session.Open(plan);
            SyncPlan(path);
            Notice($"已打开  {Path.GetFileName(path)}");
        }
    });

    private Task SavePlanAsync(string path, bool replace) => RunFileAsync(true, async token =>
    {
        var plan = CurvePlan.Capture(_draft, _session.Name);
        await Task.Run(() => plan.Save(path, replace, token), token);
        token.ThrowIfCancellationRequested();
        _session.MarkSaved();
        _path = path;
        RefreshPreview();
        Notice($"已保存  {Path.GetFileName(path)}");
    });

    private async Task RunFileAsync(bool save, Func<CancellationToken, Task> run)
    {
        if (_request != null) return;
        using var request = new CancellationTokenSource();
        _request = request;
        _saving = save;
        IsEnabled = false;
        Notice(save ? "正在保存方案…" : "正在读取方案…");
        try { await run(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!request.IsCancellationRequested)
                Notice((save ? "未保存" : "未载入，保留当前方案") + " · " + ex.Message, true);
        }
        finally
        {
            if (_request == request)
            {
                IsEnabled = true;
                _request = null;
                _saving = false;
            }
        }
    }
}
