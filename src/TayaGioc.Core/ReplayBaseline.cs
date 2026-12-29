namespace TayaGioc.Core;

// Samples and peak include isolated readings. Only connected intervals contribute
// to the time-weighted average and to the package energy estimate.
public sealed record BaselineMetric(int Samples, double? Average, double? Peak, double CoveredSeconds);

public sealed record ReplayBaseline(
    int First, int Last, DateTimeOffset Start, DateTimeOffset End,
    BaselineMetric Load, BaselineMetric Temperature, BaselineMetric PackagePower,
    BaselineMetric EffectiveClock, double? EnergyJoules);

public sealed partial class MetricHistory
{
    public sealed partial class Replay
    {
        /// <summary>Measure an inclusive range of original CSV frames without moving the replay cursor.</summary>
        public ReplayBaseline Measure(int first, int last, CancellationToken token = default)
        {
            if ((uint)first >= Count) throw new ArgumentOutOfRangeException(nameof(first));
            if (last < first || last >= Count) throw new ArgumentOutOfRangeException(nameof(last));

            var load = new Measurement();
            var temperature = new Measurement();
            var power = new Measurement();
            var clock = new Measurement();
            var previous = TimeAt(first);
            for (int i = first; i <= last; i++)
            {
                token.ThrowIfCancellationRequested();
                var time = TimeAt(i);
                var interval = time - previous;
                previous = time;
                if (interval > GapThreshold) interval = TimeSpan.Zero;
                load.Add(ValueAt(i, ReplayMetric.Load), interval);
                temperature.Add(ValueAt(i, ReplayMetric.Temperature), interval);
                power.Add(ValueAt(i, ReplayMetric.PackagePower), interval);
                clock.Add(ValueAt(i, ReplayMetric.EffectiveClock), interval);
            }
            return new(first, last, TimeAt(first), TimeAt(last), load.Result(), temperature.Result(),
                power.Result(), clock.Result(), power.Integral);
        }

        private sealed class Measurement
        {
            private int _samples;
            private double? _peak, _previous;
            private TimeSpan _covered;
            private double _integral;
            public double? Integral => _covered == TimeSpan.Zero ? null : _integral;

            public void Add(double? reading, TimeSpan interval)
            {
                if (reading is double value)
                {
                    _samples++;
                    if (_peak is null || value > _peak) _peak = value;
                    if (interval > TimeSpan.Zero && _previous is double prior)
                    {
                        _covered += interval;
                        _integral += (prior + value) * .5 * interval.TotalSeconds;
                    }
                }
                // A missing frame breaks this metric only. A repeated timestamp
                // contributes no duration but starts the next adjacent interval.
                _previous = reading;
            }

            public BaselineMetric Result() => new(_samples,
                _covered == TimeSpan.Zero ? null : _integral / _covered.TotalSeconds, _peak, _covered.TotalSeconds);
        }
    }
}
