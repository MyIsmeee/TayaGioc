# TayaGioc

TayaGioc 是面向 Windows 11 x64 的只读硬件监测工具。你可以观察分核负载与功耗，核对 DDR5 时序和 EXPO 档案，检查显卡、磁盘与网络状态，并通过 CSV 回看同一时刻的多项传感器读数。

## 运行

已发布的程序需要 [.NET 11 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/11.0)。保留发布目录内的依赖文件，在交互桌面启动 `TayaGioc.exe`。程序默认检测本机，使用 `TayaGioc.exe --sample` 可直接打开离线样本。

从源码构建需要 Windows x64、.NET SDK 11.0.101 或同功能带的更新补丁、PowerShell 7.4 及以上版本和 Git。在 PowerShell 7 中运行：

```powershell
git clone https://github.com/MyIsmeee/TayaGioc.git
Set-Location TayaGioc
.\dev.ps1 doctor
.\dev.ps1 run
```

## 工作区

| 页面 | 用途 |
|---|---|
| 总览 | 查看处理器、内存、显卡、磁盘和网络趋势，切换 CPU 负载、温度、封装功耗与有效频率 |
| 处理器 | 核对 Windows 核心拓扑、APIC、缓存、指令集、CCD 温度与逐核读数 |
| 内存 | 查看模组、插槽、Rank、位宽、配置电压及 PMIC 标识，对照固件时序、EXPO 或外部记录 |
| 显卡 | 查看 NVIDIA 设备的规格、驱动、PCIe、显存、功率上限、时钟事件与风扇通道 |
| 传感器 | 按设备筛选、搜索和收藏指标。单击行查看趋势和来源，双击打开独立曲线 |
| 硬件错误 | 查询近 24 小时、7 天或 30 天的 WHEA 事件。最多展示 500 条，提示日志覆盖与截断情况 |
| 系统 | 查看 NVMe 健康日志、物理网卡、主板与系统信息，选择「对照快照」比较配置差异 |

「外观」可选择深色、浅色或跟随系统，调整显示密度与曲线动画。设备栏可收起。收藏、显示和采样偏好保存在 `%LOCALAPPDATA%\TayaGioc\display.json`。

## 记录与回放

1. 选择「检测本机」。在「传感器」设置 1、2 或 3 秒采样间隔。统计时长可选 1、5、15 分钟，也可输入 10–900 秒并按 Enter。缩短实时窗口会清除超出范围的旧帧。
2. 「导出 CSV」保存当前窗口的全部指标。「连续记录」从当前帧开始写入新文件，不受统计重置影响，约 30 MiB、10 万帧或 300 万个读数时分段。刷新、切换数据源或退出会停止记录。
3. 选择「回放 CSV」打开原始 UTF-8 记录。单击或拖动曲线查看同一帧的负载、温度、功耗、有效频率和分核负载，也可跳到两个峰值。切换到「统计表」查看截至当前帧的统计。播放速度为每秒一帧，横轴采用记录时间。每份文件最多 32 MiB、10 万帧、300 万个读数。
4. 「打开快照」读取 JSON 配置清单。「内置样本」使用[模拟清单](samples/demo.json)。这两种数据源和 CSV 回放均暂停本机监测。配置快照不保存实时曲线和固件时序。

## 核对内存配置

支持的 AM5 DDR5 平台通过 AMD_ACPI 查询固件当前值。读数经过字段、回显和范围校验。数据速率按 MCLK × 2 换算。固件报告值仍需与训练后的内存控制器读数独立核对。EXPO 档案通过校验只说明档案可解析，无法确认启用状态。

- 保存基线时点「导出时序」。下次检测可先导入基线为记录 A，再把固件读数设为 B。两份记录分别按自己的 MCLK 计算纳秒值。
- 时序文件接受 UTF-8 的 `.txt` 和 `.tsv`，每份最多 32 KiB。每行一项，如 `MCLK=2400` 或 `tCL=40`。时钟用 MHz，时序用整数周期。支持的字段见内存页。
- 「导入 SPD」读取 512 或 1024 字节的 DDR5 SPD 1.x 二进制文件，检查基础区 CRC 和可用的 EXPO、XMP 扩展。外部文件不自动绑定本机插槽。

## 读数与隐私

Ryzen 遥测依赖已有的 PawnIO 驱动与 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6)。Windows 负载可独立工作。避免同时运行多个直接读取同一硬件接口的工具。显卡使用系统驱动提供的 [NVML](https://docs.nvidia.com/deploy/nvml-api/) 和 [NVAPI](https://github.com/NVIDIA/nvapi)，设备规格、驱动读数和推算结果分别标注。磁盘健康信息约每 15 秒采集，Windows 磨损指示与 NVMe 寿命已用分别展示。

缺测显示横线，统计只计算有效样本。无 WHEA 记录不能证明稳定。应用不上传数据、不安装驱动、不写入硬件参数或系统设置。快照、CSV、时序与验证截图可能包含设备型号、采样时间或运行状态，分享前请检查。

## 开发与验证

| `dev.ps1` 任务 | 行为 |
|---|---|
| `doctor`、`build` | 检查环境、构建解决方案 |
| `run`、`sample` | 启动本机监测或离线样本 |
| `test` | 构建并执行离线断言与[建议契约](contracts/advice.schema.json)检查 |
| `publish` | 测试并生成 `artifacts\win-x64\` |
| `verify` | 发布后执行本机采集、文件往返、界面与回放验证，结果在 `artifacts\checks\` |

使用 `dotnet artifacts\win-x64\TayaGioc.dll --verify artifacts\minute --minute` 进行约一分钟采样。实机验证需可用的处理器拓扑、单处理器组、内存和负载读数。

[Core](src/TayaGioc.Core) 负责模型与校验，[Windows](src/TayaGioc.Windows) 负责设备读取，[Desktop](src/TayaGioc.Desktop) 管理 WPF 与采集会话，[Tests](tests/TayaGioc.Tests) 提供离线测试。依赖版本见[锁文件](src/TayaGioc.Desktop/packages.lock.json)和[第三方说明](src/TayaGioc.Desktop/ThirdPartyNotices.txt)。
