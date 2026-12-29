using System.Runtime.InteropServices;
using System.Text;
using TayaGioc.Core;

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
    public string? CudaDriverVersion { get; init; }
    public string? PciBusId { get; init; }
    public string? PciId { get; init; }
    public string? PciSubsystemId { get; init; }
    public int? PcieGeneration { get; init; }
    public int? PcieWidth { get; init; }
    public int? MaxPcieGeneration { get; init; }
    public int? MaxPcieWidth { get; init; }
    public int? PcieTxKBps { get; init; }
    public int? PcieRxKBps { get; init; }
    public int? MemoryBusWidthBits { get; init; }
    public int? MemoryMHz { get; init; }
    public int? MemoryTransferRate { get; init; }
    public double? MemoryTemperatureC { get; init; }
    public int? MemoryActivityPercent { get; init; }
    public int? MaxGraphicsMHz { get; init; }
    public int? MaxMemoryMHz { get; init; }
    public int? FanPercent { get; init; }
    public int? FanCount { get; init; }
    // NVML reports intended operating speeds, not tachometer feedback.
    public int? Fan0Rpm { get; init; }
    public int? Fan1Rpm { get; init; }
    public int? EncoderPercent { get; init; }
    public int? DecoderPercent { get; init; }
    public double? PowerLimitW { get; init; }
    public double? EnforcedPowerLimitW { get; init; }
    public double? DefaultPowerLimitW { get; init; }
    public double? MinPowerLimitW { get; init; }
    public double? MaxPowerLimitW { get; init; }
    public int? PerformanceState { get; init; }
    public ulong? ClockEventReasons { get; init; }
    public int? CudaCores { get; init; }
    public bool NvApiMatched { get; init; }
    public int? TachometerRpm { get; init; }
    public string? TachometerNote { get; init; }
    public double? PhysicalMemoryMiB { get; init; }
    public double? BaseGraphicsMHz { get; init; }
    public double? BoostGraphicsMHz { get; init; }
    public NvidiaReference? Reference { get; init; }
}

/// <summary>Read-only NVML monitor with optional NVAPI queries. Keep one instance per live session.</summary>
public sealed partial class NvidiaReader : IDisposable
{
    private const uint SearchSystem32 = 0x800;
    private const uint GpuDie = 0, GraphicsClock = 0, MemoryClock = 2;
    private readonly object _gate = new();
    private readonly NvidiaApi _nvApi = new();
    private nint _library, _device;
    private bool _initialized, _disposed;
    private string _error = "";
    private NvidiaSample _identity = Empty("");
    private Lifecycle? _shutdown;
    private ReadDomain? _temperature, _clock, _throughput;
    private ReadValue? _power, _powerLimit, _fan, _pcieGeneration, _pcieWidth;
    private ReadValue? _enforcedLimit, _performanceState;
    private ReadMask? _clockEvents;
    private ReadFan? _fanRpm;
    private ReadFields? _fields;
    private ReadFrequencies? _frequencies;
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
                int? utilization = null, memoryActivity = null;
                if (_activity?.Invoke(_device, out var u) == 0)
                {
                    if (u.Gpu <= 100) utilization = (int)u.Gpu;
                    if (u.Memory <= 100) memoryActivity = (int)u.Memory;
                }
                var (used, total, reserved) = MemoryUsage();
                var tachometer = _nvApi.Tachometer();

