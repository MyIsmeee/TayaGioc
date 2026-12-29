# TayaGioc

Windows 11 x64 硬件监测工具，使用 C# 15、.NET 11 和 WPF。当前版本 **0.1.0** 可在本机查看 CPU 和内存负载、核对处理器与内存配置，也能离线查看已保存的快照。

程序只读采集，不安装驱动，不修改 BIOS、超频参数、注册表或电源计划。无需管理员权限即可启动。某些设备或权限受限的字段可能无法读取，界面会保留未知状态。

## 能看到什么

| 页面 | 功能 |
|---|---|
| 硬件总览 | CPU 和物理内存使用率每秒采样，显示最近 60 秒的趋势。首个 CPU 读数等待第二次采样 |
| 处理器核心 | 按处理器组展示 Windows 核心索引、逻辑处理器和末级缓存索引。使用两套 Win32 API 交叉核对 |
| 内存信息 | 按通道与插槽区分内存条，对比容量、厂商、型号、固件报告的速度与配置电压 |
| 系统与主板 | 显示系统版本、主板、BIOS、显卡、电源计划以及 WHEA 提供程序和 AMD ACPI 的可见性 |

点击 **检测本机** 进入实时监测，点击 **刷新** 重新读取配置。**内置样本** 使用 [模拟数据](samples/demo.json)，**打开快照** 支持应用导出的 JSON 和配套探针的硬件清单。离线查看时暂停实时采样。**导出快照** 保存硬件配置和读取提示，不包含实时曲线。

Windows 核心索引不能直接当作 BIOS 核心编号。内存数据来自固件报告，无法据此判断当前 EXPO 档案、实时供电或训练后的完整时序。WHEA 提供程序可见不代表稳定性测试通过。超过一个处理器组时，整机 CPU 使用率暂留空。

## 从源码运行

请在 Windows x64 上准备 [.NET 11 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/11.0)、[PowerShell 7.4 或更新版本](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) 和 Git。项目固定在 SDK 11.0.1xx 功能带，最低为 11.0.101。当前工程没有额外的第三方 NuGet 依赖。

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
| `.\dev.ps1 verify` | 在发布后额外执行本机采集、快照往返与八个页面状态的离屏渲染检查，适用于单处理器组且可读取硬件的 Windows x64 机器 |

发布目录为 `artifacts\win-x64\`。运行 `TayaGioc.exe` 需要 .NET 11 Desktop Runtime x64，请保留同目录的 DLL 和 JSON 文件。桌面窗口需要在交互式 Windows 会话中打开。验证命令生成的页面截图与检查结果在 `artifacts\checks\` 下。

## 数据与隐私

默认读取本机，应用没有远程调优服务，不上传硬件信息。配置快照和验证截图可能包含 CPU、主板、内存料号、BIOS 版本和自定义电源计划名称，分享前请自行检查。建议将个人文件保存在仓库外，或使用已忽略的 `snapshots\` 目录。

## 代码结构

- [Core](src/TayaGioc.Core) 定义快照模型、JSON 解析与一致性校验。
- [Windows](src/TayaGioc.Windows) 负责 WMI 设备清单、Win32 拓扑和负载采样。
- [Desktop](src/TayaGioc.Desktop) 提供 WPF 界面、数据源切换和离屏验证。
- [Tests](tests/TayaGioc.Tests) 包含无需测试框架的控制台断言。请用 `dev.ps1 test` 运行。
- [Tools](tools) 提供只读清单与核心探针。[建议契约](contracts/advice.schema.json) 目前仅用于离线测试。

## 后续方向

计划先增加可复核的基线对比和 Windows 设置变更预览，再研究逐核测试、DDR5 时序对照和模型辅助分析。当前版本没有连接模型 API、执行压力测试或写入硬件参数。
