using System.Globalization;
using System.Text;

namespace TayaGioc.Core;

// Number is the sensor's own one-based ID, not a Windows index or a BIOS slot.
public sealed record CoreSensorMetric(int Number, double? ClockMHz, double? EffectiveMHz, double? PowerW);

public sealed record MetricFrame(
    DateTimeOffset Time, double? CpuPercent, double? MemoryPercent,
    double? CpuTempC, double? PackageWatts, double? EffectiveMHz,
    double? GpuTempC, double? GpuWatts, double? GpuPercent, double? GpuMemoryPercent,
    double?[] CoreLoads)
{
    public double? Ccd1TempC { get; init; }
    public double? GraphicsMHz { get; init; }
    public double? VramMHz { get; init; }
    public double? FanPercent { get; init; }
    public double? EncoderPercent { get; init; }
    public double? DecoderPercent { get; init; }
    public double? VramUsedMiB { get; init; }
    public double? BusMHz { get; init; }
    public double? CorePowerW { get; init; }
    public double? MemoryActivityPercent { get; init; }
    public double? Fan0Rpm { get; init; }
    public double? Fan1Rpm { get; init; }
    public double? TachometerRpm { get; init; }
    public double? PcieTxKBps { get; init; }
    public double? PcieRxKBps { get; init; }
    public double? EnforcedPowerLimitW { get; init; }
    public double? ReceiveKiBps { get; init; }
    public double? SendKiBps { get; init; }
    public CoreSensorMetric[]? Sensors { get; init; }
}

public sealed record MetricStatistic(
    string Key, string Name, string Unit, int Decimals, double? Current,
    double? Minimum, double? Maximum, double? Average, int Samples)
{
    public MetricInfo Info => MetricInfo.For(Key);

    public bool Matches(string query) =>
        string.IsNullOrWhiteSpace(query) || Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Key.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Info.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Unit.Equals(query, StringComparison.OrdinalIgnoreCase);
}

public readonly record struct MetricPoint(DateTimeOffset Time, double? Value)
{
    public bool Connect { get; init; }
}

/// <summary>Single-threaded, in-memory window relative to the newest sample.</summary>
public sealed partial class MetricHistory
{
    public const int MaxWindowSeconds = 900;
    public int WindowSeconds { get; private set; } = 60;
    private static readonly CoreSensorMetric MissingSensor = new(0, null, null, null);
    private sealed record Reading(DateTimeOffset Time, double?[] Values);
    private readonly Queue<Reading> _frames = new(60);
    private readonly Column[] _csvColumns;
    private readonly int[] _statisticOrder;
    private IReadOnlyList<MetricStatistic>? _statistics;
    private readonly int _coreCount;
    private readonly bool _extended;
    private Reading? _latest;
    public DateTimeOffset? LatestTime => _latest?.Time;

    private enum Section { Cpu, Core, Memory, Gpu, Extended, Sensors }
    private sealed record Column(Section Section, string Key, string Name, string Unit, int Decimals,
        Func<MetricFrame, double?> Read);

    public MetricHistory(IReadOnlyList<CoreRow> cores) : this(cores, false) { }

    public MetricHistory(IReadOnlyList<CoreRow> cores, bool extended)
    {
        // The collector's ordering is significant. CoreIndex is group-local and can be sparse.
        _coreCount = cores.Count;
        _extended = extended;
        var coreColumns = cores.Select((c, i) => new Column(Section.Core,
            FormattableString.Invariant($"G{c.Group}_Core{c.WindowsCore}_LoadPercent"),
            FormattableString.Invariant($"核心负载 · G{c.Group} / C{c.WindowsCore}"), "%", 1,
            f => Valid(f.CoreLoads[i], max: 100)));
        // CSV order is a compatibility contract. Keep display labels and validation
        // next to each selector and use the same numeric readings for both views.
        _csvColumns = [
            new(Section.Cpu, nameof(MetricFrame.CpuPercent), "CPU 总负载", "%", 1, f => Valid(f.CpuPercent, max: 100)),
            new(Section.Memory, nameof(MetricFrame.MemoryPercent), "物理内存使用率", "%", 1, f => Valid(f.MemoryPercent, max: 100)),
            new(Section.Cpu, nameof(MetricFrame.CpuTempC), "CPU 温度", "°C", 1, f => Valid(f.CpuTempC, min: -273.15)),
            new(Section.Cpu, nameof(MetricFrame.PackageWatts), "CPU 封装功耗", "W", 2, f => Valid(f.PackageWatts)),
            new(Section.Cpu, nameof(MetricFrame.EffectiveMHz), "CPU 有效频率", "MHz", 0, f => Valid(f.EffectiveMHz)),
            new(Section.Gpu, nameof(MetricFrame.GpuTempC), "GPU 温度", "°C", 1, f => Valid(f.GpuTempC, min: -273.15)),
            new(Section.Gpu, nameof(MetricFrame.GpuWatts), "GPU 功耗", "W", 2, f => Valid(f.GpuWatts)),
            new(Section.Gpu, nameof(MetricFrame.GpuPercent), "GPU 负载", "%", 1, f => Valid(f.GpuPercent, max: 100)),
            new(Section.Gpu, nameof(MetricFrame.GpuMemoryPercent), "显存使用率", "%", 1, f => Valid(f.GpuMemoryPercent, max: 100)),
            .. coreColumns,
            .. (extended ? ExtraColumns(_coreCount) : [])
        ];
        if (_csvColumns.DistinctBy(c => c.Key).Count() != _csvColumns.Length)
            throw new InvalidDataException("分核采样列重复。");
        _statisticOrder = Enumerable.Range(0, _csvColumns.Length).OrderBy(i => _csvColumns[i].Section).ToArray();
    }

