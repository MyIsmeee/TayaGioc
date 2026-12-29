# TayaGioc

Windows 11 x64 硬件监测工具，使用 C# 15、.NET 11 和 WPF。当前版本 **0.2.1** 增加了 AM5 DDR5 固件时序与 EXPO 对照、CPU 缓存与 APIC 映射、NVIDIA 详细状态、磁盘与网卡信息，并支持连续记录和离线回放。

程序只读采集，不安装驱动，不修改 BIOS、超频参数、注册表或电源计划。可用普通用户启动。驱动、设备或权限受限时，相关字段会留空或提示不可用。首次只想看界面可用 `dev.ps1 sample` 启动，模拟模式不启动硬件采集。

## 能看到什么

| 页面 | 功能 |
|---|---|
| 硬件总览 | CPU 和内存的 60 秒趋势、温度、封装功耗、平均有效频率和平台信息 |
| 处理器核心 | 用 Windows 处理器组和核心拓扑计算 SMT 线程平均忙碌时间，展示 Ryzen 逐核频率、有效频率、功耗以及可用的各 CCD 温度、CPUID、缓存、指令集与 APIC 对照 |
| 内存信息 | 按通道与位置区分模组，显示插槽、Rank、位宽、配置电压与 PMIC 标识。支持 AMD 固件回读、EXPO 对照、DDR5 SPD 文件及两份时序记录比较 |
| 显卡监测 | NVML 设备 0 的架构、PCI 标识、驱动、VBIOS、功率上限、性能状态、时钟事件、PCIe 吞吐量与显存读写。匹配 NVAPI 后补充基础与 Boost 频率等字段 |
| 传感器统计 | 按设备过滤及搜索，显示来源、当前、最小、最大、平均及有效样本数。支持收藏、独立曲线、统计窗口、连续 CSV 与回放 |
| 硬件错误 | 查询 System 日志中近 24 小时、7 天或 30 天的 WHEA-Logger 事件。最多列出 500 条，标出截断或日志覆盖不足 |
| 系统与主板 | 配置快照差异、物理磁盘与网卡、系统版本、主板、BIOS、电源计划和接口可见性 |

点击 **检测本机** 进入实时监测，点击 **刷新** 重新读取配置。**内置样本** 使用 [模拟数据](samples/demo.json)，**打开快照** 支持应用导出的 JSON 和配套探针的硬件清单。离线查看时暂停实时采样。**导出快照** 保存硬件配置和读取提示，不包含实时曲线。

在「系统与主板」点 **对照快照**，可将当前视图与另一份 JSON 清单对照。对照时仍可实时监测。内存条用通道与位置共同匹配，位置重复时按同位置的模组集合比较。缺少字段不说明设备被移除。

### 查看 DDR5 时序

在配有 DDR5 且提供 AMD_ACPI 的 AM5 机器上，检测本机时先读取固件，再启动 Ryzen 传感器进程。两者共用跨会话互斥锁。其他厂商工具不一定遵循这个锁，请避免同时运行多个底层传感器工具。

