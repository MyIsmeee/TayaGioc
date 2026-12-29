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
    public CoreSensorMetric[]? Sensors { get; init; }
}

public sealed record MetricStatistic(
    string Key, string Name, string Unit, int Decimals, double? Current,
    double? Minimum, double? Maximum, double? Average, int Samples);

/// <summary>Single-threaded, in-memory window relative to the newest sample.</summary>
public sealed class MetricHistory
{
    private const int Capacity = 60;
    private static readonly CoreSensorMetric MissingSensor = new(0, null, null, null);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    private readonly Queue<MetricFrame> _frames = new(Capacity);
    private readonly Column[] _csvColumns;
    private readonly Column[] _statisticColumns;
    private readonly int _coreCount;
    private readonly bool _extended;
    private DateTimeOffset _lastTime;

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
        _statisticColumns = _csvColumns.OrderBy(c => c.Section).ToArray();
    }

    private static IEnumerable<Column> ExtraColumns(int count)
    {
        yield return new(Section.Extended, nameof(MetricFrame.Ccd1TempC), "CCD 1 温度", "°C", 1, f => Valid(f.Ccd1TempC, min: -273.15));
        yield return new(Section.Extended, nameof(MetricFrame.GraphicsMHz), "GPU 核心频率", "MHz", 0, f => Valid(f.GraphicsMHz));
        yield return new(Section.Extended, nameof(MetricFrame.VramMHz), "显存频率", "MHz", 0, f => Valid(f.VramMHz));
        yield return new(Section.Extended, nameof(MetricFrame.FanPercent), "GPU 风扇转速", "%", 1, f => Valid(f.FanPercent, max: 100));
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
    }

    private static double? Valid(double? reading, double min = 0, double max = double.MaxValue) =>
        reading is double value && double.IsFinite(value) && value >= min && value <= max ? value : null;

    public int Count => _frames.Count;

    public void Reset()
    {
        _frames.Clear();
        _lastTime = default;
    }

    public void Add(MetricFrame frame)
    {
        if (frame.Time < _lastTime) Reset();
        while (_frames.TryPeek(out var oldest) && frame.Time - oldest.Time >= Window)
            _frames.Dequeue();
        if (_frames.Count == Capacity) _frames.Dequeue();

        // Snapshot the producer's mutable array. Do not guess a mapping after topology loss.
        var loads = frame.CoreLoads?.Length == _coreCount
            ? (double?[])frame.CoreLoads.Clone() : new double?[_coreCount];
        _frames.Enqueue(frame with { CoreLoads = loads, Sensors = IndexSensors(frame.Sensors) });
        _lastTime = frame.Time;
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
        var result = new List<MetricStatistic>(_statisticColumns.Length);
        foreach (var column in _statisticColumns)
        {
            double? current = null, minimum = null, maximum = null;
            int samples = 0;
            double mean = 0;
            foreach (var frame in _frames)
            {
                // Never substitute the previous sample for a gap in the latest frame.
                current = column.Read(frame);
                if (current is not double value) continue;
                if (minimum is null || value < minimum) minimum = value;
                if (maximum is null || value > maximum) maximum = value;
                mean += (value - mean) / ++samples;
            }
            result.Add(new(column.Key, column.Name, column.Unit, column.Decimals, current,
                minimum, maximum, samples == 0 ? null : mean, samples));
        }
        return result;
    }

    public string ToCsv()
    {
        var csv = new StringBuilder("Time");
        foreach (var column in _csvColumns) csv.Append(',').Append(column.Key);
        csv.Append("\r\n");
        foreach (var frame in _frames)
        {
            csv.Append(frame.Time.ToString("O", CultureInfo.InvariantCulture));
            foreach (var column in _csvColumns)
                csv.Append(',').Append(column.Read(frame)?.ToString("R", CultureInfo.InvariantCulture));
            csv.Append("\r\n");
        }
        return csv.ToString();
    }
}
