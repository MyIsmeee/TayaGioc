using TayaGioc.Core;

static class PowerProbeSeriesTests
{
    private const ulong First = 0x1234_5678_0000_0001UL;

    private static SmuPowerEvidence Sample(float d3 = 42, float d7 = 0)
    {
        var prefix = new float[SmuLayout.PrefixBytes / sizeof(float)];
        prefix[2] = 88;
        prefix[3] = d3;
        prefix[7] = d7;
        return SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, prefix)!;
    }

    private sealed class Probe : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks + UtcOffset);
        private long ticks;
        public long UtcOffset;
        public int UnitCalls;
        public readonly List<long> Counters = [];
        public readonly List<long> Requests = [];
        public void Advance(int ms) => ticks += ms * TimeSpan.TicksPerMillisecond;

        public PowerProbeSeries Run(Func<int, SmuPowerEvidence?> table, Func<int, ulong?>? counter = null,
            Func<ulong?>? unit = null, int? pause = null, bool split = false) => PowerProbeSeries.Collect(
            () =>
            {
                UnitCalls++;
                return unit == null ? 0xA1003UL : unit();
            },
            () =>
            {
                int n = Counters.Count;
                Counters.Add(ticks);
                return counter == null ? First + ((ulong)n << 16) : counter(n);
            },
            () =>
            {
                Requests.Add(ticks);
                Advance(10);
                return table(Requests.Count - 1);
            },
            this, ms => Advance(ms == 840 && pause.HasValue ? pause.Value : ms), split);
    }

    public static void Run(Action<bool, string> check)
    {
        var full = new Probe();
        var series = full.Run(_ => Sample());
        check(PowerProbeSeries.Limit == 16 && full.UnitCalls == 1 && full.Counters.Count == 32 &&
            full.Requests.Count == 16 && series is { Frames.Count: 16, StopReason: null, EnergyPairs: 16,
                PositiveEnergyD3PositiveD7Zero: 16, Comparison.Frames: 16 },
            "Bound the series to one unit read, two counters per request and sixteen PM requests");
        check(series.UnitRaw == "0x00000000000A1003" && series.Frames[0] is
            { BeforeRaw: "0x1234567800000001", AfterRaw: "0x1234567800010001", Energy.DeltaCounts: 65536 } &&
            series.TickFrequency == full.TimestampFrequency && series.Frames.All(f =>
                f.Energy.Joules == 1 && f.Energy.AverageWatts == 1000d / 410),
            "Preserve full-width words and scale by elapsed counter time including the PM request");
        check(series.Frames.Select((f, i) => f.Index == i && f.BeforeTick == full.Counters[2 * i] &&
            f.AfterTick == full.Counters[2 * i + 1] && f.PmStartTick == full.Requests[i] &&
            f.BeforeTick < f.PmStartTick && f.PmEndTick - f.PmStartTick == TimeSpan.TicksPerMillisecond * 10 &&
            f.PmEndTick < f.AfterTick && f.PmStart == DateTimeOffset.UnixEpoch.AddTicks(f.PmStartTick) &&
            f.PmEnd == DateTimeOffset.UnixEpoch.AddTicks(f.PmEndTick) &&
            (i == 0 || f.PmStartTick - series.Frames[i - 1].PmEndTick >= series.TickFrequency)).All(ok => ok),
            "Bracket each PM request with actual counter reads and space requests from the previous end");

        var split = new Probe();
        var windows = split.Run(_ => Sample(), split: true);
        check(split.UnitCalls == 1 && split.Counters.Count == 64 && split.Requests.Count == 16 &&
            series.Frames.All(f => f.Split == null) && windows.Frames.Count == 16 &&
            windows.Frames.All(f => f.Split is { BeforeRequest.AverageWatts: 5, AfterRequest.AverageWatts: 5 } &&
                f.Split.PreEndTick == f.PmStartTick && f.Split.PostStartTick == f.PmEndTick &&
                f.Energy.Joules == 3),
            "Only explicit split mode reads two additional counters per request and excludes the intervening joule");
        var innerFailure = new Probe();
        var missing = innerFailure.Run(_ => Sample(), n => n == 1 ? null : First + ((ulong)n << 16), split: true);
        check(innerFailure.Counters.Count == 64 && missing.Frames[0] is { Energy.Joules: 3,
            Split: { PreEndRaw: null, BeforeRequest.Reason: not null, AfterRequest.Joules: 1 } },
            "A missing inner counter remains missing despite a valid outer bracket, without retries");
        var counterReset = new Probe();
        var reset = counterReset.Run(_ => Sample(), n => n == 2 ? First : First + ((ulong)n << 16), split: true);
        check(counterReset.Counters.Count == 4 && counterReset.Requests.Count == 1 &&
            reset is { StopReason: not null, Frames.Count: 1, EnergyPairs: 0 },
            "Stop on rollback between the two internal counter readings");
        var gapReset = new Probe();
        var between = gapReset.Run(_ => Sample(), n => First + (ulong)(n % 4), split: true);
        check(gapReset.Counters.Count == 5 && gapReset.Requests.Count == 1 &&
            between is { StopReason: not null, Frames.Count: 1 },
            "Stop before a second request when the counter moved back across the gap");

        // The two 200 ms brackets and a shortened pause put the next request exactly on either side.
        var early = new Probe();
        var shortGap = early.Run(_ => Sample(), pause: 599);
        check(early.Requests.Count == 1 && shortGap is { Frames.Count: 1, StopReason: not null, EnergyPairs: 1 },
            "A 999 ms end-to-start gap must stop before another PM read even when starts are 1009 ms apart");
        check(new Probe().Run(_ => Sample(), pause: 600).Frames.Count == 16,
            "Allow an exact one-second gap after a completed PM read");

        var mixed = new Probe();
        var partial = mixed.Run(i => i switch { 3 => Sample(0), 4 => Sample(42, 1), 5 => null, _ => Sample() },
            n => n switch { 2 => null, 5 => throw new IOException(), _ => First + (ulong)n });
        check(mixed.UnitCalls == 1 && mixed.Counters.Count == 12 && mixed.Requests.Count == 6 && partial is
            { Frames.Count: 6, StopReason: not null, EnergyPairs: 3, PositiveEnergyD3PositiveD7Zero: 1,
                Comparison: { Frames: 5, D3PositiveD7Zero: 3 } } &&
            partial.Frames[1] is { BeforeRaw: null, Energy.Reason: not null, Evidence: not null } &&
            partial.Frames[2] is { AfterRaw: null, Energy.Reason: not null, Evidence: not null } &&
            partial.Frames[5] is { Evidence: null, Reason: not null },
            "Keep PM-only frames on missing MSRs and count positive energy only with valid matching candidates");
        var failedUnit = new Probe();
        var noUnit = failedUnit.Run(_ => Sample(), unit: () => throw new IOException());
        check(failedUnit.UnitCalls == 1 && noUnit is { UnitRaw: null, EnergyPairs: 0, Comparison.Frames: 16,
            StopReason: null } && noUnit.Frames.All(f => f.Energy.Reason != null),
            "Do not retry a failed unit read or substitute an assumed exponent");

        var timeout = new Probe();
        var stopped = timeout.Run(i => i == 2 ? throw new TimeoutException("timeout") : Sample());
        check(timeout.Requests.Count == 3 && timeout.Counters.Count == 6 && stopped is
            { Frames.Count: 3, Comparison.Frames: 2, EnergyPairs: 2, StopReason: not null } &&
            stopped.Frames[2] is { Evidence: null, AfterRaw: not null, Reason: not null },
            "Preserve earlier samples and the final counter bracket on a PM timeout without retrying");
        var failed = new Probe().Run(_ => throw new IOException());
        check(failed is { Frames.Count: 1, StopReason: not null, Comparison: null, EnergyPairs: 0 },
            "A failed first PM request cannot produce a comparison");
        var rollback = new Probe();
        var reversed = rollback.Run(_ => { rollback.UtcOffset = -TimeSpan.TicksPerSecond; return Sample(); });
        check(reversed is { Frames.Count: 1, StopReason: not null, Comparison: null } &&
            reversed.Frames[0].PmEnd < reversed.Frames[0].PmStart && reversed.Frames[0].Evidence == null,
            "Discard a request whose UTC bounds run backward despite valid monotonic ticks");
        var ticks = new Probe();
        var backward = ticks.Run(_ => { ticks.Advance(-11); ticks.UtcOffset = TimeSpan.TicksPerSecond; return Sample(); });
        check(backward is { Frames.Count: 1, StopReason: not null, EnergyPairs: 0, Comparison: null } &&
            backward.Frames[0].PmEndTick < backward.Frames[0].PmStartTick,
            "Reject a backward monotonic reading even when the wall clock advances");
        var shifted = new Probe();
        var gap = shifted.Run(_ => Sample(), n =>
        {
            if (n == 2) shifted.UtcOffset = -2 * TimeSpan.TicksPerSecond;
            return First + (ulong)n;
        });
        check(shifted.Requests.Count == 1 && gap is { Frames.Count: 1, StopReason: not null },
            "Stop before another PM request on a between-frame UTC rollback");
    }
}
