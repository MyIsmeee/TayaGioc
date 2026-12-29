using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private WorkloadSeries _series = WorkloadSeries.Empty;
    private CancellationTokenSource? _loadingSeries;
    private string _seriesError = "";
    private bool SeriesBusy => _loadingSeries != null;

    private void ResetSeries()
    {
        _loadingSeries?.Cancel();
        _loadingSeries = null;
        _series = WorkloadSeries.Empty;
        _seriesError = "";
    }

    private void ClearSeries()
    {
        if (SeriesBusy) return;
        ResetSeries();
        Navigate(4);
    }

    private void RemoveSeriesRun(int index)
    {
        if (SeriesBusy || (uint)index >= _series.Runs.Count) return;
        _series = _series.RemoveAt(index);
        _seriesError = "";
        Navigate(4);
    }

    private Task AddWorkloadToSeriesAsync(bool reference)
    {
        var run = reference ? _workloadA : _workloadB;
        return WorkloadBusy || run == null ? Task.CompletedTask :
            UpdateSeriesAsync((series, _, token) => series.Append([run], token));
    }

    private async Task PickSeriesAsync(bool external)
    {
        if (_replay is not { } replay || SeriesBusy || _closing) return;
        string? csvPath = null;
        if (external)
        {
            var csv = new OpenFileDialog { Title = "选择另一份传感器记录", Filter = "传感器记录 (*.csv)|*.csv" };
            if (csv.ShowDialog(this) != true || _replay != replay) return;
            csvPath = csv.FileName;
        }

        var results = new OpenFileDialog
        {
            Title = "选择同一份 CSV 对应的负载结果，可多选",
            Filter = "负载结果 (*.json)|*.json", Multiselect = true
        };
        if (results.ShowDialog(this) != true || _replay != replay) return;
        var snapshot = new OpenFileDialog { Title = "选择这批测量的同期配置快照", Filter = "硬件快照 (*.json)|*.json" };
        if (snapshot.ShowDialog(this) != true || _replay != replay) return;
        await ImportSeriesAsync(csvPath, snapshot.FileName, results.FileNames);
    }

    private Task ImportSeriesAsync(string? csvPath, string snapshotPath, string[] paths) =>
        UpdateSeriesAsync((series, replay, token) =>
        {
            var source = csvPath == null ? replay : MetricHistory.Replay.Open(csvPath, token);
            return WorkloadReport.Import(series, source, snapshotPath, paths, token);
        });

    private async Task UpdateSeriesAsync(Func<WorkloadSeries, MetricHistory.Replay, CancellationToken, WorkloadSeries> read)
    {
        if (_replay is not { } replay || SeriesBusy || _closing) return;
        var previous = _series;
        using var request = new CancellationTokenSource();
        _loadingSeries = request;
        _seriesError = "";
        if (_replayView == ReplayView.Series) Navigate(4);
        try
        {
            var token = request.Token;
            var next = await Task.Run(() => read(previous, replay, token), token);
            if (_loadingSeries == request && _replay == replay) _series = next;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_loadingSeries == request) _seriesError = "本组未更新 · " + ex.Message;
        }
        finally
        {
            if (_loadingSeries == request)
            {
                _loadingSeries = null;
                if (_replayView == ReplayView.Series) Navigate(4);
            }
        }
    }

    private async Task SaveSeriesAsync()
    {
        if (_replay is not { } replay || SeriesBusy || _series.Runs.Count == 0 || _closing) return;
        if (!_exportDrain.IsCompleted) { Warn("请等待文件保存完成。"); return; }
        var series = _series;
        var dialog = new SaveFileDialog
        {
            Title = "新建重复测量摘要", Filter = "测量摘要 (*.json)|*.json", DefaultExt = ".json",
            FileName = $"TayaGioc-series-{DateTime.Now:yyyyMMdd-HHmmss}.json", OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true || _replay != replay || _closing) return;
        Warn("");
        StartExport(dialog.FileName, path => WorkloadReport.ExportAsync(series, path), "重复测量摘要");
        await _exportDrain;
    }
}
