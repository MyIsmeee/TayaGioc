using System.IO;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private WorkloadRun? _workloadA, _workloadB;
    private string? _workloadDifference;
    private string _workloadError = "";
    private CancellationTokenSource? _loadingWorkload;
    private bool WorkloadBusy => _loadingWorkload != null;

    private void ResetWorkload()
    {
        _loadingWorkload?.Cancel();
        _loadingWorkload = null;
        _workloadA = _workloadB = null;
        _workloadDifference = null;
        _workloadError = "";
    }

    private void PinWorkload()
    {
        if (WorkloadBusy || _workloadB == null) return;
        _workloadA = _workloadB;
        _workloadDifference = _workloadB.DifferenceFrom(_workloadA);
        _workloadError = "";
        Navigate(4);
    }

    private void ClearWorkloadA()
    {
        if (WorkloadBusy) return;
        _workloadA = null;
        _workloadDifference = null;
        _workloadError = "";
        Navigate(4);
    }

    private async Task PickWorkloadAsync(bool reference)
    {
        if (_replay is not { } replay || WorkloadBusy) return;
        string? csv = null;
        if (reference)
        {
            var file = new OpenFileDialog { Title = "基线 A · 选择传感器记录", Filter = "传感器记录 (*.csv)|*.csv" };
            if (file.ShowDialog(this) != true || _replay != replay) return;
            csv = file.FileName;
        }
        var dialog = new OpenFileDialog
        {
            Title = reference ? "基线 A · 选择对应的负载结果" : "当前 B · 选择对应的负载结果",
            Filter = "负载结果 (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) == true && _replay == replay) await LoadWorkloadAsync(dialog.FileName, csv);
    }

    private Task LoadWorkloadAsync(string path, string? csv = null) =>
        UpdateWorkloadAsync(csv != null, (source, token) =>
        {
            var result = WorkloadResult.Open(path, token);
            var recording = csv == null ? source : MetricHistory.Replay.Open(csv, token);
            return WorkloadRun.Match(recording, result, token);
        });

    private async Task PickWorkloadSnapshotAsync(bool reference)
    {
        if (_replay is not { } replay || WorkloadBusy) return;
        var dialog = new OpenFileDialog
        {
            Title = reference ? "选择基线 A 的配置快照" : "选择当前 B 的配置快照",
            Filter = "硬件快照 (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) == true && _replay == replay)
            await LinkSnapshotAsync(reference, dialog.FileName);
    }

    private Task LinkSnapshotAsync(bool reference, string path)
    {
        var prior = reference ? _workloadA : _workloadB;
        if (prior == null) return Task.CompletedTask;
        return UpdateWorkloadAsync(reference, (_, token) =>
        {
            var snapshot = ReadSnapshot(path);
            token.ThrowIfCancellationRequested();
            return prior.WithConfiguration(snapshot);
        });
    }

    // Replace one complete result only after both the import and the comparison succeed.
    private async Task UpdateWorkloadAsync(bool reference,
        Func<MetricHistory.Replay, CancellationToken, WorkloadRun> read)
    {
        if (_replay is not { } replay || WorkloadBusy || _closing) return;
        using var request = new CancellationTokenSource();
        _loadingWorkload = request;
        _workloadError = "";
        if (_replayView == ReplayView.Workload) Navigate(4);
        try
        {
            var token = request.Token;
            var (a, b) = (_workloadA, _workloadB);
            var next = await Task.Run(() =>
            {
                var result = read(replay, token);
                token.ThrowIfCancellationRequested();
                var (left, right) = reference ? (result, b) : (a, result);
                return (left, right, left != null && right != null ? right.DifferenceFrom(left) : null);
            }, token);
            if (_loadingWorkload != request || _replay != replay) return;
            (_workloadA, _workloadB, _workloadDifference) = next;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_loadingWorkload == request)
                _workloadError = (reference ? "A" : "B") + " 未更新 · " + ex.Message;
        }
        finally
        {
            if (_loadingWorkload == request)
            {
                _loadingWorkload = null;
                if (_replayView == ReplayView.Workload) Navigate(4);
            }
        }
    }

    private async Task SaveWorkloadTemplateAsync()
    {
        if (_replay is not { } replay || _measuring != null || _closing) return;
        if (!_exportDrain.IsCompleted) { Warn("请等待文件保存完成。"); return; }
        var start = _selection?.Start ?? replay.Start;
        var end = _selection?.End ?? replay.End;
        if (start >= end) { Warn("请在「区间对照」中选择起止时间不同的帧。"); return; }
        var dialog = new SaveFileDialog
        {
            Title = "新建负载结果模板", Filter = "负载结果 (*.json)|*.json", DefaultExt = ".json",
            FileName = $"TayaGioc-workload-{start:yyyyMMdd-HHmmss}.json", OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true || _replay != replay || _closing) return;
        Warn("");
        string hash = replay.CsvSha256;
        StartExport(dialog.FileName, file => MetricLog.ExportTextAsync(file,
            () => WorkloadResult.Template(hash, start, end)), "负载结果模板");
        await _exportDrain;
    }
}
