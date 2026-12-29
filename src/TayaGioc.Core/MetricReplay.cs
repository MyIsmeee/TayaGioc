using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TayaGioc.Core;

public sealed partial class MetricHistory
{
    // A recording carries its own topology. Never resolve its IDs against the local machine.
    public sealed partial class Replay
    {
        private const int MaxBytes = 32 * 1024 * 1024;
        private const int MaxCells = 3_000_000;
        private readonly List<Reading> _rows = [];
        public MetricHistory History { get; }
        public int Count => _rows.Count;
        public int Position { get; private set; }
        public DateTimeOffset Start => _rows[0].Time;
        public DateTimeOffset End => _rows[^1].Time;

        public void Seek(int position)
        {
            if ((uint)position >= Count) throw new ArgumentOutOfRangeException(nameof(position));
            History.Reset();
            Position = position;
            for (int i = Math.Max(0, position + 1 - History.WindowSeconds); i <= position; i++)
                History.Append(_rows[i]);
        }

        public static Replay Open(string path) => Open(path, CancellationToken.None);

        public static Replay Open(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var file = File.OpenRead(path);
            if (file.Length > MaxBytes) throw new InvalidDataException("CSV 超过 32 MiB。");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            token.ThrowIfCancellationRequested();
            return Parse(new UTF8Encoding(false, true).GetString(bytes), token);
        }

        public static Replay Parse(string content) => Parse(content, CancellationToken.None);

        private static Replay Parse(string content, CancellationToken token)
        {
            if (content.Length > MaxBytes || Encoding.UTF8.GetByteCount(content) > MaxBytes)
                throw new InvalidDataException("CSV 超过 32 MiB。");
            using var reader = new StringReader(content);
            string header = reader.ReadLine()?.TrimStart('\uFEFF') ?? "";
            if (header.Length is 0 or > 65536) throw new InvalidDataException("缺少有效 CSV 表头。");
            var replay = new Replay(header);
            while (reader.ReadLine() is string line)
            {
                token.ThrowIfCancellationRequested();
                replay.AddLine(line);
            }
            if (replay.Count == 0) throw new InvalidDataException("CSV 中没有采样数据。");
            token.ThrowIfCancellationRequested();
            replay.IndexTimeline();
            token.ThrowIfCancellationRequested();
            replay.Seek(replay.Count - 1);
            return replay;
        }

        private Replay(string header)
        {
            var cores = new List<CoreRow>();
            foreach (string key in header.Split(','))
            {
                var match = Regex.Match(key, @"^G([0-9]{1,5})_Core([0-9]{1,3})_LoadPercent$");
                if (!match.Success) continue;
                if (cores.Count >= 512 || !ushort.TryParse(match.Groups[1].Value, out var group)
                    || !byte.TryParse(match.Groups[2].Value, out var core))
                    throw new InvalidDataException("CSV 核心索引超出范围。");
                cores.Add(new(group, core, [], 0));
            }
            var schema = new MetricHistory(cores, extended: true);
            if (header == schema.CsvHeader) History = schema;
            else
            {
                int previousSize = Array.FindIndex(schema._csvColumns, c => c.Key == nameof(MetricFrame.BusMHz));
                if (header != "Time," + string.Join(',', schema._csvColumns.Take(previousSize).Select(c => c.Key)))
                    throw new InvalidDataException("请打开 TayaGioc 导出的 CSV，保留原始列名和顺序。");
                History = new MetricHistory(schema, previousSize);
            }
            _cores = cores.ToArray();
        }

        private void AddLine(string line)
        {
            var columns = History._csvColumns;
            if (Count >= MaxCells / columns.Length || Count >= 100_000)
                throw new InvalidDataException("记录过长，请分段打开（最多 10 万帧、300 万个读数）。");
            InvalidDataException BadRow() => new($"第 {Count + 2} 行的时间、列数或数值无效。");
            if (line.Length > 40 * (columns.Length + 1)) throw BadRow();
            var cells = line.Split(',');
            if (cells.Length != columns.Length + 1 ||
                !DateTimeOffset.TryParseExact(cells[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
                Count > 0 && time < End) throw BadRow();

            var values = new double?[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                string field = cells[i + 1];
                if (field.Length == 0) continue;
                string unit = columns[i].Unit;
                if (field.Length > 32 || field.Contains('\0') ||
                    !double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ||
                    Valid(n, unit == "°C" ? -273.15 : 0, unit == "%" ? 100 : 1e12) == null)
                    throw BadRow();
                values[i] = n;
            }
            _rows.Add(new(time, values));
        }
    }

    private MetricHistory(MetricHistory schema, int size)
    {
        _coreCount = schema._coreCount;
        _extended = schema._extended;
        _csvColumns = schema._csvColumns[..size];
        _statisticOrder = schema._statisticOrder.Where(i => i < size).ToArray();
    }
}
