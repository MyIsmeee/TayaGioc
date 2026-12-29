# TayaGioc

TayaGioc 是 Windows 11 x64 的只读硬件监测工具，用于记录传感器数据、定位峰值和对照配置。程序不连接模型，不执行调参、系统优化或压力测试。

## 运行

从运行包启动需要 [.NET 11 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/11.0)。保留整个发布目录，在交互桌面启动 `TayaGioc.exe` 检测本机。在发布目录的 PowerShell 中运行 `.\TayaGioc.exe --sample` 可直接打开离线样本。

从源码构建需要 Windows x64、[.NET SDK 11.0.1xx](global.json)（最低 11.0.101 正式版）、PowerShell 7.4 或更高版本和 Git。首次构建需还原 NuGet 包。

```powershell
git clone https://github.com/MyIsmeee/TayaGioc.git
Set-Location TayaGioc
.\dev.ps1 doctor
.\dev.ps1 run
```

## 工作区

| 页面 | 用途 |
|---|---|
| 总览 | 查看最近 60 秒的 CPU、物理内存、GPU、磁盘最高温度和物理网卡收发合计。CPU 主图可切换负载、温度、封装功耗与有效频率 |
| 处理器 | 核对 Windows 核心拓扑、APIC、缓存、指令集、CCD 温度与逐核读数 |
| 内存 | 查看模组、插槽、Rank、位宽、配置电压及 PMIC 标识，对照固件时序、EXPO 或外部记录 |
| 显卡 | 查看 NVML 设备 0 的规格、驱动、PCIe、显存、功率上限、时钟事件与风扇通道 |
| 传感器 | 按设备筛选、搜索和收藏指标。单击行查看趋势和来源，双击打开独立曲线 |
| 硬件错误 | 查询近 24 小时、7 天或 30 天的 WHEA 事件。最多展示 500 条，提示日志覆盖与截断情况 |
| 系统 | 查看 NVMe 健康日志、物理网卡、主板与系统信息，选择「对照快照」比较配置差异 |

「外观」可选择深色、浅色或跟随系统，调整密度与动画。动画不改变采样间隔。设备栏可收起。收藏、显示和采样偏好保存在 `%LOCALAPPDATA%\TayaGioc\display.json`。

## 选择数据源

- 「检测本机」启动采集。「打开快照」读取本程序导出的配置 JSON 或[平台探针](tools/Get-PlatformSnapshot.ps1)的清单，文件最大 2 MiB、解码后最多 1,048,576 个 UTF-16 代码单元。配置快照不含实时曲线、固件时序或原始 SPD。
- 「内置样本」使用[模拟配置](samples/demo.json)。样本、打开快照与 CSV 回放都暂停本机采集。
- 成功刷新或切换来源会结束连续记录、关闭独立曲线，清空历史缓冲和时序、SPD、快照对照。只想比较配置时，用系统页「对照快照」保留当前会话。

## 记录与回放

| 操作 | 数据范围 |
|---|---|
| 设置采样 | 传感器页可选 1、2、3 秒。默认统计最近 60 秒，可输入 10–900 秒。N 秒窗口最多 N 帧，不含恰好 N 秒前的帧。缩小实时窗口后，移出的帧无法恢复 |
| 导出 CSV | 保存点击时统计窗口的全部指标列，筛选不影响范围。回放时也只导出截至游标的窗口。请另存为新文件，等保存完成再关闭程序 |
| 连续记录 | 等首帧到达后，选新文件开始记录。重置统计不影响写盘。每段以约 30 MiB、10 万帧、300 万个指标单元三者中先到者为限，空值也计数。分段文件带 `-001` 等后缀。时间回退或写入积压会停止记录 |
| 回放 CSV | 每次打开一段本程序导出的 UTF-8 文件，保留原表头和列顺序。上限为 32 MiB、10 万帧、300 万个指标单元、512 个分核负载列。空文件或只有表头的记录无法回放 |

