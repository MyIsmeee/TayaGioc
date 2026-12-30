using System.Diagnostics;
using System.IO;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;
using LibreHardwareMonitor.PawnIo;
using TayaGioc.Core;
using TayaGioc.Probes;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

// The two hardware modes run on a dedicated thread, never on the GUI or a pool thread.
// Keep the CPU lease for the full session, but release the PCI mutex between requests.
internal static class CoreProbeReader
{
    internal static int Run(string path, bool slots)
    {
        try
        {
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            byte[] bytes;
            try
            {
                var signature = CpuDetailsReader.CurrentSignature();
                if (signature is not { Stepping: 0 } || (uint)X86Base.CpuId(int.MinValue, 0).Eax < 0x80000026 ||
                    (X86Base.CpuId(int.MinValue + 7, 0).Edx & (1 << 14)) == 0)
                    throw new InvalidDataException("需要支持能量计数和扩展拓扑的 9600X B0。");
                string name = PowerProbeReader.Brand();
                if (!signature.Matches9600X(name)) throw new InvalidDataException("未匹配 9600X B0。");
                using var lease = CpuTelemetryLease.TryAcquire() ??
                    throw new IOException("CPU 采集通道不可用，请先结束其他 TayaGioc 本机监测。");
                var initial = Topology();
                using var emi = new EmiSession();
                var amd = new AmdFamily17();
                try
                {
                    bytes = slots ? JsonSerializer.SerializeToUtf8Bytes(Slots(amd, emi, signature, name))
                        : JsonSerializer.SerializeToUtf8Bytes(Counters(amd, emi, signature, initial));
                    if (bytes.Length > 2 * 1024 * 1024)
                        throw new InvalidDataException("采集原码超过离线读取的 2 MiB 上限。");
                }
                finally { amd.Close(); }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                JsonSerializer.Serialize(output, new { Complete = false, StopReason = ex.Message });
                Console.Error.WriteLine("采集已停止 · " + ex.Message);
                return 1;
            }
            output.Write(bytes);
            output.Flush(true);
            Console.WriteLine(slots ? "已记录 33 轮 PM 与 EMI 原码。" : "已记录 129 轮双侧核心计数与 EMI 原码。");
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("无法保存原码 · " + ex.Message);
            return 1;
        }
    }

    private static CpuCoreMap[] Topology()
    {
        var rows = CpuTopology.Read().Select(c =>
            new CoreRow(c.Group, c.WindowsCore, c.LogicalProcessors, c.CacheIndex)).ToArray();
        var map = CpuDetailsReader.ReadAsync(rows).GetAwaiter().GetResult().Map;
        if (map.Length != 6 || map.Any(c => c.Group != 0 || c.Die != 0 || c.Logical.Length != 2) ||
            !map.Select(c => c.AmdCore ?? -1).Order().SequenceEqual(Enumerable.Range(0, 6)) ||
            !map.SelectMany(c => c.Logical).Order().SequenceEqual(Enumerable.Range(0, 12)))
            throw new InvalidDataException("需要单组单 Die、六核十二线程的完整拓扑。");
        return map;
    }

    private static EmiFrame Energy(EmiSession meter)
    {
        var frame = meter.Read();
        EmiEnergy.Validate(frame);
        if (frame.Readings.Length is 0 or > 32 || frame.Readings.Any(r => r.Name.Length > 128))
            throw new InvalidDataException(frame.Reason ?? "EMI 通道数或名称不符合分核实验要求。");
        return frame;
    }

    private static CoreCounterCapture Counters(AmdFamily17 amd, EmiSession emi, CpuSignature signature,
        CpuCoreMap[] initial)
    {
        var order = initial.SelectMany(c => c.Logical.Select((lp, i) =>
            new CpuThreadId(c.Group, lp, c.Apic[i], c.AmdCore, c.Die))).OrderBy(id => id.Logical).ToArray();
        ulong[] units = new ulong[12];
        foreach (var id in order)
            CpuDetailsReader.ObserveCounter(id, () =>
            {
                if (!amd.ReadMsr(0xC0010299, out units[id.Logical]))
                    throw new IOException("未取得核心能量单位。");
            });
        if (units.Distinct().Count() != 1 || ((units[0] >> 8) & 31) != 16 || (units[0] & ~0x000F_1F0FUL) != 0)
            throw new InvalidDataException("能量单位或保留位不符合已核对的 9600X。");

        CoreCounterPoint Point(CpuThreadId id)
        {
            CoreCounterPoint? point = null;
            CpuDetailsReader.ObserveCounter(id, () =>
            {
                long start = Stopwatch.GetTimestamp();
                if (!amd.ReadMsr(0xC001029A, out ulong count)) throw new IOException("未取得核心能量计数。");
                point = new(id, start, count, Stopwatch.GetTimestamp());
            });
            return point!;
        }

        var rounds = new CoreCounterRound[129];
        for (int i = 0; i < rounds.Length; i++)
        {
            if (i > 0)
            {
                Thread.Sleep(1000);
                while (Stopwatch.GetTimestamp() - rounds[i - 1].After[^1].End < Stopwatch.Frequency)
                    Thread.Sleep(1);
            }
            var before = order.Select(Point).ToArray();
            var frame = Energy(emi);
            Array.Reverse(order);
            rounds[i] = new(before, frame, order.Select(Point).ToArray());
        }
        var capture = new CoreCounterCapture(Stopwatch.Frequency, signature, initial, Topology(), units, rounds);
        CoreCounters.Analyze(capture);
        return capture;
    }

    private static CoreSlotCapture Slots(AmdFamily17 amd, EmiSession emi, CpuSignature signature, string name)
    {
        using var bus = new Mutex(false, @"Global\Access_PCI");
        T Locked<T>(Func<T> read)
        {
            try
            {
                if (!bus.WaitOne(250)) throw new TimeoutException("PCI 读取通道被占用。");
            }
            catch (AbandonedMutexException)
            {
                bus.ReleaseMutex();
                throw new IOException("PCI 读取通道异常。");
            }
            try { return read(); }
            finally { bus.ReleaseMutex(); }
        }
        var smu = Locked(() => new RyzenSmu());
        try
        {
            var (fw, table) = Locked(() =>
            {
                uint version = smu.GetSmuVersion();
                smu.ResolvePmTable(out uint id, out uint address);
                if (version >> 16 != 0x62 || id != SmuLayout.TableVersion || address is 0 or uint.MaxValue)
                    throw new InvalidDataException("未匹配已核对的单 CCD 固件与 PM 表。");
                return (version, id);
            });
            var rounds = new CoreSlotRound[33];
            for (int i = 0; i < rounds.Length; i++)
            {
                if (i > 0) Thread.Sleep(1100);
                CoreCopy? copy = null;
                var layout = Locked(() => PlatformReader.ReadLayout(amd, smu, table, out _, value => copy = value));
                if (layout?.DisabledMask != 0x81 || copy == null ||
                    i > 0 && copy.Current.AsSpan().SequenceEqual(rounds[i - 1].Copy.Current))
                    throw new InvalidDataException("PM 表未更新或活动槽不符合实验要求。");
                rounds[i] = new(copy, Energy(emi));
            }
            var capture = new CoreSlotCapture(1, name, signature, fw, table, Stopwatch.Frequency, rounds);
            CoreSlots.Analyze(capture);
            return capture;
        }
        finally { smu.Close(); }
    }
}