                bool complete = _identity.Name.Length > 0 && temperature.HasValue && watts.HasValue &&
                    mhz.HasValue && utilization.HasValue && total.HasValue;
                return _identity with
                {
                    TemperatureC = temperature, PowerW = watts, GraphicsMHz = mhz,
                    UtilizationPercent = utilization, UsedBytes = used, TotalBytes = total, ReservedBytes = reserved,
                    PcieGeneration = Value(_pcieGeneration), PcieWidth = Value(_pcieWidth),
                    PcieTxKBps = Domain(_throughput, 0), PcieRxKBps = Domain(_throughput, 1),
                    MemoryMHz = Domain(_clock, MemoryClock), FanPercent = Value(_fan),
                    MemoryActivityPercent = memoryActivity, MemoryTemperatureC = MemoryTemperature(),
                    MemoryTransferRate = TransferRate(), Fan0Rpm = FanRpm(0), Fan1Rpm = FanRpm(1),
                    TachometerRpm = tachometer.Rpm, TachometerNote = tachometer.Note,
                    EncoderPercent = Codec(_encoder), DecoderPercent = Codec(_decoder),
                    PowerLimitW = Limit(_powerLimit), EnforcedPowerLimitW = Limit(_enforcedLimit),
                    PerformanceState = NvidiaFacts.PerformanceState(Value(_performanceState)),
                    ClockEventReasons = _clockEvents?.Invoke(_device, out var mask) == 0 ? mask : null,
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
        _enforcedLimit = Export<ReadValue>("nvmlDeviceGetEnforcedPowerLimit");
        _performanceState = Export<ReadValue>("nvmlDeviceGetPerformanceState");
        _clockEvents = Export<ReadMask>("nvmlDeviceGetCurrentClocksEventReasons")
            ?? Export<ReadMask>("nvmlDeviceGetCurrentClocksThrottleReasons");
        _fan = Export<ReadValue>("nvmlDeviceGetFanSpeed");
        _fanRpm = Export<ReadFan>("nvmlDeviceGetFanSpeedRPM");
        _fields = Export<ReadFields>("nvmlDeviceGetFieldValues");
        _frequencies = Export<ReadFrequencies>("nvmlDeviceGetCurrentClockFreqs");
        _throughput = Export<ReadDomain>("nvmlDeviceGetPcieThroughput");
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

    private double? Limit(ReadValue? query) => Value(query) is int mw && mw > 0 ? mw / 1000d : null;

    private int? FanRpm(uint index)
    {
        if (_fanRpm is null || _identity.FanCount <= index) return null;
        var fan = new FanSpeed { Version = (uint)Marshal.SizeOf<FanSpeed>() | (1u << 24), Index = index };
        return _fanRpm(_device, ref fan) == 0 && fan.Speed <= int.MaxValue ? (int)fan.Speed : null;
    }

    private double? MemoryTemperature()
    {
        // NVML_FI_DEV_MEMORY_TEMP. A successful batch does not imply a valid field.
        var field = new FieldValue { Id = 82, Result = -1 };
        if (_fields?.Invoke(_device, 1, ref field) != 0 || field.Result != 0) return null;
        double value = field.Type switch
        {
            0 => BitConverter.UInt64BitsToDouble(field.Bits),
            1 or 2 => (uint)field.Bits, // Windows unsigned int and unsigned long are both 32-bit.
            3 => field.Bits,
            4 => (long)field.Bits,
            5 => (int)field.Bits,
            6 => (ushort)field.Bits,
            _ => double.NaN
        };
        return value is > 0 and <= 150 ? value : null;
    }

    private int? TransferRate()
    {
        if (_frequencies is null) return null;
        var current = new Frequencies { Version = (uint)Marshal.SizeOf<Frequencies>() | (1u << 24) };
        return _frequencies(_device, ref current) == 0 ? NvidiaFacts.TransferRate(current.Text) : null;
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
        var info = new PciInfo();
        bool hasPci = Export<ReadPci>("nvmlDeviceGetPciInfo_v3")?.Invoke(_device, out info) == 0;
        var cuda = Export<ReadCudaVersion>("nvmlSystemGetCudaDriverVersion_v2");
        var constraints = Export<ReadConstraints>("nvmlDeviceGetPowerManagementLimitConstraints");
        double? minLimit = null, maxLimit = null;
        if (constraints?.Invoke(_device, out uint min, out uint max) == 0 && min > 0 && min <= max && max <= int.MaxValue)
        {
            minLimit = min / 1000d;
            maxLimit = max / 1000d;
        }
        var identity = Empty("") with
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
            CudaDriverVersion = cuda?.Invoke(out int version) == 0 ? NvidiaFacts.CudaVersion(version) : null,
            PciBusId = hasPci && !string.IsNullOrWhiteSpace(info.BusId) ? info.BusId : null,
            PciId = hasPci ? NvidiaFacts.PciId(info.DeviceId) : null,
            PciSubsystemId = hasPci ? NvidiaFacts.PciId(info.SubsystemId) : null,
            FanCount = Value(Export<ReadValue>("nvmlDeviceGetNumFans")),
            DefaultPowerLimitW = Limit(Export<ReadValue>("nvmlDeviceGetPowerManagementDefaultLimit")),
            MinPowerLimitW = minLimit, MaxPowerLimitW = maxLimit,
            MaxPcieGeneration = Value(Export<ReadValue>("nvmlDeviceGetMaxPcieLinkGeneration")),
            MaxPcieWidth = Value(Export<ReadValue>("nvmlDeviceGetMaxPcieLinkWidth")),
            MemoryBusWidthBits = Value(Export<ReadValue>("nvmlDeviceGetMemoryBusWidth")),
            CudaCores = Value(Export<ReadValue>("nvmlDeviceGetNumGpuCores")),
            MaxGraphicsMHz = Domain(maxClock, GraphicsClock),
            MaxMemoryMHz = Domain(maxClock, MemoryClock)
        };
        identity = identity with
        {
            Reference = NvidiaReference.Find(identity.Name, identity.PciId, identity.CudaCores, identity.MemoryBusWidthBits)
        };
        return hasPci ? _nvApi.Attach(identity, info) : identity;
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
        _nvApi.Dispose();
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

    [StructLayout(LayoutKind.Sequential)]
    private struct FanSpeed { public uint Version, Index, Speed; }

    // nvmlFieldValue_t (40 bytes). The last 8 bytes are a tagged union.
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct FieldValue
    {
        public uint Id, Scope;
        public long Timestamp, Latency;
        public int Type, Result;
        public ulong Bits;
    }

    // nvmlDeviceCurrentClockFreqs_v1_t, 4 + NVML_PERF_MODES_BUFFER_SIZE bytes.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct Frequencies
    {
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)] public string? Text;
    }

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
    private delegate int ReadCudaVersion(out int version);
    private delegate int ReadConstraints(nint device, out uint minimum, out uint maximum);
    private delegate int ReadMask(nint device, out ulong value);
    private delegate int ReadFan(nint device, ref FanSpeed value);
    private delegate int ReadFields(nint device, int count, ref FieldValue value);
    private delegate int ReadFrequencies(nint device, ref Frequencies value);
    private delegate int ReadValue(nint device, out uint value);
    private delegate int ReadDomain(nint device, uint domain, out uint value);
    private delegate int ReadCodec(nint device, out uint utilization, out uint periodUs);
    private delegate int ReadActivity(nint device, out Activity value);
    private delegate int ReadMemory(nint device, out Memory value);
    private delegate int ReadMemoryV2(nint device, ref MemoryV2 value);
}
