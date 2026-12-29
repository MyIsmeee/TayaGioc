using System.Text;
using System.Threading.Channels;

namespace TayaGioc.Core;

/// <summary>Single producer, bounded disk backlog. Only validated history rows reach the file.</summary>
public sealed class MetricLog
{
    private readonly Channel<string> _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(32)
    {
        SingleReader = true, SingleWriter = true
    });
    private readonly MetricHistory _history;
    private DateTimeOffset? _last;
    public Task Completion { get; }
    public int Frames { get; private set; }

    public MetricLog(string path, MetricHistory history)
    {
        _history = history;
        string header = history.CsvHeader;
        Completion = Task.Run(() => Write(path, header));
    }

    // Freeze the window before the save dialog opens. Publish a complete file
    // in the same directory, never replacing a log created in the meantime.
    public static Func<string, Task> CaptureExport(MetricHistory history)
    {
        if (history.Count == 0) throw new InvalidOperationException("等待首帧采样后再导出。");
        var capture = history.CaptureCsv();
        return path => ExportTextAsync(path, capture);
    }

    public static Task ExportTextAsync(string path, Func<string> capture) =>
        Task.Run(() =>
        {
            var text = capture();
            var target = Path.GetFullPath(path);
            var temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                using (var writer = new StreamWriter(stream, new UTF8Encoding(true)))
                    writer.Write(text);
                File.Move(temp, target);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
        });

    public void AppendLatest()
    {
        if (_history.LatestTime is not { } time || _history.LatestCsvLine is not { } line) return;
        if (time < _last)
            _lines.Writer.TryComplete(new InvalidDataException("系统时间回退，已停止记录。"));
        else if (!_lines.Writer.TryWrite(line))
            _lines.Writer.TryComplete(new IOException("磁盘写入积压，已停止记录。"));
        else
        {
            _last = time;
            Frames++;
        }
    }

    public Task FinishAsync()
    {
        _lines.Writer.TryComplete();
        return Completion;
    }

    private async Task Write(string path, string header)
    {
        // Stay below the playback limits. Never replace an existing recording.
        int maxRows = Math.Min(100_000, 3_000_000 / header.Count(c => c == ','));
        int part = 0;
        // Wait for an actual row before creating each segment, including the
        // first one. Stopping before the first sample must not leave a header.
        while (await _lines.Reader.WaitToReadAsync())
        {
            string output = part == 0 ? path : Path.Combine(Path.GetDirectoryName(path) ?? "",
                $"{Path.GetFileNameWithoutExtension(path)}-{part:000}.csv");
            await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(true)) { AutoFlush = true };
            await writer.WriteLineAsync(header);
            int count = 0;
            while (count < maxRows && stream.Position < 30 * 1024 * 1024 && await _lines.Reader.WaitToReadAsync())
            {
                if (!_lines.Reader.TryRead(out var line)) continue;
                await writer.WriteLineAsync(line);
                count++;
            }
            part++;
        }
    }
}
