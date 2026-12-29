using System.Runtime.InteropServices;
using System.Text;

namespace TayaGioc.Windows;

public sealed record NvidiaSample(
    string Name, double? TemperatureC, double? PowerW, int? GraphicsMHz,
    int? UtilizationPercent, ulong? UsedBytes, ulong? TotalBytes, string Note)
{
    /// <summary>Subset of UsedBytes reserved by the system. Unknown on NVML v1.</summary>
    public ulong? ReservedBytes { get; init; }
    public string? DriverVersion { get; init; }
    public string? Vbios { get; init; }
    public string? Architecture { get; init; }
    public string? ComputeCapability { get; init; }
    public string? PciBusId { get; init; }
    public int? PcieGeneration { get; init; }
    public int? PcieWidth { get; init; }
    public int? MaxPcieGeneration { get; init; }
    public int? MaxPcieWidth { get; init; }
    public int? MemoryBusWidthBits { get; init; }
    public int? MemoryMHz { get; init; }
    public int? MaxGraphicsMHz { get; init; }
    public int? MaxMemoryMHz { get; init; }
    public int? FanPercent { get; init; }
    public int? EncoderPercent { get; init; }
    public int? DecoderPercent { get; init; }
    public double? PowerLimitW { get; init; }
    public int? CudaCores { get; init; }
}

/// <summary>Read-only NVML monitor. Keep one instance per live session.</summary>
public sealed class NvidiaReader : IDisposable
{
    private const uint SearchSystem32 = 0x800;
    private const uint GpuDie = 0, GraphicsClock = 0, MemoryClock = 2;
    private readonly object _gate = new();
    private nint _library, _device;
    private bool _initialized, _disposed;
    private string _error = "";
    private NvidiaSample _identity = Empty("");
    private Lifecycle? _shutdown;
    private ReadDomain? _temperature, _clock;
    private ReadValue? _power, _powerLimit, _fan, _pcieGeneration, _pcieWidth;
    private ReadCodec? _encoder, _decoder;
    private ReadActivity? _activity;
    private ReadMemory? _memory;
    private ReadMemoryV2? _memoryV2;

    public NvidiaSample Read()
    {
        lock (_gate)
        {
            if (_disposed) return Empty("显卡采集已停止。");
            if (_error.Length != 0) return Empty(_error);
            try
            {
                if (_device == 0)
                {
                    _error = Connect();
                    if (_error.Length != 0)
                    {
                        Disconnect();
                        return Empty(_error);
                    }
                }

                // Absent exports and unsupported queries affect only their own field.
                double? temperature = Domain(_temperature, GpuDie);
                double? watts = Value(_power) / 1000d;
                int? mhz = Domain(_clock, GraphicsClock);
                int? utilization = _activity?.Invoke(_device, out var u) == 0
                    && u.Gpu <= 100 ? (int)u.Gpu : null;
                var (used, total, reserved) = MemoryUsage();

                bool complete = _identity.Name.Length > 0 && temperature.HasValue && watts.HasValue &&
                    mhz.HasValue && utilization.HasValue && total.HasValue;
                return _identity with
                {
                    TemperatureC = temperature, PowerW = watts, GraphicsMHz = mhz,
                    UtilizationPercent = utilization, UsedBytes = used, TotalBytes = total, ReservedBytes = reserved,
                    PcieGeneration = Value(_pcieGeneration), PcieWidth = Value(_pcieWidth),
                    MemoryMHz = Domain(_clock, MemoryClock), FanPercent = Value(_fan),
                    EncoderPercent = Codec(_encoder), DecoderPercent = Codec(_decoder),
                    PowerLimitW = Value(_powerLimit) / 1000d,
                    Note = complete ? "" : "部分显卡读数不可用。"
                };
            }
            catch (Exception ex) when (ex is ExternalException or DllNotFoundException
                or EntryPointNotFoundException or BadImageFormatException or ArgumentException)
            {
                _error = "无法访问 NVIDIA 驱动的监控接口。";
                Disconnect();
                return Empty(_error);
            }
        }
    }

