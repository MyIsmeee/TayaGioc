using System.Text.Json;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

internal static class PowerExperimentSample
{
    // Synthetic raw words and counters. Exercise the same bounded v2 reader as a file import.
    public static PowerExperiment Create()
    {
        int[] level = [19, 21, 28, 46, 58, 60, 53, 31, 22, 24, 38, 54, 51, 35, 21, 20];
        float[] powerGap = [0.25f, 0.5f, 1, 2, -1.5f, 0, 0.5f, -1, -2, -0.5f, 1, 1.5f, 0.5f, -1, -0.5f, 0.25f];
        float[] currentGap = [0.25f, 0.5f, 0.75f, 1.5f, 1, 0, 1.5f, -1, -1.5f, -0.5f, 1, 1, -0.75f, -1, -0.5f, 0.25f];
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        const ulong unit = 0x1000;
        ulong previousPost = 0x1234_5678_0000_0001UL;
        static ulong Counts(double watts, int ms) => (ulong)Math.Round(65536 * watts * ms / 1000);
        List<PowerProbeFrame> frames = [];
        for (int i = 0; i < level.Length; i++)
        {
            var table = new float[SmuLayout.PrefixBytes / sizeof(float)];
            int watts = level[i], previous = level[Math.Max(i - 1, 0)];
            table[3] = watts + powerGap[i];
            table[26] = watts;
            table[277] = watts + (previous - watts) * 0.12f;
            table[48] = i == 9 ? float.NaN : 1.125f;
            table[49] = 1;
            table[50] = watts - 8;
            table[9] = table[50] + currentGap[i];
            table[64] = i == 2 ? float.NaN : Math.Max(watts, previous) * 1.5f;
            var evidence = SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, table);

            long tick = 300 + i * 2000;
            var time = start.AddSeconds(2 * i);
            ulong pre = previousPost + Counts(watts, 1995);
            ulong before = pre - Counts(watts, 200);
            ulong post = pre + Counts(watts, 5);
            ulong after = post + Counts(watts, 200);
            previousPost = post;
            frames.Add(new(i, tick - 200, tick, tick + 5, tick + 205, time, time.AddMilliseconds(5),
                $"0x{before:X16}", $"0x{after:X16}", CcxEnergy.Measure(unit, before, after, 405), evidence, null)
            {
                Split = PowerProbeSplit.Measure(unit, before, pre, post, after,
                    tick - 200, tick, tick + 5, tick + 205, 1000)
            });
        }
        ulong package = 0, core = 0;
        var emi = frames.Select(f =>
        {
            int watts = level[f.Index];
            package += (ulong)watts * 555555556;
            core += (ulong)(watts - 12) * 250000000;
            long tick = f.PmEndTick + 10;
            ulong time = (ulong)f.Index * 20000000;
            return new EmiFrame(new Guid("fd1c0f56-0772-42ff-979c-8a6d70d82a77"), f.Index + 1, 1000,
            [
                new(0, 0, 2, "模拟", "EMI", 1, "RAPL_Package0_PKG", tick, tick + 1, package, time),
                new(0, 1, 2, "模拟", "EMI", 1, "RAPL_Package0_Core0_CORE", tick, tick + 1, core, time)
            ]);
        }).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            ReportType = "TayaGioc.PowerProbe", SchemaVersion = 2, Complete = true, CpuName = "AMD Ryzen 5 9600X",
            Signature = new CpuSignature("AuthenticAMD", 0x1A, 0x44, 0), SmuVersion = 0x00620102u,
            SmuLayout.TableVersion, DisabledMask = 0xC0, UnitRaw = $"0x{unit:X16}", TickFrequency = 1000,
            Frames = frames, EmiFrames = emi, StopReason = (string?)null
        });
        return PowerExperiment.Analyze(PowerProbeFile.Parse(bytes));
    }
}