    private static IEnumerable<Column> ExtraColumns(int count)
    {
        yield return new(Section.Extended, nameof(MetricFrame.Ccd1TempC), "CCD 1 温度", "°C", 1, f => Valid(f.Ccd1TempC, min: -273.15));
        yield return new(Section.Extended, nameof(MetricFrame.GraphicsMHz), "GPU 核心频率", "MHz", 0, f => Valid(f.GraphicsMHz));
        yield return new(Section.Extended, nameof(MetricFrame.VramMHz), "显存频率", "MHz", 0, f => Valid(f.VramMHz));
        yield return new(Section.Extended, nameof(MetricFrame.FanPercent), "GPU 风扇目标比例", "%", 1, f => Valid(f.FanPercent, max: 100));
        yield return new(Section.Extended, nameof(MetricFrame.EncoderPercent), "视频编码器负载", "%", 1, f => Valid(f.EncoderPercent, max: 100));
        yield return new(Section.Extended, nameof(MetricFrame.DecoderPercent), "视频解码器负载", "%", 1, f => Valid(f.DecoderPercent, max: 100));
        yield return new(Section.Extended, nameof(MetricFrame.VramUsedMiB), "已用显存", "MiB", 1, f => Valid(f.VramUsedMiB));
        for (int n = 1; n <= count; n++)
        {
            int slot = n - 1;
            string number = n.ToString(CultureInfo.InvariantCulture);
            string key = "Sensor" + number;
            string label = "传感器 #" + number + " · ";
            yield return new(Section.Sensors, key + "ClockMHz", label + "频率", "MHz", 0, f => Valid(f.Sensors?[slot].ClockMHz));
            yield return new(Section.Sensors, key + "EffectiveMHz", label + "有效频率", "MHz", 0, f => Valid(f.Sensors?[slot].EffectiveMHz));
            yield return new(Section.Sensors, key + "PowerW", label + "功耗", "W", 2, f => Valid(f.Sensors?[slot].PowerW));
        }
        // Preserve the v0.2.0 prefix, including per-core columns.
        yield return new(Section.Extended, nameof(MetricFrame.BusMHz), "总线频率 · 估算", "MHz", 2, f => Valid(f.BusMHz));
        yield return new(Section.Extended, nameof(MetricFrame.CorePowerW), "分核功耗合计", "W", 2, f => Valid(f.CorePowerW));
        yield return new(Section.Extended, nameof(MetricFrame.MemoryActivityPercent), "显存读写忙碌率", "%", 1, f => Valid(f.MemoryActivityPercent, max: 100));
        yield return new(Section.Extended, nameof(MetricFrame.Fan0Rpm), "风扇 0 目标", "RPM", 0, f => Valid(f.Fan0Rpm));
        yield return new(Section.Extended, nameof(MetricFrame.Fan1Rpm), "风扇 1 目标", "RPM", 0, f => Valid(f.Fan1Rpm));
        yield return new(Section.Extended, nameof(MetricFrame.TachometerRpm), "GPU 风扇转速计", "RPM", 0, f => Valid(f.TachometerRpm));
        yield return new(Section.Extended, nameof(MetricFrame.PcieTxKBps), "PCIe 发送", "KB/s", 0, f => Valid(f.PcieTxKBps));
        yield return new(Section.Extended, nameof(MetricFrame.PcieRxKBps), "PCIe 接收", "KB/s", 0, f => Valid(f.PcieRxKBps));
        yield return new(Section.Extended, nameof(MetricFrame.EnforcedPowerLimitW), "生效功率上限", "W", 1, f => Valid(f.EnforcedPowerLimitW));
        yield return new(Section.Extended, nameof(MetricFrame.ReceiveKiBps), "物理网卡接收", "KiB/s", 2, f => Valid(f.ReceiveKiBps));
        yield return new(Section.Extended, nameof(MetricFrame.SendKiBps), "物理网卡发送", "KiB/s", 2, f => Valid(f.SendKiBps));
    }

