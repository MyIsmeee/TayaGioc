using System.Text.Json;
using TayaGioc.Core;

internal static class CoreTrialTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var sample = Sample();
        var p = sample.Pulses[0];
        void Bad(CorePulse change, string label) =>
            reject(() => CoreTrialFile.Validate(sample with { Pulses = [change, .. sample.Pulses[1..]] }), label);

        reject(() => CoreTrialFile.Validate(sample with { SchemaVersion = 5 }), "Unknown core trial version");
        reject(() => CoreTrialFile.Validate(sample with { SchemaVersion = 4 }), "No adaptive metadata in v1");
        reject(() => CoreTrialFile.Validate(sample with { Pulses = sample.Pulses[..^1] }), "Partial run");
        reject(() => CoreTrialFile.Validate(sample with { Workload = "unknown" }), "Different workload");
        reject(() => CoreTrialFile.Validate(sample with { TickFrequency = long.MaxValue }), "Clock overflow");
        Bad(p with { Round = 1 }, "Out of order group");
        Bad(p with { Checksum = 0 }, "Invalid terminal value");
        Bad(p with { Iterations = 1 }, "Incomplete block");
        Bad(p with { Begin = p.Begin with { Processors = [] } }, "Missing per-LP counters");
        Bad(p with { Begin = p.Begin with { Processors = [null!, .. p.Begin.Processors[1..]] } }, "Null LP");
        Bad(p with { Begin = p.Begin with { Kernel = -1 } }, "Negative CPU time");
        Bad(p with { Finish = p.Finish with { AperfTick = p.Stop - 1 } }, "Counter timestamp outside boundary");
        Bad(p with { Before = p.Before with { SessionId = Guid.NewGuid() } }, "Mixed EMI sessions");
        Bad(p with { Idle = p.Idle with { Sequence = 0 } }, "Invalid EMI sequence");
        Bad(p with { After = p.After with { Frequency = 1000 } }, "Different QPC clocks");
        Bad(p with { After = p.After with { Readings = p.After.Readings.Select(r =>
            r with { EndQpc = r.StartQpc + 1 }).ToArray() } }, "Overlapping EMI device calls");
        Bad(p with { Stop = p.Stop - 1 }, "Short work window");
        Bad(p with { Low = p.Low with { End = p.Start + 1 } }, "Late low copy");
        Bad(p with { High = p.High with { Start = p.Start + 9_999_999 } }, "Too early in load");
        Bad(p with { High = p.High with { End = long.MaxValue } }, "Overflowing PM window");
        Bad(p with { Idle = p.Idle with { Readings = p.Idle.Readings.Select(r =>
            r with { StartQpc = p.Low.Start, EndQpc = p.Low.End }).ToArray() } }, "Inactive window too short");

        var v2 = WithIdle(sample);
        CoreTrialFile.Validate(v2);
        check(v2.Pulses.All(t => t.IdleWindow != null), "v2 includes 36 baseline windows");
        Bad(v2.Pulses[0], "A v1 record cannot claim pre-work counters");
        reject(() => CoreTrialFile.Validate(sample with { SchemaVersion = 2 }), "v2 requires all idle windows");
        void BadIdle(CoreIdleWindow change, string label) =>
            reject(() => CoreTrialFile.Validate(v2 with
            {
                Pulses = [v2.Pulses[0] with { IdleWindow = change }, .. v2.Pulses[1..]]
            }), label);
        var idle = v2.Pulses[0].IdleWindow!;
        BadIdle(idle with { Start = p.Start }, "Pre-work interval outside EMI");
        BadIdle(idle with { End = p.Low.Start + 1 }, "Pre-work interval overlaps PM");
        BadIdle(idle with { Before = [.. idle.Before.Skip(1)] }, "Incomplete idle LP array");
        BadIdle(idle with { After = [null!, .. idle.After[1..]] }, "Null idle counter");

        string file = Path.GetTempFileName();
        try
        {
            string json = JsonSerializer.Serialize(sample);
            File.WriteAllText(file, json);
            var read = CoreTrialFile.Open(file);
            check(read.Trial.Pulses.Length == 36 && read.Sha256.Length == 64 &&
                read.Trial.Pulses[0].High.Current.SequenceEqual(p.High.Current), "Core trace round trip");
            void Malformed(string text)
            {
                File.WriteAllText(file, text);
                reject(() => CoreTrialFile.Open(file), "Invalid raw trial");
            }
            Malformed(json.Replace("\"Round\":0", "\"Round\":0,\"Round\":0"));
            Malformed(json.Replace("\"Kernel\":0,", ""));
            Malformed(json.Insert(1, "\"Analysis\":{},"));
            Malformed("null");
            Malformed(new string(' ', 2 * 1024 * 1024 + 1));
            File.WriteAllBytes(file, [0xff, 0xfe]);
            reject(() => CoreTrialFile.Open(file), "Only accept UTF-8");
        }
        finally { File.Delete(file); }
    }

    internal static CoreTrial WithIdle(CoreTrial sample) => sample with
    {
        SchemaVersion = 2,
        Pulses = sample.Pulses.Select(p => p with
        {
            IdleWindow = new(p.Start - 12_000_000, Enumerable.Repeat(new ProcessorTime(0, 0, 0), 12).ToArray(),
                p.Low.Start, Enumerable.Repeat(new ProcessorTime(11_900_000, 11_900_000, 0), 12).ToArray())
        }).ToArray()
    };

    internal static CoreTrial Sample()
    {
        const long hz = 10_000_000;
        var map = Enumerable.Range(0, 6).Select(i => new CpuCoreMap(0, i * 2, [i * 2, i * 2 + 1],
            [(uint)i * 2, (uint)i * 2 + 1], i, 0)).ToArray();
        Guid session = Guid.NewGuid();
        long sequence = 0;
        uint[] prior = new uint[334];
        List<CorePulse> pulses = [];
        for (int i = 0; i < 36; i++)
        {
            int lp = CoreTrialFile.LogicalAt(i), target = lp / 2;
            long start = (i + 1) * 3 * hz, stop = start + 12_000_000;
            CoreCopy Copy(bool high, long tick)
            {
                uint[] data = new uint[334];
                data[0] = (uint)(2 * i + (high ? 2 : 1));
                data[64] = BitConverter.SingleToUInt32Bits(high ? 40 + i / 12 : 20);
                for (int c = 0; c < 6; c++)
                    data[326 + c] = BitConverter.SingleToUInt32Bits(high && c == target ? 5 : 3);
                var result = new CoreCopy(tick, tick + 100, 1 << 22, 0x81, [.. prior], data);
                prior = data;
                return result;
            }
            CoreBoundary Boundary(bool end)
            {
                long tick = end ? stop : start;
                long origin = i * 50_000_000L, dt = end ? 12_000_000 : 0;
                var processors = Enumerable.Range(0, 12).Select(c => new ProcessorTime(
                    origin + (c == lp ? 0 : dt), origin + (c == lp ? 0 : dt), origin + (c == lp ? dt : 0))).ToArray();
                return new(tick, new(0, lp, (uint)lp, target, 0), processors, 0, dt, (ulong)tick * 500,
                    tick, (ulong)tick * 380, tick);
            }
            EmiFrame Frame(long tick, int step)
            {
                var fields = Enumerable.Range(0, 6).Select(c =>
                {
                    ulong energy = (ulong)(i + 1) * 10_000_000_000 + (step > 0 ? 333_333_333UL : 0) +
                        (step == 2 ? (c == target ? 3_333_333_333UL : 333_333_333UL) : 0);
                    return new EmiReading(5 - c, 0, 2, "AMD", "RAPL", 1, $"RAPL_Package0_Core{c}_CORE",
                        tick, tick, energy, (ulong)tick);
                });
                return new(session, ++sequence, hz, fields.ToArray());
            }
            pulses.Add(new(i / 12, lp, Frame(start - 12_000_000, 0), Copy(false, start - 100_000),
                Frame(start, 1), Boundary(false), start, Copy(true, start + 10_900_000), stop,
                Boundary(true), Frame(stop, 2), 16384, 1847214081));
        }
        return new(1, "Integer-LCG-v1 1 worker", "AMD Ryzen 5 9600X", new("AuthenticAMD", 0x1a, 0x44, 0),
            0x00625700, SmuLayout.TableVersion, hz, map, [.. map], pulses.ToArray());
    }
}
