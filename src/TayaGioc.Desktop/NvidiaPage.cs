using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private static string Link(int? gen, int? width) =>
        gen is > 0 && width is > 0 ? $"PCIe {gen}.0 ×{width}" : "—";

    private void GpuPage(Snapshot data)
    {
        if (!IsLive)
        {
            Section(Facts("显卡", "快照", ("设备", data.Gpu)));
            Section(Note("快照中没有实时显卡读数。选择「检测本机」连接 NVIDIA 驱动。"));
            return;
        }

        Section(Strip(("核心温度", () => Temp(_gpu?.TemperatureC)),
            ("整卡功耗", () => Power(_gpu?.PowerW)), ("核心频率", () => Clock(_gpu?.GraphicsMHz)),
            ("显存频率", () => Clock(_gpu?.MemoryMHz)),
            ("性能状态", () => _gpu?.PerformanceState is int p ? $"P{p}" : null)));
        var usage = Metric("GPU 使用率", "", "NVML", "", _gpuValue, _gpuChart, Rose, Live(() => _gpu?.Name, 13));
        var vram = Metric("显存使用率", "", "NVML", "", _vramValue, _vramChart, Violet,
            Live(() => _gpu is { TotalBytes: ulong total } && VramUsed(_gpu) is ulong used
                ? $"已用 {used / 1048576d:N0} MiB    /    共 {total / 1048576d:N0} MiB" +
                  (_gpu.ReservedBytes is ulong reserved ? $"    ·    另保留 {reserved / 1048576d:N0} MiB" : "    ·    含保留")
                : null, 13));
        Section(Pair(usage, vram));

        Section(Pair(Measured("显卡规格", "NVML · 设备 0",
            ("架构", () => _gpu?.Architecture), ("CUDA 核心", () => _gpu?.CudaCores?.ToString()),
            ("计算能力", () => _gpu?.ComputeCapability), ("显存位宽", () => Units(_gpu?.MemoryBusWidthBits, "bit")),
            ("最高核心频率", () => Clock(_gpu?.MaxGraphicsMHz)), ("最高显存频率", () => Clock(_gpu?.MaxMemoryMHz)),
            ("PCI 厂商 / 设备", () => _gpu?.PciId), ("子厂商 / 子设备", () => _gpu?.PciSubsystemId)),
            Measured("运行状态", "NVML · 实时",
            ("时钟事件", () => NvidiaFacts.ClockEvents(_gpu?.ClockEventReasons)),
            ("显存读写忙碌率", () => Percent(_gpu?.MemoryActivityPercent)),
            ("显存温度", () => _gpu is { MemoryTemperatureC: null } ? "—  驱动未返回有效温度" : Temp(_gpu?.MemoryTemperatureC)),
            ("显存有效速率", () => _gpu is { MemoryTransferRate: null } ? "—  驱动未返回有效速率" : Units(_gpu?.MemoryTransferRate, "MT/s")),
            ("理论带宽 · 推算", () => NvidiaFacts.TheoreticalGBps(_gpu?.MemoryTransferRate, _gpu?.MemoryBusWidthBits)
                is double rate ? Units(rate, "GB/s", 1) : _gpu is null ? null : "—  缺少有效速率或位宽"),
            ("风扇目标比例", () => Percent(_gpu?.FanPercent)),
            ("风扇 0 目标", () => Units(_gpu?.Fan0Rpm, "RPM")),
            ("风扇 1 目标", () => _gpu?.FanCount < 2 ? "—  未报告此通道" : Units(_gpu?.Fan1Rpm, "RPM")))));

        Section(Strip(("帧缓冲 · NVAPI", () => Units(_gpu?.PhysicalMemoryMiB, "MiB", 2)),
            ("基础频率 · NVAPI", () => Clock(_gpu?.BaseGraphicsMHz)),
            ("Boost 频率 · NVAPI", () => Clock(_gpu?.BoostGraphicsMHz)),
            ("转速计 · NVAPI", () => _gpu?.TachometerNote ?? Units(_gpu?.TachometerRpm, "RPM"))));
        Section(Pair(Measured("接口与驱动", "NVML",
            ("驱动版本", () => _gpu?.DriverVersion), ("CUDA 驱动 API", () => _gpu?.CudaDriverVersion),
            ("VBIOS", () => _gpu?.Vbios), ("总线位置", () => _gpu?.PciBusId),
            ("当前链路", () => Link(_gpu?.PcieGeneration, _gpu?.PcieWidth)),
            ("最大链路", () => Link(_gpu?.MaxPcieGeneration, _gpu?.MaxPcieWidth)),
            ("PCIe 发送", () => Units(_gpu?.PcieTxKBps, "KB/s")),
            ("PCIe 接收", () => Units(_gpu?.PcieRxKBps, "KB/s"))),
            Measured("功率与媒体", "NVML",
            ("当前设定上限", () => Power(_gpu?.PowerLimitW)),
            ("实际生效上限", () => Power(_gpu?.EnforcedPowerLimitW)),
            ("默认功率上限", () => Power(_gpu?.DefaultPowerLimitW)),
            ("最低可设上限", () => Power(_gpu?.MinPowerLimitW)),
            ("最高可设上限", () => Power(_gpu?.MaxPowerLimitW)),
            ("驱动报告风扇数", () => _gpu?.FanCount?.ToString()),
            ("视频编码负载", () => Percent(_gpu?.EncoderPercent)),
            ("视频解码负载", () => Percent(_gpu?.DecoderPercent)))));
        var reference = Live(() => _gpu?.Reference is { } spec
            ? $"{spec.Memory}    ·    {spec.BandwidthGBps} GB/s    ·    第 {spec.TensorGeneration} 代 Tensor 核心    ·    第 {spec.RayTracingGeneration} 代 RT 核心\n" +
              spec.GraphicsApis + (spec.ResizableBarSupport ? "    ·    支持 Resizable BAR" : "")
            : "未匹配到已收录的桌面显卡规格。", 13, Blue);
        reference.TextWrapping = System.Windows.TextWrapping.Wrap;
        reference.LineHeight = 22;
        Section(Card(Column(Heading("NVIDIA 参考规格", "型号能力 · 未核验启用状态"), reference)));
        var note = Live(() => _gpu is null ? "等待 NVIDIA 驱动响应…" :
            _gpu.Note.Length > 0 ? _gpu.Note :
            (_gpu.NvApiMatched ? "帧缓冲与 NVML 的可见容量口径不同。转速计不区分风扇编号。" : "NVAPI 不可用或未唯一匹配此卡。") +
            "横线表示未获得有效读数。时钟事件可能来自空闲节能。理论带宽按显存有效速率和位宽推算。", 12, Muted);
        note.TextWrapping = System.Windows.TextWrapping.Wrap;
        Section(note);
    }
}
