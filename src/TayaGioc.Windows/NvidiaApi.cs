using System.Runtime.InteropServices;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public sealed partial class NvidiaReader
{
    // Optional, serialized with NVML by the owning reader. Interface IDs and
    // layouts follow NVIDIA's public nvapi_interface.h, nvapi.h and nvapi_lite_common.h.
    private sealed class NvidiaApi : IDisposable
    {
        private nint _module, _gpu;
        private Lifecycle? _unload;
        private ReadValue? _tachometer;

        public NvidiaSample Attach(NvidiaSample sample, PciInfo pci)
        {
            try
            {
                _module = LoadLibraryExW(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"), 0, SearchSystem32);
                if (_module == 0 || !NativeLibrary.TryGetExport(_module, "nvapi_QueryInterface", out var address))
                    return sample;
                var query = Marshal.GetDelegateForFunctionPointer<Query>(address);
                T? Function<T>(uint id) where T : Delegate
                {
                    var pointer = query(id);
                    return pointer == 0 ? null : Marshal.GetDelegateForFunctionPointer<T>(pointer);
                }

                var initialize = Function<Lifecycle>(0x0150e828);
                var unload = Function<Lifecycle>(0xd22bdd7e);
                if (unload is null || initialize?.Invoke() != 0) return sample;
                _unload = unload;

                var enumerate = Function<EnumerateGpus>(0xe5ac921f);
                var busId = Function<ReadValue>(0x1be0b8e5);
                var slotId = Function<ReadValue>(0x2a0a350f);
                var identifiers = Function<ReadIds>(0x2ddfb66e);
                var handles = new nint[64]; // NVAPI_MAX_PHYSICAL_GPUS
                if (busId is null || slotId is null || identifiers is null ||
                    enumerate?.Invoke(handles, out var count) != 0 || count == 0 || count > handles.Length) return sample;

                // Enumeration order can differ. Reject incomplete or ambiguous mappings.
                var candidates = new NvidiaPciAddress[count];
                for (int i = 0; i < candidates.Length; i++)
                {
                    var handle = handles[i];
                    if (handle == 0 || busId(handle, out var bus) != 0 || slotId(handle, out var slot) != 0 ||
                        identifiers(handle, out var device, out var subsystem, out _, out _) != 0) return sample;
                    candidates[i] = new(bus, slot, device, subsystem);
                }
                var target = new NvidiaPciAddress(pci.Bus, pci.Device, pci.DeviceId, pci.SubsystemId);
                if (NvidiaFacts.MatchAdapter(pci.Domain, target, candidates) is not int index) return sample;
                _gpu = handles[index];

                _tachometer = Function<ReadValue>(0x5f608315); // NvAPI_GPU_GetTachReading
                var clocks = Function<ReadClocks>(0xdcb616c3); // NvAPI_GPU_GetAllClockFrequencies
                var size = Function<ReadValue>(0x46fbeb03); // NvAPI_GPU_GetPhysicalFrameBufferSize
                var memory = Function<ReadMemoryInfo>(0xc0599498); // NvAPI_GPU_GetMemoryInfoEx
                return sample with
                {
                    NvApiMatched = true,
                    BaseGraphicsMHz = GraphicsMHz(clocks, 1),
                    BoostGraphicsMHz = GraphicsMHz(clocks, 2),
                    PhysicalMemoryMiB = PhysicalMemory(size, memory)
                };
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException or BadImageFormatException
                or EntryPointNotFoundException or DllNotFoundException)
            {
                _gpu = 0;
                return sample;
            }
            finally
            {
                if (_gpu == 0) Dispose();
            }
        }

        public (int? Rpm, string? Note) Tachometer()
        {
            if (_gpu == 0) return (null, null);
            if (_tachometer is null) return (null, "缺少接口");
            int status = _tachometer(_gpu, out uint rpm);
            if (status != 0) return (null, status switch
            {
                -3 or -104 => "不支持",
                -10 => "请刷新",
                _ => $"错误 {status}"
            });
            return rpm <= int.MaxValue ? ((int)rpm, null) : (null, "读数无效");
        }

        private double? PhysicalMemory(ReadValue? size, ReadMemoryInfo? memory)
        {
            if (size?.Invoke(_gpu, out var kb) == 0 && kb is > 0 and < uint.MaxValue) return kb / 1024d;
            var info = new FrameBuffer { Version = (uint)Marshal.SizeOf<FrameBuffer>() | (1u << 16) };
            return memory?.Invoke(_gpu, ref info) == 0 && info.DedicatedBytes is > 0 and < ulong.MaxValue
                ? info.DedicatedBytes / 1048576d : null;
        }

        private double? GraphicsMHz(ReadClocks? read, uint type)
        {
            // NV_GPU_CLOCK_FREQUENCIES_VER_3 uses V2 layout, unlike NVML's version convention.
            var clocks = new ClockDomains { Version = (uint)Marshal.SizeOf<ClockDomains>() | (3u << 16), Type = type };
            return read?.Invoke(_gpu, ref clocks) == 0 && (clocks.GraphicsFlags & 1) != 0 &&
                clocks.GraphicsKHz is > 0 and < uint.MaxValue ? clocks.GraphicsKHz / 1000d : null;
        }

        public void Dispose()
        {
            _gpu = 0;
            _tachometer = null;
            _unload?.Invoke();
            _unload = null;
            if (_module != 0) NativeLibrary.Free(_module);
            _module = 0;
        }

        // Header + 32 pairs of uint32. Only the public graphics domain (index 0) is consumed.
        [StructLayout(LayoutKind.Sequential, Size = 8 + 32 * 8)]
        private struct ClockDomains { public uint Version, Type, GraphicsFlags, GraphicsKHz; }

        // NV_GPU_MEMORY_INFO_EX_V1 on Windows x64. Version + padding + nine uint64 values.
        [StructLayout(LayoutKind.Sequential, Pack = 8, Size = 8 + 9 * 8)]
        private struct FrameBuffer { public uint Version; public ulong DedicatedBytes; }

        private delegate nint Query(uint id);
        private delegate int EnumerateGpus([Out] nint[] handles, out uint count);
        private delegate int ReadIds(nint gpu, out uint device, out uint subsystem, out uint revision, out uint external);
        private delegate int ReadClocks(nint gpu, ref ClockDomains clocks);
        private delegate int ReadMemoryInfo(nint gpu, ref FrameBuffer memory);
    }
}
