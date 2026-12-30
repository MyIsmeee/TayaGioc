namespace TayaGioc.Core;

/// <summary>Deterministic, synthetic counters. No threads, hardware access or workload.</summary>
public static class CoreTrialSample
{
    public static CoreTrial Create(bool adaptive = false)
    {
        const long hz = 10_000_000, duration = 12_000_000;
        var session = new Guid("3357e217-7f60-4317-9cca-12a20827ecc7");
        var map = Enumerable.Range(0, 6).Select(c => new CpuCoreMap(0, c * 2,
            [2 * c, 2 * c + 1], [(uint)c * 2, (uint)c * 2 + 1], c, 0)).ToArray();
        uint[] prior = new uint[334];
        var energy = new ulong[6];
        var loads = Enumerable.Repeat(new ProcessorTime(0, 0, 0), 12).ToArray();
        List<CorePulse> pulses = [];
        int[] passed = new int[12];
        long sequence = 0;
        for (int slot = 0; slot < (adaptive ? 60 : 36); slot++)
        {
            int lp = CoreTrialFile.LogicalAt(slot), core = lp / 2, round = slot / 12;
            if (adaptive && passed[lp] >= 2) continue;
            int i = pulses.Count;
            int mhz = 5220 + (lp * 17 + round * 23) % 128;
            bool noisy = i % 5 == 2 || i == 0 || adaptive && lp == 4 && round < 3;
            int other = (core + 2) % 6;
            long start = (i + 1) * hz * 4, stop = start + duration;
            var identity = new CpuThreadId(0, lp, (uint)lp, core, 0);
            long count = (91_000 + 17 * lp + round * 53) * 16384L;
            double Watts(int c, bool high) => 1 + .08 * c +
                (!high ? 0 : c == core ? 4.5 + .08 * round : noisy && c == other ? 7 : .025 * round);
            CoreCopy Copy(long tick, bool high, bool anchor = false)
            {
                uint[] data = new uint[334];
                data[0] = (uint)(3 * i + (anchor ? 1 : high ? 3 : 2));
                data[64] = BitConverter.SingleToUInt32Bits((high ? 47 : 34) + i % 7 * 2.5f);
                for (int c = 0; c < 6; c++)
                {
                    data[302 + c] = BitConverter.SingleToUInt32Bits((float)(Watts(c, high) * (i % 7 == 0 ? .99 : 1.017)));
                    data[326 + c] = BitConverter.SingleToUInt32Bits(high && c == core ? mhz / 1000f : 4.6f + .02f * c);
                }
                var copy = new CoreCopy(tick, tick + 2000, 1u << 22, 0x81, prior, data);
                prior = data;
                return copy;
            }
            EmiFrame Frame(long tick, bool high)
            {
                var meters = new EmiReading[6];
                for (int c = 0; c < meters.Length; c++)
                {
                    var time = (ulong)(tick + c);
                    long elapsed = sequence == 0 ? hz : sequence % 3 == 0 ? 16_000_000 - 100 :
                        high ? duration + 200 : duration - 100;
                    energy[c] += (ulong)Math.Round(elapsed * Watts(c, high) / .036);
                    meters[c] = new(5 - c, 0, 2, "模拟", "EMI", 1, $"RAPL_Package0_Core{c}_CORE",
                        tick + c, tick + c, energy[c], time);
                }
                return new(session, ++sequence, hz, meters);
            }
            ProcessorTime[] Advance(long ticks, Func<int, int> busy)
            {
                for (int k = 0; k < 12; k++)
                {
                    var b = loads[k];
                    long used = ticks * busy(k) / 100;
                    loads[k] = new(b.Idle + ticks - used, b.Kernel + ticks - used, b.User + used);
                }
                return [.. loads];
            }
            long idleStart = start - duration - 100;
            var anchor = Copy(idleStart - 4000, false, true);
            var idle = new CoreIdleWindow(idleStart, [.. loads], start - 100_100,
                Advance(duration - 100_000, k => i % 7 == 3 && k == lp ? 18 : 1));
            Advance(100_100, _ => 0);
            var begin = new CoreBoundary(start, identity, [.. loads], 0, 0, 1_000_000, start, 1_000_000, start);
            var end = new CoreBoundary(stop, identity,
                Advance(duration, k => k == lp ? 100 : noisy && k == other * 2 ? 85 : 1),
                0, duration, i == 11 ? null : (ulong)mhz * 1_200_000 + 1_000_000, stop, 4_560_000_000, stop);
            var pulse = new CorePulse(round, lp, Frame(idleStart + 100, false), Copy(start - 100_000, false),
                Frame(start - 100, false), begin, start, Copy(start + 11_920_000, true), stop, end,
                Frame(stop + 100, true), count, PowerPhaseFile.Advance(1, count))
            {
                IdleWindow = idle,
                Background = adaptive ? [new("模拟进程", false, idle.End, stop + 300, 0, noisy ? 9_000_000 : 300_000)] : null,
                Preparation = new(idleStart - 11_000_000, 0, anchor,
                    new(idle.End, (uint)(448 + i % 20) << 21), new(stop + 500, (uint)(504 + i % 16) << 21))
            };
            pulses.Add(pulse);
            if (adaptive && CoreQuality.Qualifies(pulse, lp ^ 1, hz)) passed[lp]++;
            Advance(16_000_000 - 100, _ => 0);
        }
        return new(adaptive ? 4 : 3, "Integer-LCG-v1 1 worker", "AMD Ryzen 5 9600X", new("AuthenticAMD", 26, 68, 0),
            0x00625700, SmuLayout.TableVersion, hz, map, [.. map], [.. pulses]);
    }
}
