namespace TayaGioc.Core;

public enum MetricGroup { Cpu, Core, Memory, Gpu, Network }

public readonly record struct MetricInfo(MetricGroup Group, string Source, string Detail, bool Overview = false)
{
    public static MetricInfo For(string key) => key switch
    {
        "CpuPercent" => new(MetricGroup.Cpu, "Win32", "GetSystemTimes · 处理器组的忙碌时间占比", true),
        "MemoryPercent" => new(MetricGroup.Memory, "Win32", "GlobalMemoryStatusEx · 由物理内存总量与可用量计算", true),
        "CorePowerW" => new(MetricGroup.Cpu, "LHM 合计", "完整分核功耗之和，不含其他封装单元", true),
        "BusMHz" => new(MetricGroup.Cpu, "LHM 估算", "由时间戳计数器频率和倍频估算"),
        "CpuTempC" or "PackageWatts" or "EffectiveMHz" or "Ccd1TempC" =>
            new(MetricGroup.Cpu, "LHM", "LibreHardwareMonitor · 处理器遥测", true),
        "ReceiveKiBps" or "SendKiBps" => new(MetricGroup.Network, "系统差分", "已连接物理网卡的字节增量合计 ÷ 实际间隔", true),
        "TachometerRpm" => new(MetricGroup.Gpu, "NVAPI", "显卡转速计读数，不对应特定风扇编号"),
        "FanPercent" or "Fan0Rpm" or "Fan1Rpm" => new(MetricGroup.Gpu, "NVML", "驱动目标值，不能确认实际叶轮转速"),
        "GpuMemoryPercent" or "VramUsedMiB" => new(MetricGroup.Gpu, "NVML 换算", "v2 扣除保留显存，v1 包含保留部分", key == "GpuMemoryPercent"),
        _ when key.StartsWith("Sensor", StringComparison.Ordinal) =>
            new(MetricGroup.Core, "LHM", "使用提供方的核心编号，不能当作 Windows 索引或 BIOS 编号"),
        _ when key.EndsWith("_LoadPercent", StringComparison.Ordinal) =>
            new(MetricGroup.Core, "PDH", "处理器组内该物理核心所有逻辑线程的平均忙碌时间"),
        _ => new(MetricGroup.Gpu, "NVML", "NVIDIA 设备 0 · 驱动遥测", key is "GpuTempC" or "GpuWatts" or "GpuPercent" or "GraphicsMHz")
    };
}
