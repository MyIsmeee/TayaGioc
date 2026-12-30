using System.Diagnostics;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.PawnIo;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

internal sealed record PlatformSnapshot(DateTimeOffset Time, uint? SmuVersion, uint? TableVersion, SmuLayout? Layout,
    Dictionary<uint, ulong> ByApic, Dictionary<uint, ulong?> Cap2ByApic, DdrChannel[] Channels,
    string CpuNote, string MemoryNote)
{
    // Host-side bounds on the SMU query, not a firmware sample timestamp.
    public DateTimeOffset? SmuQueryStart { get; init; }
    public DateTimeOffset? SmuQueryEnd { get; init; }
    public SmuConfiguration? Configuration { get; init; }
    public string ConfigurationNote { get; init; } = "";
}

// One explicit request in the existing, lease-holding CPU process. No address,
// register, command or driver path can be supplied through the worker pipe.
internal static class PlatformReader
{
    public static PlatformSnapshot? Read(string name)
    {
        if (CpuDetailsReader.CurrentSignature() is not { } signature || !signature.Matches9600X(name)) return null;
        var amd = new AmdFamily17();
        Dictionary<uint, ulong> caps = [];
        Dictionary<uint, ulong?> maxima = [];
        CpuCoreMap[] map = [];
        PlatformSnapshot Unavailable(string reason) =>
            new(DateTimeOffset.Now, null, null, null, caps, maxima, [], reason, reason);
        try
        {
            try
            {
                (caps, maxima, map) = CpuDetailsReader.ReadCppc(name,
                    () => amd.ReadMsr(0xc00102b0, out ulong v) ? v : null,
                    () => amd.ReadMsr(0xc00102b2, out ulong v) ? v : null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }

            // LHM opens Access_PCI. Hold the same recursive mutex across the
            // entire transaction, including AmdFamily17.ReadSmn and both reads.
            using var bus = Mutex.OpenExisting(@"Global\Access_PCI");
            bool acquired;
            try { acquired = bus.WaitOne(250); }
            catch (AbandonedMutexException)
            {
                bus.ReleaseMutex();
                acquired = false;
            }
            if (!acquired) return Unavailable("PCI 读取通道被占用，已跳过 SMU 与内存控制器。");
            try
            {
                var smuStart = DateTimeOffset.Now;
                var (firmware, table, layout, note) = ReadSmu(amd, name, new(signature, [], [], map),
                    out var config, out var configNote);
                var smuEnd = DateTimeOffset.Now;
                if (layout != null && signature.Stepping != 0) layout = layout with { PowerCandidates = null };
                List<DdrChannel> channels = [];
                for (int index = 0; index < 2; index++)
                {
                    uint start = index == 0 ? 0x50000u : 0x150000u;
                    try
                    {
                        if (DdrChannel.Read(index, offset => amd.ReadSmn(start + offset)) is { } channel)
                            channels.Add(channel);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { }
                }
                string memory = channels.Count == 2 ? "" : "缺失通道未启用、无法读取或两次读数不一致。";
                return new(DateTimeOffset.Now, firmware, table, layout, caps, maxima, channels.ToArray(), note, memory)
                {
                    SmuQueryStart = smuStart, SmuQueryEnd = smuEnd,
                    Configuration = config, ConfigurationNote = configNote
                };
            }
            finally { bus.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Unavailable("无法取得 PCI 读取通道，已跳过查询。");
        }
        finally { amd.Close(); }
    }

    private static (uint? Firmware, uint? Version, SmuLayout? Layout, string Note) ReadSmu(AmdFamily17 amd,
        string name, CpuDetails details, out SmuConfiguration? configuration, out string configurationNote)
    {
        configuration = null;
        configurationNote = "";
        RyzenSmu? smu = null;
        uint? firmware = null, table = null;
        try
        {
            smu = new RyzenSmu();
            uint version = smu.GetSmuVersion();
            if (version is > 0 and < uint.MaxValue) firmware = version;
            smu.ResolvePmTable(out uint id, out uint address);
            if (id is > 0 and < uint.MaxValue) table = id;
            if (table == null || address is 0 or uint.MaxValue)
                return (firmware, table, null, "未能读取 PM 表。");
            if (id != SmuLayout.TableVersion)
                return (firmware, table, null, "未识别的 PM 表版本，已跳过槽位解码。");
            var layout = ReadLayout(amd, smu, id, out _);
            if (layout != null)
                (configuration, configurationNote) = ConfigurationReader.Read(smu, name, details, firmware, id, layout);
            return (firmware, table, layout, layout == null ? "未能确认 PM 表更新、核心位图或时钟槽位。" : "");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (firmware, table, null, "SMU 接口不可用。");
        }
        finally { smu?.Close(); }
    }

    internal static SmuLayout? ReadLayout(AmdFamily17 amd, RyzenSmu smu, uint version, out long[] current,
        Action<CoreCopy>? record = null)
    {
        current = [];
        uint ccd = amd.ReadSmn(0x5d3bc);
        if (((ccd >> 22) & 3 & ~(ccd >> 30)) != 1) return null;
        uint fuse = amd.ReadSmn(0x304a03dc);
        // UpdatePmTable requests a fresh telemetry copy, with no tuning
        // parameters. The provider does not return status, so reject a stale copy.
        const int cells = SmuLayout.PrefixBytes / 8;
        long[] prior = smu.ReadPmTable(cells);
        long start = Stopwatch.GetTimestamp();
        smu.UpdatePmTable();
        long end = Stopwatch.GetTimestamp();
        current = smu.ReadPmTable(cells);
        var layout = SmuLayout.DecodeCopy(version, ccd, fuse, prior, current);
        if (layout == null || ccd != amd.ReadSmn(0x5d3bc) || fuse != amd.ReadSmn(0x304a03dc)) return null;
        record?.Invoke(new(start, end, ccd, fuse, MemoryMarshal.Cast<long, uint>(prior.AsSpan()).ToArray(),
            MemoryMarshal.Cast<long, uint>(current.AsSpan()).ToArray()));
        return layout;
    }
}