回放默认停在末帧，多帧文件从末帧播放会回到开头，每秒推进一帧。滑块按帧定位。负载和温度大图按原始时间绘制，单击或拖动选择最近的帧，获得焦点后可用左右键、Home、End。峰值按钮选中全文件首次达到对应最大值的帧。统计表与独立曲线以游标为窗口终点。

## 核对内存配置

支持的 AM5 DDR5 平台通过 AMD_ACPI 查询固件当前值。读数经过字段、回显和范围校验。数据速率按 MCLK × 2 换算。固件报告值仍需与训练后的内存控制器读数独立核对。识别到 EXPO 档案不能证明它已启用。

- 有固件时序时可「导出时序」，仅保存有效的 MCLK、FCLK 和时序周期。下次检测可导入基线为 A，再把固件读数设为 B。重新导入 A 会清空 B。两份记录分别按各自的 MCLK 换算纳秒值，缺少 MCLK 时不换算。
- 时序文件接受 UTF-8 的 `.txt` 和 `.tsv`，每份最多 32 KiB。每行一项，如 `MCLK=2400` 或 `tCL=40`。时钟用 MHz，时序用整数周期。支持的字段见内存页。
- 清单中有 DDR5 模组时可「导入 SPD」。支持 DDR5 SPD 1.x 原始二进制文件，512 字节只解析基础区，1024 字节可另查 EXPO 和 XMP 扩展，各区分别校验 CRC。外部文件不绑定本机插槽。

## 读数与隐私

- **CPU**　Ryzen 遥测依赖已有的 PawnIO 驱动与 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6)。Windows 负载可独立工作，首次采样和多处理器组环境的 CPU 总负载留空。Windows 核心索引、传感器编号和 BIOS 编号不可按行对应。请错开直接读取同一硬件接口的工具。
- **显卡**　使用系统驱动提供的 [NVML](https://docs.nvidia.com/deploy/nvml-api/) 和 [NVAPI](https://github.com/NVIDIA/nvapi)。设备唯一匹配时才补充 NVAPI 数据。风扇目标不能代替转速计读数。
- **存储**　约每 15 秒查询，Windows 磨损指示与 NVMe 寿命已用来源不同，不能互换。

传感器缺测显示横线，CSV 留空，统计只计算有效样本。无 WHEA 记录不能证明稳定。程序不上传数据，不安装驱动。快照、CSV、时序与验证截图可能包含设备型号、采样时间或运行状态，分享前请检查。

## 开发与验证

在项目根目录运行 `.\dev.ps1 <任务>`，默认任务为 `verify`，会读取本机硬件。只做离线检查请选择 `test`。

| `dev.ps1` 任务 | 行为 |
|---|---|
| `doctor`、`build` | 分别检查环境、构建解决方案 |
| `run`、`sample` | 分别启动本机监测、离线样本 |
| `test` | 构建并执行离线断言与[建议契约](contracts/advice.schema.json)检查 |
| `publish` | 测试并生成 `artifacts\win-x64\` |
| `verify` | 发布后执行本机采集、文件往返、界面与回放验证，复用 `artifacts\checks\` |

执行 `publish` 或 `verify` 后，可用 `dotnet artifacts\win-x64\TayaGioc.dll --verify artifacts\minute --minute` 进行约一分钟采样。实机验证需要单处理器组、完整核心拓扑、内存清单和系统负载。独立验收请替换为新的空目录并核对退出码，避免误读残留的可选截图或报告。

[Core](src/TayaGioc.Core) 负责模型与校验，[Windows](src/TayaGioc.Windows) 负责设备读取，[Desktop](src/TayaGioc.Desktop) 管理 WPF 与采集会话，[Tests](tests/TayaGioc.Tests) 提供离线测试。依赖版本见[锁文件](src/TayaGioc.Desktop/packages.lock.json)和[第三方说明](src/TayaGioc.Desktop/ThirdPartyNotices.txt)。