    private static double? Valid(double? reading, double min = 0, double max = double.MaxValue) =>
        reading is double value && double.IsFinite(value) && value >= min && value <= max ? value : null;

    public int Count => _frames.Count;

    public void Reset()
    {
        _frames.Clear();
        _latest = null;
        _statistics = null;
    }

    public void SetWindow(int seconds)
    {
        if (seconds is < 10 or > MaxWindowSeconds) throw new ArgumentOutOfRangeException(nameof(seconds));
        WindowSeconds = seconds;
        Trim();
    }

    private void Trim()
    {
        _statistics = null;
        while (_frames.TryPeek(out var oldest) &&
            (_frames.Count > WindowSeconds || _latest!.Time - oldest.Time >= TimeSpan.FromSeconds(WindowSeconds)))
            _frames.Dequeue();
    }

    private void Append(Reading row)
    {
        if (_latest != null && row.Time < _latest.Time) Reset();
        _frames.Enqueue(_latest = row);
        Trim();
    }

    public void Add(MetricFrame frame)
    {
        // Snapshot the producer's mutable array. Do not guess a mapping after topology loss.
        var loads = frame.CoreLoads?.Length == _coreCount
            ? (double?[])frame.CoreLoads.Clone() : new double?[_coreCount];
        var normalized = frame with { CoreLoads = loads, Sensors = IndexSensors(frame.Sensors) };
        Append(new(frame.Time, Array.ConvertAll(_csvColumns, c => c.Read(normalized))));
    }

    private CoreSensorMetric[]? IndexSensors(CoreSensorMetric[]? source)
    {
        if (!_extended || _coreCount == 0 || source is not { Length: > 0 }) return null;
        // Bound the private copy to the declared column count, never the largest
        // incoming ID. Duplicate numbers remain empty, even on a third occurrence.
        var indexed = new CoreSensorMetric[_coreCount];
        foreach (var sensor in source)
        {
            if (sensor is null || sensor.Number < 1 || sensor.Number > _coreCount) continue;
            int slot = sensor.Number - 1;
            indexed[slot] = indexed[slot] is null ? sensor : MissingSensor;
        }
        for (int i = 0; i < indexed.Length; i++) indexed[i] ??= MissingSensor;
        return indexed;
    }

    public IReadOnlyList<MetricStatistic> Statistics()
    {
        if (_statistics != null) return _statistics;
        var result = new List<MetricStatistic>(_statisticOrder.Length);
        foreach (int index in _statisticOrder)
        {
            var column = _csvColumns[index];
            double? current = null, minimum = null, maximum = null;
            int samples = 0;
            double mean = 0;
            foreach (var frame in _frames)
            {
                // Never substitute the previous sample for a gap in the latest frame.
                current = frame.Values[index];
                if (current is not double value) continue;
                if (minimum is null || value < minimum) minimum = value;
                if (maximum is null || value > maximum) maximum = value;
                mean += (value - mean) / ++samples;
            }
            result.Add(new(column.Key, column.Name, column.Unit, column.Decimals, current,
                minimum, maximum, samples == 0 ? null : mean, samples));
        }
        return _statistics = result.AsReadOnly();
    }

    public MetricPoint[] Series(string key) => Series(key, TimeSpan.MaxValue);

    public MetricPoint[] Series(string key, TimeSpan gapThreshold)
    {
        int index = Array.FindIndex(_csvColumns, c => c.Key == key);
        if (index < 0) throw new ArgumentException("未知传感器。", nameof(key));
        var points = new MetricPoint[_frames.Count];
        int i = 0;
        DateTimeOffset? previous = null;
        foreach (var row in _frames)
        {
            var value = row.Values[index];
            points[i++] = new(row.Time, value)
            {
                Connect = value.HasValue && previous is { } last && row.Time - last <= gapThreshold
            };
            previous = value.HasValue ? row.Time : null;
        }
        return points;
    }

    public string CsvHeader => "Time," + string.Join(',', _csvColumns.Select(c => c.Key));

    private static string CsvLine(Reading row)
    {
        var csv = new StringBuilder(row.Time.ToString("O", CultureInfo.InvariantCulture));
        foreach (double? value in row.Values) csv.Append(',').Append(value?.ToString("R", CultureInfo.InvariantCulture));
        return csv.ToString();
    }

    public string? LatestCsvLine => _latest == null ? null : CsvLine(_latest);

    // Copy references to immutable numeric rows before leaving the UI thread.
    public Func<string> CaptureCsv()
    {
        var rows = _frames.ToArray();
        var header = CsvHeader;
        return () =>
        {
            var csv = new StringBuilder(header).Append("\r\n");
            foreach (var row in rows) csv.Append(CsvLine(row)).Append("\r\n");
            return csv.ToString();
        };
    }

    public string ToCsv() => CaptureCsv()();
}
