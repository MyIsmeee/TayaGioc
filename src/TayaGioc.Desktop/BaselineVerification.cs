using System.IO;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    internal async Task<ReplayBaseline> VerifyBaselineAsync(string? folder, Action<string, bool> draw)
    {
        if (!_verifying || _replay is not { } replay) throw new InvalidOperationException();
        int cursor = replay.Position;
        string prior = replay.History.ToCsv();
        await SwitchReplayView(ReplayView.Comparison);
        if (_selection is not { } full || full.First != 0 || full.Last != replay.Count - 1 || _baseline != null)
            throw new InvalidDataException("Missing full-recording summary.");
        draw("baseline", false);
        int middle = replay.Count / 2;
        await MeasureSelection(0, middle);
        PinSelection();
        var pinned = _baseline;
        await MeasureSelection(middle, replay.Count - 1);
        if (pinned == null || pinned.Last != middle || _selection?.First != middle || pinned != _baseline ||
            replay.Position != cursor || replay.History.ToCsv() != prior)
            throw new InvalidDataException("Changing range B affected the baseline or rolling window.");
        draw("comparison-ranges", false);
        PreviewAppearance("dark", false);
        draw("compact-ranges", true);
        if (folder != null)
        {
            await LoadBaseline(Path.Combine(folder, "metrics.csv"));
            if (_baseline != full || _baselineName != "metrics.csv" || _selection.First != middle)
                throw new InvalidDataException("Independent baseline import failed.");
            if (_verificationLog != null)
            {
                await LoadBaseline(_verificationLog);
                if (_baseline?.First != 0 || _baseline.Last < full.Last || _baseline.End != full.End ||
                    _baselineName != Path.GetFileName(_verificationLog) || _selection.First != middle)
                    throw new InvalidDataException("Full log import lost frames or changed the selected range.");
            }
            draw("comparison-csv", false);
            var loaded = (_baseline, _baselineName);
            await LoadBaseline(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".csv"));
            if ((_baseline, _baselineName) != loaded || _baselineError.Length == 0)
                throw new InvalidDataException("Failed import replaced valid baseline.");
            _baselineError = "";
        }
        PreviewAppearance("light", false);
        await SwitchReplayView(ReplayView.Timeline);
        await SwitchReplayView(ReplayView.Comparison);
        if (replay.Position != cursor || replay.History.ToCsv() != prior || _selection?.First != middle)
            throw new InvalidDataException("Rebuilding the view reset the selection.");
        return full;
    }

    internal async Task VerifyBaselineResetAsync()
    {
        if (!_verifying || _replay == null) throw new InvalidOperationException();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool sawCancellation = false;
        var pending = MeasureRange((source, token) =>
        {
            // A late worker might have finished calculating just as the source changed.
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            sawCancellation = token.IsCancellationRequested;
            return source.Measure(0, 0);
        }, "late.csv");
        var importing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool canceledImport = false;
        var workload = UpdateWorkloadAsync(false, (source, token) =>
        {
            importing.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            canceledImport = token.IsCancellationRequested;
            return WorkloadRun.Match(source, new(source.CsvSha256, "模拟", "模拟", "1", "测试", "帧", 1,
                source.Start, source.End));
        });
        var adding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool canceledSeries = false;
        var series = UpdateSeriesAsync((previous, _, token) =>
        {
            adding.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            canceledSeries = token.IsCancellationRequested;
            return previous;
        });
        await Task.WhenAll(started.Task, importing.Task, adding.Task).WaitAsync(TimeSpan.FromSeconds(5));
        LoadSample();
        release.Set();
        await Task.WhenAll(pending, workload, series).WaitAsync(TimeSpan.FromSeconds(10));
        if (!canceledSeries || SeriesBusy || _series.Runs.Count != 0 || _seriesError.Length != 0)
            throw new InvalidDataException("Old measurements leaked into a new session.");
        if (!canceledImport || WorkloadBusy || _workloadA != null || _workloadB != null ||
            _workloadDifference != null || _workloadError.Length != 0)
            throw new InvalidDataException("Old workload leaked into a new session.");
        if (!sawCancellation || _baseline != null || _selection != null || _measuring != null || _baselineName.Length > 0 ||
            _replayName.Length > 0 || _baselineError.Length > 0)
            throw new InvalidDataException("Old baseline leaked into a new session.");
    }
}
