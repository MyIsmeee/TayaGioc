using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using TayaGioc.Core;
using TayaGioc.Probes;

namespace TayaGioc.Windows;

public static class CpuDetailsReader
{
    // CPUID is local to the executing logical processor. Never pin a dispatcher
    // or a reusable pool thread, even briefly. No process affinity is changed.
    public static Task<CpuDetails> ReadAsync(IReadOnlyList<CoreRow> cores) =>
        Task.Factory.StartNew(() => Read(cores), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // Stay on the same pinned thread for the APIC observation and both reads.
    // A missing CAP2 must not erase the independent CAP1 field.
    public static (Dictionary<uint, ulong> Cap1, Dictionary<uint, ulong?> Cap2, CpuCoreMap[] Map) ReadCppc(
        string name, Func<ulong?> readCapability, Func<ulong?> readMaximum)
    {
        if (CurrentSignature() is not { } signature || !signature.Matches9600X(name) ||
            (uint)X86Base.CpuId(int.MinValue, 0).Eax < 0x8000001e ||
            (X86Base.CpuId(int.MinValue + 8, 0).Ebx & (1 << 27)) == 0) return ([], [], []);
        var cores = CpuTopology.Read();
        if (cores.Length != 6 || cores.Any(c => c.Group != 0 || c.LogicalProcessors.Length != 2)) return ([], [], []);
        Dictionary<uint, ulong> byApic = [];
        Dictionary<uint, ulong?> maxima = [];
        var rows = cores.Select(c => new CoreRow(c.Group, c.WindowsCore, c.LogicalProcessors, c.CacheIndex)).ToArray();
        var map = ReadMap(rows, signature, X86Base.CpuId(0, 0).Eax, apic =>
        {
            if (readCapability() is not ulong value || !byApic.TryAdd(apic, value) || signature.Stepping != 0) return;
            try { maxima[apic] = readMaximum(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { maxima[apic] = null; }
        });
        return map.Length == 6 && byApic.Count == 12 ? (byApic, maxima, map) : ([], [], map);
    }

    public static CpuSignature? CurrentSignature()
    {
        if (!X86Base.IsSupported) return null;
        var (max, ebx, ecx, edx) = X86Base.CpuId(0, 0);
        if (max < 1) return null;
        byte[] id = [.. BitConverter.GetBytes(ebx), .. BitConverter.GetBytes(edx), .. BitConverter.GetBytes(ecx)];
        return CpuSignature.Decode(Encoding.ASCII.GetString(id), X86Base.CpuId(1, 0).Eax);
    }

    private static CpuDetails Read(IReadOnlyList<CoreRow> cores)
    {
        var caches = ReadCaches();
        var signature = CurrentSignature();
        if (signature == null) return new(null, [], caches, []);
        return new(signature, Extensions(), caches, ReadMap(cores, signature, X86Base.CpuId(0, 0).Eax));
    }

    private static string[] Extensions()
    {
        // Deliberately report instructions enabled for this .NET process.
        List<string> names = [];
        if (Sse2.IsSupported) names.Add("SSE2");
        if (Sse3.IsSupported) names.Add("SSE3");
        if (Ssse3.IsSupported) names.Add("SSSE3");
        if (Sse41.IsSupported) names.Add("SSE4.1");
        if (Sse42.IsSupported) names.Add("SSE4.2");
        if (Avx.IsSupported) names.Add("AVX");
        if (Avx2.IsSupported) names.Add("AVX2");
        if (Avx512F.IsSupported) names.Add("AVX-512F");
        if (Fma.IsSupported) names.Add("FMA");
        if (Aes.IsSupported) names.Add("AES");
        if (Bmi1.IsSupported) names.Add("BMI1");
        if (Bmi2.IsSupported) names.Add("BMI2");
        return names.ToArray();
    }

    private static CpuCache[] ReadCaches()
    {
        byte[] data = [];
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int length = data.Length;
            if (GetLogicalProcessorInformationEx(2, data, ref length))
                return length > 0 && length <= data.Length ? CpuDetails.ParseCaches(data.AsSpan(0, length)) : [];
            if (Marshal.GetLastWin32Error() != 122 || length <= data.Length || length > 16 * 1024 * 1024) break;
            data = new byte[length];
        }
        return [];
    }

    private static CpuCoreMap[] ReadMap(IReadOnlyList<CoreRow> cores, CpuSignature signature, int max,
        Action<uint>? observe = null)
    {
        var observations = new List<CpuThreadId>();
        foreach (var core in cores)
        foreach (int logical in core.LogicalProcessors)
        {
            var sample = Pinned(signature, max, core.Group, logical, id => observe?.Invoke(id.Apic));
            if (sample == null) return [];
            observations.Add(sample);
        }
        return CpuDetails.MapThreads(cores, observations);
    }

    private static CpuThreadId? Pinned(CpuSignature signature, int max, int group, int logical,
        Action<CpuThreadId> observe)
    {
        if (group is < 0 or > ushort.MaxValue || logical is < 0 or >= 64) return null;
        nint thread = GetCurrentThread();
        var requested = new GroupAffinity { Group = (ushort)group, Mask = 1UL << logical };
        if (!SetThreadGroupAffinity(thread, in requested, out var original)) return null;
        bool restored;
        CpuThreadId? sample;
        try
        {
            GetCurrentProcessorNumberEx(out var cpu);
            if (cpu.Group != group || cpu.Number != logical) return null;
            sample = ReadThread(signature, max, group, logical);
            if (sample != null) observe(sample);
        }
        finally { restored = SetThreadGroupAffinity(thread, in original, out _); }
        return restored ? sample : null;
    }

    // Dedicated synchronous experiment thread only. Bind and restore for every point.
    public static void ObserveCounter(CpuThreadId expected, Action read)
    {
        if (Thread.CurrentThread.IsThreadPoolThread || expected.Group != 0 ||
            expected.Logical is < 0 or >= 12 || expected.AmdCore == null || expected.Die != 0 ||
            CurrentSignature() is not { Vendor: "AuthenticAMD", Family: 0x1a, Model: 0x44, Stepping: 0 } signature)
            throw new InvalidDataException("分核计数需要 9600X B0 与单独的采集线程。");
        var identity = Pinned(signature, X86Base.CpuId(0, 0).Eax, 0, expected.Logical, id =>
        {
            if (id != expected) throw new InvalidDataException("当前逻辑处理器的 APIC 或核心身份不符。");
            read();
        });
        if (identity == null) throw new IOException("工作线程绑定、拓扑核对或恢复失败。");
    }

    private static CpuThreadId? ReadThread(CpuSignature signature, int max, int group, int logical)
    {
        // Use full APIC IDs, never the eight-bit legacy ID in leaf 1.
        uint? apic = null, die = null;
        int? amdCore = null;
        if (max >= 0x0b)
        {
            var topology = X86Base.CpuId(0x0b, 0);
            if ((topology.Ebx & 0xffff) > 0 && ((topology.Ecx >> 8) & 255) == 1)
                apic = (uint)topology.Edx;
        }
        if (signature.Vendor == "AuthenticAMD" && signature.Family >= 0x17)
        {
            uint extended = (uint)X86Base.CpuId(int.MinValue, 0).Eax;
            if (extended >= 0x8000001e && (X86Base.CpuId(int.MinValue + 1, 0).Ecx & (1 << 22)) != 0)
            {
                var ids = X86Base.CpuId(int.MinValue + 0x1e, 0);
                if (apic.HasValue && apic != (uint)ids.Eax) return null;
                apic = (uint)ids.Eax;
                amdCore = ids.Ebx & 255;
            }
            if (extended >= 0x80000026)
            {
                // AMD APM vol. 3, CPUID Fn8000_0026. Die is a topology domain,
                // not an index into LHM CCD temperatures or a firmware slot.
                for (int level = 0; level < 8; level++)
                {
                    var topo = X86Base.CpuId(int.MinValue + 0x26, level);
                    int type = (topo.Ecx >> 8) & 255;
                    if (type == 0 || (topo.Ebx & 0xffff) == 0) break;
                    if (apic.HasValue && apic != (uint)topo.Edx) return null;
                    apic = (uint)topo.Edx;
                    if (type == 3) die = (uint)topo.Edx >> (topo.Eax & 31);
                }
            }
        }
        return apic.HasValue ? new(group, logical, apic.Value, amdCore, die) : null;
    }

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct GroupAffinity { public ulong Mask; public ushort Group; }

    [StructLayout(LayoutKind.Sequential, Size = 4)]
    private struct ProcessorNumber { public ushort Group; public byte Number; }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relation, [Out] byte[] buffer, ref int size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool SetThreadGroupAffinity(nint thread, in GroupAffinity requested, out GroupAffinity original);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void GetCurrentProcessorNumberEx(out ProcessorNumber cpu);
}