- **固件时序**　程序先查功能表，再核对固定的 ID、名称、参数类型、回显 ID 和取值范围。通过校验才显示 MCLK 和最多 25 项时序。MT/s 由 MCLK × 2 换算。FCLK 需有有效枚举值，UCLK DIV1 与 RTT 保留固件原始码。读数是检测当时的固件 `Current`，尚未独立核对训练后的实时 UMC 寄存器。协议参考 [AMD 工程师的 AOD WMI 说明草案](https://lore-kernel.gnuweeb.org/platform-driver-x86/20261214173144.1762957-6-Shyam-sundar.S-k%40amd.com/T/)。只调用固定的查询方法，不调用初始化或调参命令。
- **EXPO 对照**　固件提供 RMP 档案时，校验 EXPO 区 CRC、时钟与 CAS 元数据，再比较周期换算时间和档案最小时间。识别到档案不能确认它已经启用。SMBIOS 的模组料号、配置速度、电压和 PMIC 标识均不能代替实测时钟或供电。
- **保存基线**　点「导出时序」把有效时钟与时序保存为文本。之后可将文件导入为记录 A，再把本次固件读数设为 B。RTT、DIV1 原始码与 EXPO 档案不混入时序文件。
- **外部 SPD**　「导入 SPD」接受 512 或 1024 字节 DDR5 SPD 1.x 二进制文件，校验基础区 CRC。完整文件可分别校验 EXPO 1.x 和厂商 XMP 3.x 扩展区。仅显示能解码的字段，不将文件关联到本机插槽。当前没有自动读取完整 SPD 或依据料号猜测颗粒的功能。

### 传感器工作台

- 选择 **传感器统计**，按当前分组搜索名称、单位、来源或 CSV 列名。星标在本次运行内有效。双击一行打开独立曲线，移动指针可查看采样时间和值。缺测保留空白，悬停可查看说明。
- 统计窗口默认 60 秒，提供 1、5、15 分钟选项，也可输入 10–900 秒后按 Enter。缩短实时窗口会丢弃更早的缓冲，放大后需重新积累。采样间隔可选 1、2、3 秒。硬件总览和显卡页的使用率趋势固定为 60 秒。
- **导出 CSV** 保存当前统计窗口的全部指标。**连续记录** 从当前帧写入新 CSV，独立于滚动窗口，手动重置统计不会清空文件。每段约 30 MiB、10 万帧或 300 万读数时自动分段。磁盘积压、系统时间回退、切换数据源、刷新或退出时停止记录。
- **回放 CSV** 可打开本程序 0.2.0 和 0.2.1 导出的原始 UTF-8 文件，单份最多 32 MiB、10 万帧、300 万读数。默认定位到末帧，可拖动定位或每秒推进一帧，横轴和统计仍使用原始时间。回放期间停止本机采集，重新「检测本机」即可返回。CSV 表头保留旧版顺序，新字段追加在末尾。

### 读数的来源与边界

- **CPU**　Windows 逻辑线程通过 PDH 采集，多处理器组时整机负载暂留空。[LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6) 在同权限独立进程使用已有 PawnIO 驱动，缺少驱动仍可使用 Windows 负载。总线频率是估算值。分核功耗合计只在所有物理核均有有效样本时显示，不能当作封装功耗或 PPT。未校准的逐核 VID 不展示。
- **核心编号**　用专用线程逐个核对 Windows 逻辑处理器和 CPUID，缺失或冲突时隐藏映射。仅当 [Ryzen 5 9600X](https://www.amd.com/en/products/processors/desktops/ryzen/9000-series/amd-ryzen-5-9600x.html) 的型号、签名、核心和传感器完整匹配时按锁定库的顺序推导 LHM 编号。Die ID 不能直接当作温度通道，APIC ID 也不能当作 BIOS 编号。没有 WHEA 事件不能证明稳定。
- **显卡**　只使用系统驱动提供的 [NVML](https://docs.nvidia.com/deploy/nvml-api/latest/api/group__nvmlDeviceQueries.html) 和 [NVAPI](https://github.com/NVIDIA/nvapi) 公开查询，跨接口核对 PCI 标识与位置。NVML v2 单列系统保留显存，v1 占用包含保留部分。风扇目标和转速计分开。部分桌面 RTX 50 型号匹配后单列 [NVIDIA 参考规格](https://www.nvidia.com/en-us/geforce/graphics-cards/compare/)，与实时遥测、理论带宽推算和功能启用状态分开。
- **存储与网络**　刷新时查询 [Windows 磁盘健康状态](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisk) 与关联的[可靠性计数器](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagereliabilitycounter)，只展示可用字段，不代表完整 SMART 检查。网速用已连接物理适配器的字节增量除以实际间隔，CSV 只记录合计值。

### 比较两份内存时序记录

在内存信息页选择「导入时序」，再选择「对比文件」。接受 UTF-8 编码的 .txt 或 .tsv 文件，单份最多 32 KiB。每行一项，支持等号、冒号、空格或制表符分隔。下面为格式示例，数值不作为调参建议。

```text
MCLK=2400
UCLK=2400
FCLK=2000
tCL=40
tRFC=500
```

时钟以 MHz 计，时序以周期计。两份文件各按自己的 MCLK 将周期换算为纳秒，缺少 MCLK 时不做换算。未知字段和重复字段会被拒绝。这里使用 TayaGioc 的键值格式，不解析其他工具的专有文件。

## 从源码运行

请在 Windows x64 上准备 [.NET 11 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/11.0)、[PowerShell 7.4 或更新版本](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) 和 Git。项目固定在 SDK 11.0.1xx 功能带，最低为 11.0.101。首次构建需要从 NuGet 还原 [锁定的依赖](src/TayaGioc.Desktop/packages.lock.json)。第三方组件见 [来源和许可说明](src/TayaGioc.Desktop/ThirdPartyNotices.txt)。

```powershell
git clone https://github.com/MyIsmeee/TayaGioc.git
Set-Location TayaGioc
pwsh -NoProfile -File .\dev.ps1 doctor
pwsh -NoProfile -File .\dev.ps1 run
```

也可以通过以下命令验证或生成可运行目录。

| 命令（PowerShell 7） | 作用 |
|---|---|
| `.\dev.ps1 sample` | 用内置模拟数据打开桌面应用 |
| `.\dev.ps1 build` | 构建解决方案 |
| `.\dev.ps1 test` | 构建并运行离线快照与建议契约检查 |
| `.\dev.ps1 publish` | 构建、运行离线检查并生成发布目录 |
| `.\dev.ps1 verify` | 发布后额外执行本机采集、快照往返、时序解析及各页面离屏渲染检查，适用于单处理器组且可读取硬件的 Windows x64 机器 |

发布目录为 `artifacts\win-x64\`。运行 `TayaGioc.exe` 需要 .NET 11 Desktop Runtime x64，请保留同目录的 DLL 和 JSON 文件。桌面窗口需要在交互式 Windows 会话中打开。验证命令生成的页面截图与检查结果在 `artifacts\checks\` 下。

## 数据与隐私

默认读取本机，应用没有远程调优服务，不上传硬件信息。配置快照、时序文件、导出的 CSV 和验证截图可能包含硬件型号、BIOS 版本、自定义电源计划名称、测量时间和负载，分享前请检查。WHEA 只展示事件元数据，不展示事件正文。建议将个人文件保存在仓库外，或使用已忽略的 `snapshots\` 目录。

## 代码结构

- [Core](src/TayaGioc.Core) 定义快照模型、参数校验、SPD 解析、统计窗口和 CSV 记录回放。
- [Windows](src/TayaGioc.Windows) 负责 WMI 设备清单、Win32 拓扑、固件与驱动查询和负载采样。
- [Desktop](src/TayaGioc.Desktop) 提供 WPF 界面、数据源切换和离屏验证。
- [Tests](tests/TayaGioc.Tests) 包含无需测试框架的控制台断言。请用 `dev.ps1 test` 运行。
- [Tools](tools) 提供只读清单与核心探针。[建议契约](contracts/advice.schema.json) 目前仅用于离线测试。

## 后续方向

下一步会交叉核验多平台时序、CPU 供电和功耗限制，补充更多设备传感器与同工况对比，再推进 Windows 设置变更预览。当前版本没有连接模型 API、执行压力测试或写入硬件参数。