    private string Connect()
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(Environment.SystemDirectory))
            return "未找到 Windows 系统目录。";
        // Use an absolute path and limit dependency resolution to System32 as well.
        _library = LoadLibraryExW(Path.Combine(Environment.SystemDirectory, "nvml.dll"), 0, SearchSystem32);
        if (_library == 0) return "系统 NVIDIA 监控库不可用。";

        var init = Export<Lifecycle>("nvmlInit_v2");
        _shutdown = Export<Lifecycle>("nvmlShutdown");
        var getDevice = Export<GetDevice>("nvmlDeviceGetHandleByIndex_v2");
        if (init is null || _shutdown is null || getDevice is null) return "NVIDIA 监控库版本不兼容。";
        if (init() != 0) return "NVIDIA 监控接口初始化失败。";
        _initialized = true;
        if (getDevice(0, out _device) != 0 || _device == 0) return "未检测到可读取的 NVIDIA 显卡。";

        _identity = ReadIdentity();
        _temperature = Export<ReadDomain>("nvmlDeviceGetTemperature");
        _power = Export<ReadValue>("nvmlDeviceGetPowerUsage");
        _powerLimit = Export<ReadValue>("nvmlDeviceGetPowerManagementLimit");
        _fan = Export<ReadValue>("nvmlDeviceGetFanSpeed");
        _pcieGeneration = Export<ReadValue>("nvmlDeviceGetCurrPcieLinkGeneration");
        _pcieWidth = Export<ReadValue>("nvmlDeviceGetCurrPcieLinkWidth");
        _encoder = Export<ReadCodec>("nvmlDeviceGetEncoderUtilization");
        _decoder = Export<ReadCodec>("nvmlDeviceGetDecoderUtilization");
        _clock = Export<ReadDomain>("nvmlDeviceGetClockInfo");
        _activity = Export<ReadActivity>("nvmlDeviceGetUtilizationRates");
        _memoryV2 = Export<ReadMemoryV2>("nvmlDeviceGetMemoryInfo_v2");
        _memory = Export<ReadMemory>("nvmlDeviceGetMemoryInfo");
        return "";
    }

    private (ulong? Used, ulong? Total, ulong? Reserved) MemoryUsage()
    {
        var m = new MemoryV2 { Version = (uint)Marshal.SizeOf<MemoryV2>() | (2u << 24) };
        if (_memoryV2?.Invoke(_device, ref m) == 0 &&
            m.Total is > 0 and < ulong.MaxValue && m.Free <= m.Total)
        {
            // Some drivers report v2.Used excluding Reserved despite the API text.
            // Validate the accounting within one sample and keep UsedBytes inclusive.
            ulong occupied = m.Total - m.Free;
            if (m.Reserved <= occupied && (m.Used == occupied || m.Used == occupied - m.Reserved))
                return (occupied, m.Total, m.Reserved);
        }
        if (_memory?.Invoke(_device, out var legacy) == 0 &&
            legacy.Total is > 0 and < ulong.MaxValue && legacy.Used <= legacy.Total)
            return (legacy.Used, legacy.Total, null);
        return (null, null, null);
    }

    // Read hardware identity and link limits once. Actual PCIe negotiation and
    // power limits can change during a session and are sampled above.
    private NvidiaSample ReadIdentity()
    {
        var maxClock = Export<ReadDomain>("nvmlDeviceGetMaxClockInfo");
        var driver = new byte[128];
        var capability = Export<ReadCapability>("nvmlDeviceGetCudaComputeCapability");
        var pci = Export<ReadPci>("nvmlDeviceGetPciInfo_v3");
        return Empty("") with
        {
            Name = DeviceText("nvmlDeviceGetName") ?? "",
            DriverVersion = Export<ReadDriver>("nvmlSystemGetDriverVersion")?.Invoke(driver, (uint)driver.Length) == 0
                ? Decode(driver) : null,
            Vbios = DeviceText("nvmlDeviceGetVbiosVersion"),
            Architecture = Value(Export<ReadValue>("nvmlDeviceGetArchitecture")) switch
            {
                2 => "Kepler", 3 => "Maxwell", 4 => "Pascal", 5 => "Volta",
                6 => "Turing", 7 => "Ampere", 8 => "Ada", 9 => "Hopper",
                10 => "Blackwell", 11 => "DLA", 12 => "DLA2", 13 => "Rubin",
                15 => "NPU3", _ => null
            },
            ComputeCapability = capability?.Invoke(_device, out var major, out var minor) == 0 &&
                major > 0 && minor >= 0 ? $"{major}.{minor}" : null,
            PciBusId = pci?.Invoke(_device, out var info) == 0 && !string.IsNullOrWhiteSpace(info.BusId)
                ? info.BusId : null,
            MaxPcieGeneration = Value(Export<ReadValue>("nvmlDeviceGetMaxPcieLinkGeneration")),
            MaxPcieWidth = Value(Export<ReadValue>("nvmlDeviceGetMaxPcieLinkWidth")),
            MemoryBusWidthBits = Value(Export<ReadValue>("nvmlDeviceGetMemoryBusWidth")),
            CudaCores = Value(Export<ReadValue>("nvmlDeviceGetNumGpuCores")),
            MaxGraphicsMHz = Domain(maxClock, GraphicsClock),
            MaxMemoryMHz = Domain(maxClock, MemoryClock)
        };
    }

    private string? DeviceText(string symbol)
    {
        var buffer = new byte[256];
        return Export<ReadText>(symbol)?.Invoke(_device, buffer, (uint)buffer.Length) == 0
            ? Decode(buffer) : null;
    }

    private static string? Decode(byte[] bytes)
    {
        var end = Array.IndexOf(bytes, (byte)0);
        if (end <= 0) return null;
        var text = Encoding.UTF8.GetString(bytes, 0, end).Trim();
        return text.Length == 0 ? null : text;
    }

    private int? Value(ReadValue? query) =>
        query?.Invoke(_device, out var v) == 0 && v <= int.MaxValue ? (int)v : null;

    private int? Domain(ReadDomain? query, uint domain) =>
        query?.Invoke(_device, domain, out var v) == 0 && v <= int.MaxValue ? (int)v : null;

    private int? Codec(ReadCodec? query) =>
        query?.Invoke(_device, out var percent, out _) == 0 && percent <= 100 ? (int)percent : null;

    private T? Export<T>(string name) where T : Delegate =>
        NativeLibrary.TryGetExport(_library, name, out var address)
            ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;

    private static NvidiaSample Empty(string note) => new("", null, null, null, null, null, null, note);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Disconnect();
        }
    }

    private void Disconnect()
    {
        if (_initialized) _shutdown!();
        _initialized = false;
        _device = 0;
        if (_library != 0) NativeLibrary.Free(_library);
        _library = 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct Activity { public uint Gpu, Memory; }

    // nvmlMemory_t (v1), all fields in bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct Memory { public ulong Total, Free, Used; }

    // nvmlMemory_v2_t: four bytes of padding after version, sizeof=40 on x64.
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct MemoryV2
    {
        public uint Version;
        public ulong Total, Reserved, Free, Used;
    }

    // nvmlPciInfo_t for nvmlDeviceGetPciInfo_v3. Fixed ASCII arrays surround
    // five uint32 values. The 32-byte bus ID starts at byte 36 (68 bytes total).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct PciInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string? LegacyBusId;
        public uint Domain, Bus, Device, DeviceId, SubsystemId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? BusId;
    }

    private delegate int Lifecycle();
    private delegate int GetDevice(uint index, out nint device);
    private delegate int ReadDriver([Out] byte[] version, uint length);
    private delegate int ReadText(nint device, [Out] byte[] text, uint length);
    private delegate int ReadPci(nint device, out PciInfo value);
    private delegate int ReadCapability(nint device, out int major, out int minor);
    private delegate int ReadValue(nint device, out uint value);
    private delegate int ReadDomain(nint device, uint domain, out uint value);
    private delegate int ReadCodec(nint device, out uint utilization, out uint periodUs);
    private delegate int ReadActivity(nint device, out Activity value);
    private delegate int ReadMemory(nint device, out Memory value);
    private delegate int ReadMemoryV2(nint device, ref MemoryV2 value);
}
