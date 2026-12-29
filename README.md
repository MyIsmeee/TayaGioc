# TayaGioc

Windows 11 x64 硬件监测工具，使用 C# 15、.NET 11 和 WPF。当前版本 **0.2.0** 支持 Ryzen 和 NVIDIA 传感器、分核负载、显存占用、传感器统计、WHEA 日志查询和两份内存时序记录对比。

程序只读采集，不安装驱动，不修改 BIOS、超频参数、注册表或电源计划。可用普通用户启动。驱动、设备或权限受限时，相关字段会留空或提示不可用。首次只想看界面可用 `dev.ps1 sample` 启动，模拟模式不启动硬件采集。

## 能看到什么

| 页面 | 功能 |
|---|---|
| 硬件总览 | CPU 和内存的 60 秒趋势、温度、封装功耗、平均有效频率和平台信息 |
| 处理器核心 | 用 Windows 处理器组和核心拓扑计算 SMT 线程平均忙碌时间，独立展示 Ryzen 传感器的逐核频率、有效频率、功耗及首个 CCD 温度 |
| 内存信息 | 按通道与位置区分模组，显示插槽数、Rank、位宽、电压、固件报告值，支持导入两份时序文件 |
| 显卡监测 | NVIDIA 设备 0 的架构、驱动、VBIOS、CUDA 核心数、位宽与 PCIe 链路，以及温度、功耗、风扇目标、编解码负载、显存与时钟 |
| 传感器统计 | 总览、分核、显卡和全部视图，显示当前、最小、最大、平均及有效样本数。可重置当前窗口、导出 CSV |
| 硬件错误 | 查询 System 日志中近 24 小时、7 天或 30 天的 WHEA-Logger 事件。最多列出 500 条，标出截断或日志覆盖不足 |
| 系统与主板 | 系统版本、主板、BIOS、显卡、电源计划和接口可见性 |

点击 **检测本机** 进入实时监测，点击 **刷新** 重新读取配置。**内置样本** 使用 [模拟数据](samples/demo.json)，**打开快照** 支持应用导出的 JSON 和配套探针的硬件清单。离线查看时暂停实时采样。**导出快照** 保存硬件配置和读取提示，不包含实时曲线。

### 读数的来源与边界

- **CPU**　Windows 逻辑线程通过 PDH 采集。Ryzen 传感器由独立的同权限子进程调用 [LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6)，依赖已有的可用 PawnIO 驱动。无驱动时仍保留 Windows 负载。频率和有效频率口径不同，Windows 核心索引、传感器编号、APIC ID 和 BIOS 编号不能直接互换。多处理器组时整机 CPU 使用率暂留空。VID 尚未独立校准，不展示为可信电压。
- **显卡**　通过系统自带驱动的 [NVML 查询接口](https://docs.nvidia.com/deploy/nvml-api/latest/api/group__nvmlDeviceQueries.html) 获取。支持 v2 时将系统保留显存单列，显示扣除保留后的已用值。只有 v1 时显示包含保留的占用量。驱动不支持的字段用横线标明。
- **时序**　内存配置来自固件报告，不能判断 EXPO 是否启用、实时供电或训练后的时序。时序对照仅使用用户导入的数据，不是自动读回。导入内容不会写入 BIOS。
- **统计与日志**　约每秒记录一帧，最多 60 帧。只统计有效读数，缺失的值在 CSV 中留空。刷新硬件或切换数据源将清空实时缓冲和时序对照。无 WHEA 事件不代表机器已经通过稳定性测试。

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

默认读取本机，应用没有远程调优服务，不上传硬件信息。配置快照、导出的 CSV 和验证截图可能包含硬件型号、BIOS 版本、自定义电源计划名称、测量时间和负载，分享前请检查。WHEA 只展示事件元数据，不展示事件正文。建议将个人文件保存在仓库外，或使用已忽略的 `snapshots\` 目录。

## 代码结构

- [Core](src/TayaGioc.Core) 定义快照模型、JSON 解析与一致性校验。
- [Windows](src/TayaGioc.Windows) 负责 WMI 设备清单、Win32 拓扑和负载采样。
- [Desktop](src/TayaGioc.Desktop) 提供 WPF 界面、数据源切换和离屏验证。
- [Tests](tests/TayaGioc.Tests) 包含无需测试框架的控制台断言。请用 `dev.ps1 test` 运行。
- [Tools](tools) 提供只读清单与核心探针。[建议契约](contracts/advice.schema.json) 目前仅用于离线测试。

## 后续方向

计划增加同工况基线对比、可信的时序读回、Windows 设置变更预览，再研究逐核测试和模型辅助分析。当前版本没有连接模型 API、执行压力测试或写入硬件参数。
