using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using LibreHardwareMonitor.PawnIo;
using TayaGioc.Core;
using TayaGioc.Probes;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

// Only entered by the explicit hardware probe commands.
// Keep hardware queries synchronous on the lease-owning thread. Do not start
// Computer.Open or the normal sensor loop, which perform their own MSR reads.
internal static class PowerProbeReader
{
    internal static (object Report, bool Complete) Capture(bool split, bool includeEmi = false)
    {
        var signature = CpuDetailsReader.CurrentSignature();
        if (signature is not { Stepping: 0 } || (uint)X86Base.CpuId(int.MinValue, 0).Eax < 0x80000007)
            throw new InvalidDataException("需要支持能量计数器的 9600X B0。");
        string name = Brand();
        if (!signature.Matches9600X(name) || (X86Base.CpuId(int.MinValue + 7, 0).Edx & (1 << 14)) == 0)
            throw new InvalidDataException("未匹配 9600X B0 或未声明 RAPL 支持。");
        var cores = CpuTopology.Read();
        if (cores.Length != 6 || cores.Any(c => c.Group != 0 || c.LogicalProcessors.Length != 2) ||
            cores.SelectMany(c => c.LogicalProcessors).Distinct().Count() != 12)
            throw new InvalidDataException("需要单组 6 核 12 线程拓扑。");

        using var lease = CpuTelemetryLease.TryAcquire() ??
            throw new IOException("CPU 采集通道被占用或无权访问，尚未打开 PawnIO。请先结束其他 TayaGioc 本机监测。");
        using var bus = new Mutex(false, @"Global\Access_PCI");
        T WithBus<T>(Func<T> operation)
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
            try { return operation(); }
            finally { bus.ReleaseMutex(); }
        }

        var amd = new AmdFamily17();
        try
        {
            // The module itself reads the host bridge when it is opened.
            var smu = WithBus(() => new RyzenSmu());
            try
            {
                var (firmware, version) = WithBus(() =>
                {
                    uint fw = smu.GetSmuVersion();
                    smu.ResolvePmTable(out uint id, out uint address);
                    if (fw >> 16 != 0x62 || id != SmuLayout.TableVersion || address is 0 or uint.MaxValue)
                        throw new InvalidDataException("未匹配 Granite Ridge SMU 与单 CCD PM 表。");
                    return (fw, id);
                });

                byte? mask = null;
                long[]? last = null;
                List<PowerExtra>? extras = includeEmi ? [] : null;
                SmuPowerEvidence? ReadCopy()
                {
                    var (layout, current) = WithBus(() =>
                    {
                        var decoded = PlatformReader.ReadLayout(amd, smu, version, out var words);
                        return (decoded, words);
                    });
                    if (layout == null || (mask.HasValue && mask != layout.DisabledMask) ||
                        (last != null && current.AsSpan().SequenceEqual(last))) return null;
                    mask = layout.DisabledMask;
                    last = current;
                    if (extras != null)
                    {
                        var raw = MemoryMarshal.Cast<long, uint>(current.AsSpan());
                        extras.Add(new(extras.Count, raw[220], raw[278]));
                    }
                    return SmuPowerEvidence.FromPrefix(version, MemoryMarshal.Cast<long, float>(current.AsSpan()));
                }

                using var meter = includeEmi ? new EmiSession() : null;
                List<EmiFrame>? energy = includeEmi ? [] : null;
                string? failure = null;
                void ReadEnergy()
                {
                    if (failure != null) return;
                    try
                    {
                        var round = meter!.Read();
                        if (round.Readings.Length > 32 || round.Readings.Any(r => r.Name.Length > 128))
                            failure = "EMI 通道数或名称长度超出实验文件预算，未继续记录。";
                        else energy!.Add(round);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        failure = "EMI 会话意外中止，后续轮次未采集。";
                    }
                }
                var series = PowerProbeSeries.Collect(
                    () => amd.ReadMsr(0xC0010299, out ulong unit) ? unit : null,
                    () => amd.ReadMsr(0xC001029B, out ulong count) ? count : null,
                    ReadCopy, TimeProvider.System, Thread.Sleep, split, includeEmi ? ReadEnergy : null);
                bool complete = series.Frames.Count == PowerProbeSeries.Limit && series.StopReason == null &&
                    series.EnergyPairs == PowerProbeSeries.Limit && (!split || series.Frames.All(f =>
                        f.Split is { BeforeRequest.Joules: > 0, AfterRequest.Joules: > 0 }));
                if (energy != null)
                {
                    int valid = 0;
                    for (int i = 1; i < energy.Count; i++)
                        valid += EmiEnergy.Difference(energy[i - 1], energy[i]).Count(r => r.Watts.HasValue);
                    Console.WriteLine($"EMI 已记录 {energy.Count} 轮，{valid} 个有效通道区间。" +
                        (failure ?? energy.FirstOrDefault()?.Reason ?? ""));
                }
                return (new
                {
                    ReportType = "TayaGioc.PowerProbe", SchemaVersion = split ? 2 : 1, Complete = complete,
                    CpuName = name, Signature = signature, SmuVersion = firmware, TableVersion = version,
                    DisabledMask = mask, series.UnitRaw, series.TickFrequency, series.Frames, series.Comparison,
                    series.EnergyPairs, series.PositiveEnergyD3PositiveD7Zero, series.Scope, series.StopReason,
                    EmiFrames = energy, EmiFailure = failure, ExtraWords = extras
                }, complete);
            }
            finally { smu.Close(); }
        }
        finally { amd.Close(); }
    }

    internal static string Brand()
    {
        Span<int> brand = stackalloc int[12];
        for (int i = 0; i < 3; i++)
        {
            var id = X86Base.CpuId(int.MinValue + 2 + i, 0);
            brand[4 * i] = id.Eax;
            brand[4 * i + 1] = id.Ebx;
            brand[4 * i + 2] = id.Ecx;
            brand[4 * i + 3] = id.Edx;
        }
        return Encoding.ASCII.GetString(MemoryMarshal.AsBytes(brand)).Trim('\0', ' ');
    }
}
