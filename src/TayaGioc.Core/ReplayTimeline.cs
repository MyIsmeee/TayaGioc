namespace TayaGioc.Core;

public enum ReplayMetric { Load, Temperature, PackagePower, EffectiveClock }

// Points are retained source samples. Connect is false at every break, even
// when the omitted interval is narrower than a single display bucket.
public readonly record struct ReplayVertex(int Position, double Fraction, double Value, bool Connect);
public sealed record ReplayTrace(IReadOnlyList<ReplayVertex> Points, double? Minimum, int? PeakPosition);

public sealed partial class MetricHistory
{
    public sealed partial class Replay
    {
        private readonly CoreRow[] _cores;
        private int[] _coreIndices = [];
        private int[] _channels = [];
        private ReplayTrace[] _traces = [];
        public int? LoadPeakPosition => Trace(ReplayMetric.Load).PeakPosition;
        public int? TemperaturePeakPosition => Trace(ReplayMetric.Temperature).PeakPosition;
        public TimeSpan GapThreshold { get; private set; }
        public int CoreCount => _cores.Length;
        public (int Group, int Core) CoreId(int index) => (_cores[index].Group, _cores[index].WindowsCore);
        public double? CoreLoad(int index) => _rows[Position].Values[_coreIndices[index]];
        public ReplayTrace Trace(ReplayMetric metric) => _traces[(int)metric];
        public double? ValueAt(int position, ReplayMetric metric) => _rows[position].Values[_channels[(int)metric]];
        public DateTimeOffset TimeAt(int position) => _rows[position].Time;

        public double FractionAt(int position)
        {
            long elapsed = (TimeAt(position) - Start).Ticks;
            long span = (End - Start).Ticks;
            return span == 0 ? .5 : (double)elapsed / span;
        }

        // Compare instants including offsets. The first of equally close samples
        // wins. The frame slider can still select every duplicate timestamp.
        public int NearestPosition(double fraction)
        {
            if (!double.IsFinite(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
            if (Start == End || fraction <= 0) return 0;
            long span = (End - Start).Ticks;
            long ticks = Math.Min(span, (long)Math.Round(Math.Min(1, fraction) * span));
            int LowerBound(long target)
            {
                int lo = 0, hi = Count - 1;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if ((TimeAt(mid) - Start).Ticks < target) lo = mid + 1;
                    else hi = mid;
                }
                return lo;
            }
            int right = LowerBound(ticks);
            if (right == 0) return 0;
            long leftTicks = (TimeAt(right - 1) - Start).Ticks;
            return ticks - leftTicks <= (TimeAt(right) - Start).Ticks - ticks ? LowerBound(leftTicks) : right;
        }

        private void IndexTimeline()
        {
            // Done once on the CSV import worker. Replay seeks never re-scan the file.
            var columns = History._csvColumns;
            int Find(string key) => Array.FindIndex(columns, c => c.Key == key);
            _channels = [Find(nameof(MetricFrame.CpuPercent)), Find(nameof(MetricFrame.CpuTempC)),
                Find(nameof(MetricFrame.PackageWatts)), Find(nameof(MetricFrame.EffectiveMHz))];
            _coreIndices = Enumerable.Range(0, columns.Length).Where(i => columns[i].Section == Section.Core).ToArray();

            var deltas = new List<long>(Count - 1);
            for (int i = 1; i < Count; i++)
            {
                long ticks = (TimeAt(i) - TimeAt(i - 1)).Ticks;
                if (ticks > 0) deltas.Add(ticks);
            }
            deltas.Sort();
            // Match the workbench's normal 1–3 s sampling range. The lower median
            // prevents a single pause in a short file from setting the cadence.
            long typical = deltas.Count == 0 ? 0 : deltas[(deltas.Count - 1) / 2];
            GapThreshold = TimeSpan.FromSeconds(Math.Clamp(typical / (double)TimeSpan.TicksPerSecond, 1, 3) * 1.8);
            _traces = Array.ConvertAll(_channels, BuildTrace);
        }

        private readonly record struct Sample(int Position, double Value, int Segment);

        private ReplayTrace BuildTrace(int column)
        {
            // Bound drawing cost independently of file length. Keep first, last and
            // both extrema in time order in each bucket, without averaging peaks.
            const int buckets = 1024;
            var points = new List<ReplayVertex>(Math.Min(Count, buckets * 4));
            int current = -1, segment = 0, previousSegment = -1;
            Sample first = default, low = default, high = default, last = default;
            int? peak = null;
            double? minimum = null;
            void Emit(Sample point)
            {
                if (points.Count != 0 && points[^1].Position == point.Position) return;
                points.Add(new(point.Position, FractionAt(point.Position), point.Value, point.Segment == previousSegment));
                previousSegment = point.Segment;
            }
            void Flush()
            {
                if (current < 0) return;
                Emit(first);
                if (low.Position < high.Position) { Emit(low); Emit(high); }
                else { Emit(high); Emit(low); }
                Emit(last);
            }

            for (int i = 0; i < Count; i++)
            {
                if (_rows[i].Values[column] is not double value) { segment++; continue; }
                if (i > 0 && TimeAt(i) - TimeAt(i - 1) > GapThreshold) segment++;
                if (peak is null || value > _rows[peak.Value].Values[column]) peak = i;
                if (minimum is null || value < minimum) minimum = value;
                int bucket = Math.Min((int)(FractionAt(i) * buckets), buckets - 1);
                var sample = new Sample(i, value, segment);
                if (current != bucket)
                {
                    Flush();
                    current = bucket;
                    first = low = high = sample;
                }
                last = sample;
                if (value < low.Value) low = sample;
                if (value > high.Value) high = sample;
            }
            Flush();
            return new(points.AsReadOnly(), minimum, peak);
        }
    }
}
