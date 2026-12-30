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
| 处理器 | 核对 Windows 核心拓扑、APIC、缓存、指令集、CCD 温度与逐核读数，查看 [Windows EMI 能量计](#windows-emi-能量计)。支持的 9600X 还可查询 CPPC 能力和 SMU 核心槽位 |
| 内存 | 查看模组、插槽、Rank、位宽、配置电压及 PMIC 标识，对照固件时序、DDR5 控制器通道、EXPO 或外部记录 |
| 显卡 | 查看 NVML 设备 0 的规格、驱动、PCIe、显存、功率上限、时钟事件与风扇通道 |
| 传感器 | 按设备筛选、搜索和收藏指标。单击行查看趋势和来源，双击打开独立曲线。回放时可对照采样区间、关联负载与快照、汇总重复测量 |
| 硬件错误 | 查询近 24 小时、7 天或 30 天的 WHEA 事件。最多展示 500 条，提示日志覆盖与截断情况 |
| 系统 | 查看 NVMe 健康日志、物理网卡、主板与系统信息，选择「对照快照」比较配置差异 |

「外观」可选择深色、浅色或跟随系统，调整密度与动画。动画不改变采样间隔。设备栏可收起。收藏、显示和采样偏好保存在 `%LOCALAPPDATA%\TayaGioc\display.json`。

## 选择数据源

- 「检测本机」启动采集。「打开快照」读取本程序导出的配置 JSON 或[平台探针](tools/Get-PlatformSnapshot.ps1)的清单，文件最大 2 MiB、解码后最多 1,048,576 个 UTF-16 代码单元。配置快照不含实时曲线、固件时序或原始 SPD。
- 「内置样本」使用[模拟配置](samples/demo.json)。样本、打开快照与 CSV 回放都暂停本机采集。
- 「供电实验」进入[离线实验工作区](#供电实验工作区)。先展示模拟数据，再用「打开报告」选择一份原始实验文件。
- 「单核实验」先展示三轮模拟数据。选择「打开原码」载入一份 [CoreTrial 文件](#单核实验)。导入失败会保留当前视图。
- 成功刷新或切换来源会结束连续记录、关闭独立曲线，清空历史缓冲和时序、SPD、快照对照。只想比较配置时，用系统页「对照快照」保留当前会话。

## Windows EMI 能量计

在「检测本机 → 处理器」查看系统已有的 [EMI 设备](https://learn.microsoft.com/en-us/windows-hardware/drivers/powermeter/energy-meter-interface)。后台按采样周期读取各设备，同设备一次读取全部通道。只对名称明确的 RAPL 封装和核心通道计算增量。P0 和核心编号来自通道名，不能按设备枚举顺序对应 Windows 核心。可用[单核实验](#单核实验)单独检查响应。封装和核心能量不可相加。

首轮等待基线。随后按同会话、同设备、同通道的相邻两轮[设备计数](https://learn.microsoft.com/en-us/windows/win32/api/emi/ns-emi-emi_channel_measurement_data)相减，能量差为 ΔpWh × 3.6 × 10⁻⁹ J，均功率为 0.036 × ΔpWh / Δ100ns W。设备时间未前进、计数回退、重名、通道改变或读取失败会显示原因。时间有效时保留零能量增量。悬停可看原码与主机调用时段。

「保存两轮原码」输出一份独立 JSON，不改变传感器 CSV、配置快照或原有封装功率来源。无可用 EMI 设备时其余监测继续。此接口不要求额外安装驱动。

## 分核能量与 SMU 槽位

适用于单 CCD 的 Ryzen 5 9600X B0。前两条命令在独立进程中读取本机硬件，须已有 PawnIO、可用的 Windows EMI 和完整的六核十二线程拓扑。先退出本程序的本机监测，并与其他底层读取工具错开。后三条命令仅分析指定文件，不查询硬件。请使用新的输出路径。

```powershell
dotnet .\TayaGioc.dll --power-counter-probe counters.json
dotnet .\TayaGioc.dll --power-slot-probe slots.json

dotnet .\TayaGioc.dll --power-counters counters.json counter-report.json
dotnet .\TayaGioc.dll --power-slots slots.json slot-report.json
dotnet .\TayaGioc.dll --power-core-slots trial.json trial-slots.json
```

**核心计数**　约 130 秒，129 轮。专用线程逐一绑定 LP 并恢复亲和性。读取 [AMD PPR 57896](https://www.amd.com/content/dam/amd/en/documents/processor-tech-docs/programmer-references/57896.zip) 中的能量单位 C001_0299 和 64 位核心计数 C001_029A。每轮从两侧夹住一次 EMI 采集，交替改变遍历顺序，不请求 PM 表。相邻两轮用两次前后读数的中点之差计算增量，内外界另列。同核 SMT 两侧分别验证，不能累加。

[读取与分析](src/TayaGioc.Core/CoreCounters.cs)接受 33 或 129 轮，前者仅供探索。两端采集各不超过 20 ms 且计数连续的完整区间才参与。按原始时间分为两半，各需至少 12 窗。按 Windows 核心顺序与 EMI Core0–5 比较全部 720 种排列。两半和两个 SMT 侧均须有相同的唯一最优排列，每核独立选择一致，平均绝对差不超过 0.02 J 且不超过本行次名的一半，才填写 `Assignment`。

`Esu` 使用读回指数，`Candidate15` 检验每计数 15 µJ 的报告尺度假设。后者还要求所有相邻 EMI 核心增量到该尺度整数倍的偏差不超过 1 pWh，内外界另按 ±2 计数核对。即使满足，也不能确定仪表独立性或校准实物能量。程序不改变 EMI 的 pWh 换算。

**槽位数值**　约 36 秒，33 轮。每轮在共享 PCI 锁内请求一次遥测副本，保留更新前后的 1336 字节，再于锁外读 EMI。仅接受表 `0x00620105` 和禁用掩码 `0x81`。[六槽对照](src/TayaGioc.Core/CoreSlots.cs)比较 EMI Core0–5 的区间均功率和 d[302..307] 原数值，另对照乘以 0.98304 的假设。缓存冲突、计量域缺失或时长不合格的窗口保留原因。自然活动的 32 窗前后各半，单核实验以前两轮选序、第三轮复核。查看 `Check` 下的 `TrainingWins`、`Ties` 与 `WorstRegression`。并列不指定唯一最优序。六槽的数值关联不能替代 d[325..332] 时钟响应，也不能确定电流、功率单位或 BIOS 编号。

原码与分析文件均独立保存。输入限 UTF-8、2 MiB。报告保留原文件 SHA-256。采集或分析失败返回 1，参数数量错误返回 2。成功返回 0 只说明命令完成，判据通过情况和排除原因须查看报告。

## 只读空闲监测

在单组、六核十二线程的 Windows 机器上，从发布目录运行以下命令。第一条约两分钟，只读系统计时和进程信息，不访问 PM 或 EMI，不启动负载。第二条离线重算。两条都要指定新文件。**原码和报告含进程名**，分享前请检查。

```powershell
dotnet .\TayaGioc.dll --power-idle-probe idle.json
dotnet .\TayaGioc.dll --power-idle idle.json idle-report.json
```

[采样器](src/TayaGioc.Windows/IdleReader.cs)从 Windows 拓扑取得同核两条 LP，每 250 ms 计划读取一次[逐 LP 计时](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntquerysysteminformation)，共 481 次。错过的时点跳过并计数。[报告](src/TayaGioc.Core/IdleSurvey.cs)保留 UTF-8 原码（上限 2 MiB）的 SHA-256。

- `WakeDelayMs` 是读取开始相对计划时点的延迟，按最近秩列出 P50、P95、P99 和最大值，包含定时器和调度开销。漏点、时长偏离超过 20%、端点读取超过 10 ms 或任一 LP 计时无效的区间留空。
- `Processors` 按[前窗判据](#单线程基线与干扰)检查目标、同胞和合计忙时。`LongestQuietMs` 累计连续合格短窗的实测时长。`QuietFull` 用相距五个周期的端点重算约 1.25 秒的完整窗。`Predictions` 列出连续 1、2、4 个安静短窗后，紧接的完整窗有多少次可判读、多少次仍安静。相邻预测会重叠，不能作为独立重复测量。
- `AfterFull` 检查一个完整安静窗后紧接的第二个完整窗。用 `QuietNext / KnownNext` 查看持续性，分母为零时无法判断。`DisjointPairs` 按时间先后只计互不重叠的安静窗对。自然空闲持续不保证工作时仍低干扰。
- `Sources` 仅列首尾都能按进程 ID、创建时间和名称匹配的 CPU 时间增量前 12 项及采样进程本身，按各自时段计算，单条 LP 为 100%。不保存进程 ID、路径或命令行。无法读取或匹配的进程按首尾分别计数。短命进程可能完全漏掉，无法据此定位某条 LP 的抢占者。

## 单核实验

从「数据来源 → 单核实验」打开工作区，或在发布目录用 `TayaGioc.exe --core-trial` 直接查看模拟数据。追加文件路径可打开 9600X B0 单线程实验原码。工作区不启动负载，不改变处理器页的编号。普通 EMI 导出、配置快照和[两个只读探针](#分核能量与-smu-槽位)均缺少逐次绑定与工作记录，不能代替单核实验原码。

| 视图 | 操作与读法 |
|---|---|
| 单核矩阵 | 同核两条 LP 分行，右列统计双窗合格次数。每格显示工作窗标记、有效 MHz、EMI 通道 E 和时钟槽 S 的强响应。感叹号表示强响应与排序假设冲突。单击选格，方向键移动，Home 和 End 到首末格，Enter 查看原码。「双窗合格」与「下一反例」按原始采集顺序循环定位 |
| 重复与干扰 | 选择轮次检查前窗、工作窗、等待时间和同步情况。复现误差分列有效频率、工作量、吞吐和核心能量。下方「逐 LP 覆盖」可切换到同一轮的其他 LP |
| 能量与原码 | 查看六通道工作和空闲读数、PM 与 EMI 的三端时差、d[64]、时钟槽、六槽数差、主机时段、EMI 累计原码、APERF、MPERF 和工作量。能量计量与强响应的时标筛查不同 |
| 槽位对照 | 按轮次或前后窗查看 6×6 平均绝对差矩阵，切换原数值与缩放假设。高亮全局唯一最优排列，最右列是逐通道单独比较。单击最大反例定位到相应轮次和原码行 |

在任一视图「导出分析」保存整份映射、基线、质量与槽位结果，等同于下方 `--power-core-quality`。模拟数据仅供预览。也可单独导出映射或基线。

```powershell
dotnet .\TayaGioc.dll --power-core-map trial.json mapping.json
dotnet .\TayaGioc.dll --power-core-baseline trial.json baseline.json
dotnet .\TayaGioc.dll --power-core-quality trial.json review.json
```

输入为一份 UTF-8 [CoreTrial v1–v3](src/TayaGioc.Core/CoreTrial.cs)，最大 2 MiB。完整合成样例见 [CoreTrialSample](src/TayaGioc.Core/CoreTrialSample.cs) 和 [CoreTrialTests](tests/TayaGioc.Tests/CoreTrialTests.cs)。[读取器](src/TayaGioc.Core/CoreTrialFile.cs)按固定顺序核对三轮，每轮 12 个逻辑处理器（LP）各一次。每次约 1.2 秒，保存起止时标、线程与逐 LP 的累计时间、APERF 与 MPERF、工作量及整数末值。每段有同一会话的三轮 EMI 原码、PM 低位与高位请求，各请求保留更新前后的 334 个 32 位字。输出到新文件，保留输入 SHA-256。分析结果不能重新作为原码导入。

v2 和 v3 均在工作前记录约 1.15 秒的逐 LP 计时。v3 的 `Preparation` 另记录等待起点、跳过的候选窗数、独立 PM 起点和工作前后 Tctl 原码。每个跳过的窗口消耗一个 EMI 序号，最多十个。选定起点之后的三次 EMI 读取必须连续，丢弃窗不进入基线。温度是两个采样点，不能表示整段峰值。

在 `Mapping.Cores` 中按 `WindowsCore` 查看同核两条 `Logical` 及其对应的完整 `Apic`。实验前后拓扑与工作线程起止身份须一致。程序按 AMD Core ID 顺序推导 `DerivedSlot`，另在 `Mapping.Pulses` 中独立比较六个核心通道和六个活动时钟槽。

- **EMI**　按设备时间分别计算空闲窗和工作窗的均功率，比较工作减空闲。最大增量须达到 2 W 且领先至少 1 W。任一核缺测，或任一区间的设备时长与主机读取结束间隔相差超过 5%，本次不计票。
- **SMU**　对 PM 表 `0x00620105` 的 d[325] 至 d[332] 按禁用位图筛选。工作中减工作前的最大时钟增量须达到 0.2 GHz 且领先至少 0.1 GHz。两次请求间是否出现缓存变化单列。
- **判读**　同核两条 LP 各至少两次指向相同目标，且没有相反的强响应。各来源须独立形成六核一一对应，才分别填写 `EmiCore` 和 `SmuSlot`。否则保留局部候选、票数和原因。结果仅适用于这份记录，无法证明 BIOS 编号或其他机器的槽位。

### 单线程基线与干扰

**双窗合格**　工作前每条 LP 计时覆盖须在 95%–105%，合计忙时不超过单个 LP 的 50%，目标与同胞各不超过 10%。前窗满足这些条件、工作窗低干扰且有效频率可用，才纳入 `Quality` 的双窗统计。同一 LP 至少两次合格才有重复样本。`Processors[].Needed` 列出各 LP 距两次还差几次，`RepeatError` 分指标计算合格段有效值的两两绝对差中位数，少于两次留空。v1 的前窗占用未知。筛查不改变全量映射，也不代表系统稳定。

**同步子集**　[对时](src/TayaGioc.Core/CoreWindowSync.cs)按同一通道计算 EMI 读取结束减 PM 更新结束。空闲前、工作前、工作后三端相邻做差，得到 EMI 主机间隔减 PM 主机间隔。v3 在等待后重建起点，低位缓存对照该起点，高位缓存对照低位。双窗合格、两次缓存一致、六个核心通道来源唯一且三端时差均不超过 10 ms 才计入 `Synchronized`。旧版在空闲前只能对照上一段高位，首段无前序，均不计入同步子集。主机对时无法确认固件实际积分窗口。设备时长、能量和通道归属独立核对。

`--power-core-baseline` 从同一份原码重新核对映射。查看 `Baseline.Pulses` 的单次读数和 `Processors` 的逐 LP 中位数、极值与中位绝对偏差（MAD）。`All` 保留全部测量，`LowInterference` 单列低干扰子集。根统计以各 LP 有效中位数等权汇总，`Count` 表示参与的 LP 数。只有一次读数时 MAD 留空。

| 项目 | 计量与限制 |
|---|---|
| 工作量与有效频率 | 吞吐量按整数迭代数和实际工作时长计算。目标 LP 整窗有效 MHz = ΔAPERF ÷ 两次计数读取间的主机秒数 ÷ 10⁶，包含空闲时间。APERF、MPERF 均须前进，整窗速率各不超过 8 GHz |
| 后台干扰 | 按线程内核与用户时间之和计算工作占比，各 LP 忙时占比为 1 − Δ空闲 ÷ (Δ内核 + Δ用户)。两侧边界读取各不超过 10 ms，线程时间及每个 LP 总计时均覆盖工作时长的 95%–105%，目标忙时与线程占比相差不超过 5 个百分点，同核另一 LP 忙时不超过 10%，其余十个 LP 合计不超过一个 LP 的 50%，才进入低干扰子集。排除原因在 `Activity.Exclusions`，累计时间不能识别具体进程或还原逐次抢占 |
| 核心能量 | `Channels` 按 EMI 通道名列出六个核心的工作窗能量、均功率及相对前置空闲窗的功率变化。设备时长与两次主机调用所允许的间隔相差最多 1 ms，工作窗两端额外时间各不超过 10 ms。仅全局 EMI 对应通过才填写 `Energy`。同核其他活动也会消耗能量 |
| 响应与复现 | `OrderCheck` 将强响应分别与 AMD Core ID 的升序位置、推导槽位对照，弱响应不计为冲突。子集不改变全量映射。d[64] 逐 LP 对照高减低中位数与高位两两绝对差中位数，至少两次有效配对才作比较。前序缓存冲突时保留原码、排除该对。旧版首个低位无前序，单列标记 |

## 供电实验工作区

从发布目录运行 `TayaGioc.exe --experiment` 可直接看模拟实验，追加文件路径可直接打开一份[供电实验原始报告](#实机供电对照实验)。两种启动方式均不检测本机。文件须为完整的 16 帧 PowerProbe v1 或 v2，UTF-8，最大 1 MiB。程序从原码和时标重算，拒绝不完整报告。导入失败会保留上次已打开的实验。

| 视图 | 如何核对 |
|---|---|
| 供电实验 | 对照 d[3]、d[26]、d[277] 和 EDC 候选 d[64]。图中各项量纲可能不同。选帧后单独列出 L3 CCX 整段、前后窗和相邻请求间均功率。v1 只提供整段，首帧没有上次请求 |
| 候选差值 | 比较 P = d[3] − d[26]、Δ277 = d[277] − d[26] 和 E49、E48 两种估计。估计用 d[49] 或 d[48] 乘以 I = d[9] − d[50]，残差为对应差值减估计 |
| 异常帧 | 上图保留全部原始索引。橙柱表示 E49 的绝对误差比预测零差更大，蓝柱表示更小。下表只列反例及排除帧。反号也算反例，平局单列。排除帧保留可算项和原因。反例只针对估计公式，不表示硬件故障 |
| 关联记录 | 打开外部 v2 报告后，选择同组的[固定相位记录](#固定相位与早晚峰)或[重复脉冲记录](#重复脉冲与缓存对照)。校验通过后显示「相位对照」或「EDC 对照」，单击行定位到对应帧。可导出单组结果 |
| 多源时间轴 | 按主机单调时钟展开 PM、CCX 窗口和候选帧。报告带有 EMI 记录时展示各通道，关联相位文件后加入双线程负载与空读。缺少时标不反推 |

单击图或表格行定位。图表聚焦时可用左右方向键、Home 和 End。「下一反例」循环定位，切换视图保留索引。悬停在帧详情标题上可查看八个候选的十六进制原码和缺测原因。横轴按从零开始的帧索引等距排列，不代表实际时长。

「导出分析」将当前文件的全部[分帧分析](#分帧核对-ppt-与-socket-power)保存到新 JSON，口径与 `--power-analysis` 相同。模拟实验不能导出。工作区不发起硬件读取或负载。

### 多源时间轴

单击时间轴定位游标，拖动平移，Ctrl + 滚轮围绕指针缩放。左右键按真实请求切帧，Home、End 跳到首末帧，加减键缩放，Esc 或双击恢复全程。「查看候选」打开最近的 PM 帧。游标与请求的时间差单列，邻近不代表同步。

各轨道独立缩放。短事件保证最小可见宽度，悬停查看实际时段。CCX 覆盖和负载时长各自在可见区间内取并集，避免重复计时。EMI 横轴以相邻两次主机读取结束时刻定位，色块显示设备时钟测得的区间均功率。单击色块查看该轮详情。设备时间未与固件时钟校准，不切分或拼接各域能量。

「导出时间轴」或以下离线命令将完整轨道和可用的 EMI 原码与差分保存至新文件。输入必须是原始报告，分析结果不能代替原码。

```powershell
dotnet .\TayaGioc.dll --power-timeline probe.json timeline.json
dotnet .\TayaGioc.dll --power-timeline probe0.json phase0.json timeline-with-events.json
```

## 记录与回放

| 操作 | 数据范围 |
|---|---|
| 设置采样 | 传感器页可选 1、2、3 秒。默认统计最近 60 秒，可输入 10–900 秒。N 秒窗口最多 N 帧，不含恰好 N 秒前的帧。缩小实时窗口后，移出的帧无法恢复 |
| 导出 CSV | 保存点击时统计窗口的全部指标列，筛选不影响范围。回放时只导出截至游标的窗口。请选择新文件，后台写完后才生成目标文件 |
| 连续记录 | 等首帧到达后，选新文件开始记录。首帧写入前不创建文件。重置统计不影响写盘。每段以约 30 MiB、10 万帧、300 万个指标单元三者中先到者为限，空值也计数。分段文件带 `-001` 等后缀。时间回退或写入积压会停止记录 |
| 回放 CSV | 打开本程序导出的 UTF-8 文件，保留原表头和列顺序。每份上限为 32 MiB、10 万帧、300 万个指标单元、512 个分核负载列。空文件或只有表头的记录无法回放 |

回放默认停在末帧，多帧文件从末帧播放会回到开头，每秒推进一帧。滑块按帧定位。负载和温度大图按原始时间绘制，单击或拖动选择最近的帧，获得焦点后可用左右键、Home、End。峰值按钮选中全文件首次达到对应最大值的帧。统计表与独立曲线以游标为窗口终点。

CSV、连续记录、负载结果模板和测量摘要均不覆盖已有文件。正常关闭窗口时会等待写入完成，失败时保留窗口并提示原因。回放时，时间轴、传感器详情与独立曲线按同一份文件的采样间隔判断断线。

### 区间对照

1. 打开 CSV，在「区间对照」中用滑块或功耗曲线移动游标，单击「设为起点」和「设为终点」选定 B。默认选中全段，包含首尾两帧。
2. 单击「固定 B 为 A」保留基线，再调整 B。也可用「载入 A」将另一份 CSV 的全段作为基线。切换回放视图保留区间，切换数据源清除两者。
3. 查看各项时间加权均值、峰值、覆盖率和均值差 B−A。负载差以百分点计。悬停查看有效样本数和覆盖秒数。「导出 CSV」仍保存截至游标的统计窗口。

各项按原始时间分别计算，只有相邻两帧均有效、时间递增且未断线时才累计时长。封装能耗按相邻功耗均值乘以间隔秒数累加，单位为焦耳。缺测部分不补算。孤立读数可参与峰值统计，没有有效时长时均值和能耗留空。比较前请核对机器、负载版本和完成量，传感器记录本身无法证明性能提升或稳定性。

### 负载结果

用已有任务的完成量和起止时间对照传感器记录。程序只读取按模板整理的结果，不启动负载。请保留每次运行的原始 CSV 和同期配置快照。

1. 回放 CSV，在「区间对照」选定 B，再到「负载结果」单击「导出模板」。未选区间时使用全段。模板填入当前 CSV 的 SHA-256 和起止时间。保留原文件的编码与换行，重新导出的 CSV 可能具有不同校验值。
2. 按实际结果校正 `start` 与 `end`，填写下表字段并保存。单击「导入 B」选择结果 JSON，再用「关联 B 快照」选择本次运行的配置快照。已有对应 JSON 可直接导入。
3. 比较同一文件中的两次运行时，先「固定 B 为 A」，再导入下一份 B 并关联快照。跨文件时用「载入 A」选择基线 CSV 和对应结果，再关联 A 快照。重新导入会清除该侧快照，失败保留原值。切换数据源清空两侧，区间选择和统计窗口不受导入影响。

| 模板字段 | 填写方式 |
|---|---|
| `platform` | 平台标识，建议使用不含个人信息的稳定别名 |
| `workload`、`version`、`scenario` | 负载名、版本、工况。工况应能区分输入、预设和线程数等条件 |
| `completed`、`unit` | 实际完成量与单位，如 `120` 和 `帧`。数值为 0.000000001 到 10¹⁵，最多 9 位小数，不用指数或引号 |
| `start`、`end` | 带时区的时间，如 `2026-01-01T10:00:00.250+08:00`。允许 Z 或 ±HH:mm，秒后最多 7 位小数。时段须为正且完整落在 CSV 内 |

使用 UTF-8 JSON，最多 32 KiB。保留模板字段及 `schemaVersion` 1，禁止重复字段。五个描述字段各为 1–128 个 UTF-16 代码单元，避免首尾空白和不可见字符。

吞吐率为完成量除以耗时。起止点在有效采样间隔内时，按相邻封装功耗线性插值，只积分重叠部分。功耗完整覆盖才计算每单位完成量消耗的焦耳数。缺测或断线不外推。功耗点数是时段内有读数的不同采样时刻数，包含起止点。短任务即使完整覆盖，也可能主要依赖边界插值。少于两个点时请谨慎解读能耗。

相对变化按 (B−A) ÷ A 计算，基线为零时留空。平台标识、负载、版本、工况、单位和完成量须相同，且两份快照的可比较字段须一致。缺少可核对的分核列、核心拓扑、处理器、主板、BIOS、系统、活动电源计划、内存容量或配置速率时，仅列出各自结果。快照由用户关联，文件校验无法证明实测身份、实际工作量或稳定性。

### 重复测量

在回放页选择「重复测量」，单击「当前 CSV」多选[负载结果](#负载结果) JSON，再选择这一批对应的配置快照。还可从「其他 CSV」逐批加入，或直接加入已关联快照的 A、B。每组最多 64 次，沿用上面的配置与负载核对规则。按绝对时间排序，允许首尾相接，跨文件也拒绝重复或重叠的时段。一项失败则整批不加入。

每次运行等权。耗时、吞吐率和单位能耗各自统计有效次数、中位数、极值和中位绝对偏差（MAD）。MAD 是各次值与中位数之差的绝对值再取中位数，少于两次有效值时留空。不会自动剔除极端值。功耗覆盖不全时，该次仍参与耗时与吞吐率统计。

「移除」和「清空」只影响本组。切换数据源前可「导出摘要」。JSON 保留负载条件、各次时段、原始 CSV 与快照的 SHA-256、读数覆盖和统计结果，不包含文件路径或设备清单。摘要不能作为单次结果重新导入。

也可在发布目录离线汇总同一份 CSV 的多次结果。下例将输出写到新文件 `summary.json`，不会启动本机采集。成功返回 0，读取、校验或写入失败返回 1，参数数量错误返回 2。

```powershell
dotnet .\TayaGioc.dll --series .\metrics.csv .\snapshot.json .\summary.json .\run-1.json .\run-2.json
```

## 核对 Ryzen 5 9600X 平台

本机监测识别到匹配的 6 核 12 线程拓扑和 DDR5 后，可在处理器页「核心能力与槽位」或内存页「DDR5 通道对照」单击「读取 SMU 与 UMC」。两页共用一次查询结果。刷新本机后可重新读取，原记录会随会话结束。平台查询结果不写入配置快照或传感器 CSV。

此功能复用已有 PawnIO 和 CPU 采集进程。查询会在共享 PCI 锁内选择读取地址、请求 SMU 遥测副本，不更改调校参数。常规监测不会自动发起这组额外查询。请与其他底层监测工具错开使用。

- **核心能力**　CPPC CAP1 的最高、标称、最低非线性和最低等级均为相对值，同核两条线程的能力字段须一致。它们不能换算为实测频率或负压余量。
- **受限最高等级**　[AMD Family 1Ah Model 44h B0](https://www.amd.com/content/dam/amd/en/documents/processor-tech-docs/programmer-references/57896.zip) 的 9600X 另查 CAP2。按 Windows 逻辑处理器顺序分列显示同核两条线程查询时的上限。悬停查看对应 APIC 和缺测原因。该等级综合多项约束，不能据此判定是否触发功耗墙或温度墙。
- **SMU 槽位**　只对已核对的 PM 表版本 `0x00620105` 解析核心槽位。禁用位图与时钟槽位一致时，再按 AMD Core ID 顺序推导。槽位从 0 起，不能当作 BIOS 编号。
- **功耗与供电**　9600X B0 核对 PM 表与六个槽位后，在处理器页单击「查看供电候选」，可跳到本次查询的对照表。表格并列显示 PPT、TDC、EDC 的上限与当前量候选，以及 SVI3 的 VDD、SOC、MISC 三条供电轨。悬停查看索引、原码、映射来源和缺测原因。「未映射」表示该参考项目没有对应字段，横线表示该项缺测。切页和定位不会重新采样这张表。

  19 个候选字段来自同一份 PM 表，含义与单位[尚待独立核验](#离线核对供电)。两列 TDC 当前量引用同一个字段。程序不计算占用率，不判断是否触发限制，也不将供电轨电压分配给单个核心。
- **内存通道**　两个 UMC 分列显示查询时的 P-state、启用片选、MCLK 和最多 25 项时序。片选不能直接对应 SMBIOS 插槽。三项有效读数相同才显示「一致」，任意两项有效读数不同则显示「差异」，其余显示「缺测」。差异本身不能证明内存不稳定。
- **导出通道**　分别保存该 UMC 的 MCLK 和有效时序，文件名包含控制器编号及 P-state。可以在「内存时序」中重新导入 A、B 比较纳秒值。固件卡的「导出时序」只保存固件数据。

### 实机供电对照实验

仅在需要额外硬件读取时使用。在发布目录中按需要选择**一条**命令，输出到已有目录下的新文件。请先保存所需记录，结束各 Windows 会话中的 TayaGioc 本机监测，并与其他底层工具错开使用。

```powershell
dotnet .\TayaGioc.dll --power-probe probe.json
dotnet .\TayaGioc.dll --power-probe-split split.json
dotnet .\TayaGioc.dll --power-probe-emi energy.json
```

实验适用于支持 RAPL 的单 CCD 9600X B0 与 PM 表 `0x00620105`。独立进程复用已有 PawnIO，约需 20 秒。最多请求 16 次 PM 表更新，每次在共享 PCI 锁内比较更新前后的 1336 字节缓存，从上一次请求结束到下一次开始至少间隔 1 秒。各模式都只读一次能量单位，不启动负载，不查询 CPPC 或内存控制器，不修改调校参数。

| 命令 | 每帧 L3 CCX 计数器读取 | 可复算的区间 |
|---|---|---|
| `--power-probe`（报告 v1） | 请求前后各一次，合计最多 32 次 | 包含请求的整段，约 400 ms |
| `--power-probe-split`（报告 v2） | 每帧另在紧邻请求的前后各读一次，合计最多 64 次 | 保留整段，另算请求前、后各约 200 ms 的均功率。两段之间的间隙不计入分窗 |
| `--power-probe-emi`（报告 v2） | 同分窗模式 | 每次成功复制后，在 PCI 锁外另读一轮 EMI，最多 16 轮。读取时间包含在后窗内，使用实际时长。保留同一份 PM 前缀中的 d[220]、d[278] 原码 |

EMI 的可用性独立于 PM 的 `Complete`。查看 `EmiFrames`、`EmiFailure` 和各轮或各通道的 `Reason`。离线读取接受同一会话最多 64 轮、每轮最多 32 个通道、通道名最长 128 个字符。设备编号仅在该会话内有效。

可选的 `ExtraWords` 按原始索引存储 16 组 `Index`、`D220`、`D278`，后两项是 32 位无符号原码。帧详情、时间轴和 `--power-analysis` 的 `Extended` 显示解码结果。缺少这些字段的旧报告仍可打开。两项目前未定名，数值筛查只用于对照。

报告保存原码、主机请求起止时间、单调时钟计数和分组统计。按 [AMD PPR 57896](https://www.amd.com/content/dam/amd/en/documents/processor-tech-docs/programmer-references/57896.zip) 第 296 页，`Energy.AverageWatts` 是两个计数时刻之间的 L3 CCX 域平均功率。该区间覆盖主机请求，固件实际采样时刻未知。用它观察有能量消耗时哪些字段仍为零，不能把它当作插座 PPT 或独立供电仪表读数。

`Complete` 表示取得 16 对有效布局与能量差分，v2 还要求每帧两段分窗均有效。`Comparison.Paired` 另计 d[3] 和 d[7] 同时有效的帧数，`Comparison.Comparable` 还要求 d[20] 至 d[25] 齐全。实验不补读。完整返回 0，不完整或文件错误返回 1，参数错误返回 2。已有文件不会覆盖。结果不完整时请核对 `StopReason` 和各帧的缺测原因。

### 离线核对供电

在发布目录运行以下命令。只读取指定文件，不启动本机监测，不覆盖已有文件。成功返回 0，文件或校验错误返回 1，命令用法错误返回 2。

#### 分帧核对 PPT 与 Socket Power

[AMD Ryzen Master 仪表](https://docs.amd.com/r/en-US/68886-ryzen-master-user-guide/Gauges)将 PPT 显示为 CPU 总插座功率的百分比，CPU Power 则只指 VDDCR CPU 的瓦数。PPT 当前量和插座功率可能反映同一物理量的不同处理方式。这里分开检验两种来源声明，保留 d[3]、d[26] 和 d[277] 三个候选，暂不认定哪一项对应哪个窗口。

用上面的完整 v1 或 v2 报告替换下例的 `probe.json`（UTF-8，最多 1 MiB）。第一条即可从原码复算，不需要外部文件。后两条只在要核对已有的同期读回时使用。

```powershell
dotnet .\TayaGioc.dll --power-analysis probe.json analysis.json
dotnet .\TayaGioc.dll --power-probe-template probe.json readings.json
dotnet .\TayaGioc.dll --power-probe-reference probe.json readings.json matched.json
```

- `Frames` 分列单调时钟与 UTC 请求时长、计数器区间和三个候选。请求时段包含等待 PCI 锁和检查副本。整段已包含分窗，不能重复累加，不对帧间空档插值。v1 的分窗留空。
- `CcxPearsonR` 只用三个候选均为正的共同帧，逐列计算。少于三帧、该候选或对应 CCX 序列恒定时该项留空。相关系数只能描述同批数据的变化，不能反推固件平均时长。
- `Relations` 列出候选间距、功率差与电压乘电流差的残差、三轨两种电压乘电流的偏差和 d[64] 中正的 0.5 整数倍个数。`SumControl` 同时核对 d[26] 与 d[20..25] 之和、d[20..23] 之和加常数 2。若末两项均接近 1，两种算法可能同样吻合，不能把六项都解释为瓦数。
- `Intervals` 仅对 v2 同文件内相邻的实际 PM 请求，用上次 `PostStartRaw` 至本次 `PreEndRaw` 的两个累积计数和单调时钟做差。此项单独接受 100–5000 ms，沿用单帧检查的能量单位及计数有效性规则。它与各帧窗口有重叠，不能累加。前后两个请求各自的前窗均功率之差（前次减本次），除以计数间隔毫秒，得到边界变化率。用它解释 d[277]−d[26]，`SlopeMs` 是过原点拟合系数，`AbsoluteResidual100Ms` 用固定 100 ms 系数核对偏差。这一探索性模型不能区分纯延迟和滤波，也不能证明固件窗口。
- `Joint` 固定使用 d[49] 或 d[48] 乘以电流差 d[9]−d[50]，分别对照 d[3]−d[26] 和 d[277]−d[26]。不调整比例或截距。以预测差值为零作对照，列出各帧残差、估计更接近的次数与逐次去掉一帧后相关系数的范围。汇总要求七项原值均为正。高相关仍可能有较大残差。
- `Exceptions` 列出 d[3]−d[26] 与 d[49]×(d[9]−d[50]) 反号或误差大于预测零差的帧。用整批 d[48]、d[49] 的最小至最大值检查换用其他正乘数能否消除反例，另核对用同表合计替代 d[26] 的结果。舍入界仅考虑五个输入各自最后一次就近舍入为 32 位浮点数，未覆盖上游传感器、量化、采样和滤波误差。
- `Peak` 在 d[64] 的连续正值中统计下降、平局和严格局部峰。下降可以排除本段内从不重置的累计最大值直接输出。`ShortestEnvelope` 用严格峰左右两帧的主机请求外端计时，不能当作 EDC 峰值保持时间。缺测或零值会中断相邻比较。

分帧模板绑定原报告的 SHA-256 和平台字段。每份文件填写一个来源，保留模板字段与版本，删除未测行，跨帧可复制行。使用 UTF-8 JSON，最多 256 KiB。没有独立记录时请保留空白模板。

| 字段 | 填写方式 |
|---|---|
| `sourceKind`、`source`、`basis` | `documentedReadback` 表示有依据的直接读回，`externalInstrument` 只接受插座功率和供电轨实测电压、电流、功率及温度。写明来源与版本、物理测点、采集路径、时间基准与误差依据 |
| `frameIndex`、`quantity`、`unit` | 帧号从 0 起，每帧每个量限一次。沿用模板量名和单位。`pptCurrent`、`socketPower` 均要求瓦数，不能填占用百分比、EPS 输入功率或整机功率 |
| `start`、`end`、`timingUncertaintyMs` | 实际测量起止时间，带时区，秒后最多 7 位小数。每端时钟误差上界以毫秒填非负数，不能把主机请求时间抄作外部采样时间 |
| `windowKind`、`value`、`uncertainty` | `direct` 为直接读回，`mean` 为区间均值，`peak` 为区间峰值。填写观测值和同单位的正绝对误差 |

读回须与指定主机请求有正时长重叠，计入时钟误差后不能跨到另一请求。两端各预留时钟误差及 UTC 与单调计时所得请求时长之差的绝对值。只有完整落入请求、时钟范围合理的 `direct` 才计算差值和误差范围判断，其余保留时段与排除原因。缺测候选不参与判断。

每条 PPT 当前量或插座功率记录都对照三个候选。同样，TDC 当前量和 VDD 电流分别对照 d[9]、d[50]，各轨请求与测量电压分别对照该轨的两个电压候选。EDC 当前量对照 d[64]，轨道功率依次对照 d[51]、d[56]、d[61]。数值落入误差范围无法证明来源独立或固件窗口一致。

#### 核对负载切换后的响应

使用已留存的 v2 分窗报告和同一单调时钟记录的线程切换时刻。命令仅读取文件，不启动负载。按时间顺序输入 1–16 对文件，最后一个参数是新报告。

```powershell
dotnet .\TayaGioc.dll --power-response split.json steps.json response.json
```

每份 `steps.json` 为最多 32 KiB 的 UTF-8 JSON，拒绝重复字段。负载记录由实验方提供，不能根据 PM 表的变化反推后填。每组 16 帧按顺序分成四段，每段依次观测低负载参照、负载开启后、高负载参照、负载停止后。第一个参照窗前负载应已关闭。

| 字段 | 约定 |
|---|---|
| `schemaVersion`、`probeSha256`、`tickFrequency` | 版本 1、对应分窗原文件的 SHA-256、与其相同的单调时钟频率 |
| `experimentId`、`workload`、`workers` | 同一开机会话内的实验标识、含版本与参数的负载描述、1–12 个工作线程。跨文件须相同 |
| `pulses` | 按顺序放四个对象。每个对象包含 `targetMs`（两次切换到对应请求的计划间隔，整数 0–1000 ms）、`startTicks` 和 `stopTicks`。两个数组按相同线程顺序各填每个线程的实际切换时刻，使用与探针相同基准的整数计数 |

所有线程的切换必须晚于上一参照窗的终点，且不晚于本次主机请求开始。每个边沿的 `EarliestMs` 从最后切换的线程计到请求开始，`LatestMs` 从最早切换的线程计到请求结束。分组依据计划间隔和方向，先查实际范围是否重叠。`TargetMissMs` 是计划间隔到该范围的最短距离。时间范围只描述主机观测，无法确定固件的内部采样时间。

归一化进度以切换前的参照为 0、切换后的参照为 1，保留越界值。下降沿复用同段开头的低负载参照。高负载参照的两个 CCX 窗口均值中较低者，需比低负载参照中较高者至少高 5 W。d[3]、d[26]、d[277] 的参照增量也需各自至少为 5，且参照和该边沿的三个原值均为正。这些门槛用于避免微小分母放大波动。未通过时保留原值和原因，归一化留空。

`PairedFractionGap` 在同一边沿先算 d[26] 进度减 d[277] 进度再汇总。正值表示这一帧 d[26] 的归一化进度较高。`Oriented26Minus277` 保留未经基线校正的原值差，下降沿取反。背景任务、温升、分窗内负载混合和参考点漂移均会影响结果。单个差值或相位组不能证明延迟、滤波算法或供电轨归属。

#### 核对空白对照与中途读取

用 `--power-controls` 分析额外保留了恢复低参照、空白段与省略中途 PM 请求的实验。按同一开机时段的采集顺序输入 1–16 对文件，最后指定新报告。命令不生成负载或发起硬件请求。普通分窗记录缺少切换时标，不能事后从功耗曲线补造。

```powershell
dotnet .\TayaGioc.dll --power-controls probe0.json controls0.json probe1.json controls1.json report.json
```

每份 v2 报告仍含 16 帧。下表三段可交换顺序，每种各一次。低参照在负载开始前取得，恢复低参照在负载结束后另取。每个时段均记录真实工作线程的切换时刻。

| 标记 | PM 帧数 | 观测顺序 |
|---|---:|---|
| R | 6 | 前低、开启后、高参照、停止后、共同终点、恢复低 |
| S | 5 | 前低、开启后、高参照、共同终点、恢复低。停止后的中途请求改为只保留能量计数和计时 |
| B | 5 | 相同时间安排的前低、开启后、中间参照、停止后、恢复低。工作线程只等待，不执行计算 |

每份 `controls.json` 使用 UTF-8，最多 32 KiB，字段名区分大小写，不允许重复键。保留以下九个字段。

- `schemaVersion` 为 1。`probeSha256`、`tickFrequency`、`experimentId`、`workload`、`workers` 按[阶跃记录](#核对负载切换后的响应)填写。
- `targetMs` 为开启和停止后到对应观测的计划延时，整数 1–1800 ms。共同终点相对停止的计划延时为 `targetMs` 加 1200 ms。
- `pulses` 依实际顺序放三个对象。每项包含 `kind`（R、S 或 B）、`startTicks`、`stopTicks` 与 `iterations`，三个数组按相同线程顺序填写单调时钟起止计数和整数工作量。B 每线程工作量为零，R、S 每线程均须为正。
- `sham` 记录 S 省略 PM 时的实际时标及四次能量计数。含递增的非负组号 `group`，依次是四个计数时刻 `first`、`pre`、`post`、`last` 与对应无符号十进制原码 `a`、`b`、`c`、`d`。另在 `pre` 与 `post` 之间用 `q` 和 `finish` 标记空等的开始与结束。所有时标均使用与探针同源的整数时钟计数。

从最后切换的线程到主机请求开始或空等开始计时。目标偏差、线程切换分散、各线程脉宽差、组内对应观测时距差、高参照到停止及停止到恢复低的时距差均不得超过 20 ms。这个容差只用于检查记录是否可配对，不能当作仪器精度。

- `Edges` 上升沿以开启后减前低，下降沿以高参照减停止后。分别扣除同相位 B 的变化，再除以实载的高低跨度。上升用前低，下降用恢复低，沿用 5 W 与候选增量 5 的筛查条件。S 没有停止后的中途读数，不为它生成下降沿。两次上升共用同一段空白。
- `PairedFractionGap` 用各自跨度归一化后相减，`SharedSpanGap` 用同一 d[26] 跨度换算校正后的差。检查 `Reversed` 和 `WithinAnchors`，避免把参照跨度差或越界读数解释为固定延迟。计划延时不等于固件窗口。
- `ReadEffect` 比较 S 与 R 共同终点的 d[64]、d[9] 和 d[50]。差值均为 S 减 R，另列扣除高参照差和前低差的结果。按延时和先后次序分组。差异只能提示读取相关效应，不能单独证明读后清零。终点前已经消失的短时效应也无法排除。
- `Runs[].EndpointWindows` 对照终点与上一实际 PM 请求之间的 CCX 区间。`Read` 从 R 的中途请求算起，`Skip` 从 S 的高参照算起。`SkipFromSham` 假设 S 的空等也分隔了窗口，以空等后的计数另算一次，供同一终点比较。这项假设不向原始帧中插入虚构请求。
- `Joint` 和 `Exceptions` 沿用联合差值检验，索引按输入顺序连续编号，每份 16 帧。来源、工作量和省略读取的声明仍需原始记录佐证。

#### 固定相位与早晚峰

用 `--experiment` 查看一组，用 `--power-phases` 按采集顺序汇总 1–8 组。两者都只处理指定文件。标准分窗报告本身没有额外的边界计数、负载时标和空读记录，不能单独用于这项检验。项目不提供启动负载的命令。

```powershell
.\TayaGioc.exe --experiment probe0.json phase0.json
dotnet .\TayaGioc.dll --power-phases probe0.json phase0.json probe1.json phase1.json phases.json
```

每组含一份完整 v2 原始报告和一份 UTF-8 相位记录（最多 64 KiB）。程序检查 SHA-256、平台、组序、时钟、计数和工作量末值。以下字段区分大小写，不允许重复键。精确排程见[读取器](src/TayaGioc.Core/PowerPhaseFile.cs)，合成文件见[测试样例](tests/TayaGioc.Tests/PowerPhaseFileTests.cs)。

| 字段 | 内容 |
|---|---|
| `schemaVersion`、`experimentId`、`workload`、`workers` | 版本 1、同次实验标识、`Integer-LCG-v1 2 workers`、2 |
| `group`、`probeSha256`、`tickFrequency`、`originTick`、`spacingMs` | 组号 0–7、原始报告摘要、单调时钟频率、首个计划请求时标、1200 ms |
| `pulses` | 六段，依次为两个 P 和按组轮换的 ER、ES、LR、LS。每段含 `group`、`kind`、`targetMs`，以及两线程各自的 `startTicks`、`stopTicks`、`iterations`、`sums` |
| `boundary` | 前十帧各十条附加能量计数。每条含 `frame`、`leadMs`、`tick` 和十六进制 `raw`。依次提前 400、320、200、160、120、100、80、60、40、20 ms。另从 v2 取前窗起止两个计数 |
| `shams` | ES、LS 各一条，将[空读记录](#核对空白对照与中途读取)中的 `group` 换为 `kind`，其余十个时标和原码字段相同 |

**时间响应。** 前十帧由两段低位、上升、高位、下降、恢复组成。切换分别在上升和下降帧的计划请求前 30、70、95 或 170 ms 发生。同一相位重复四段。请求、切换和附加计数使用 10 ms 迟到容差，比较使用实测时标。额外短窗只参与边界积分，不更改单帧 CCX 的时长限制。

`Timing` 用既有请求区间的过原点拟合值固定 τ = 94.3574 ms。按计数差复算各小段均功率，将前窗终点记作年龄零点。纯延迟积分取最近 τ 内的面积，低通积分按 exp(−年龄/τ) 加权，最早一段均值延伸到未观测尾部。两种预测均用前一次积分减本次积分，再除以真实请求间计数时长，比较 d[277]−d[26]。报告另列请求缺口和未观测尾部权重。

`RelativeSupport` 只在 32 个升降沿齐全时判定。总体平均绝对误差须优于另一模型和零差，上升、下降分别优于另一模型，且赢得至少 6 组。未分出时为 `undetermined`，资料不足时为空。高位、恢复仅供辅助。相邻区间共享边界，这项比较不能确定固件实现。

**中途请求。** 后四段各占两个 1200 ms 半程，起点沿用前一段终点。500 ms 脉冲居前半程（E）或后半程（L）。R 在中点请求 PM，S 只读计数，所以每组共 18 个时点、16 个 PM 帧。`Peak` 在同组内比较 S−R 终点差的早峰减晚峰，再用 R 中点和终点的最大值、按两半实测时长加权的均值分别预测 S 终点。两半 CCX 均功率各相差不超过 2 W 的配对另列。

八组齐全时，至少六组 d[64] 早晚双差为正且中位为正，最大值预测的平均绝对误差更低，两个参考项 d[9]、d[26] 均由加权均值胜出，才相对支持按请求分段取峰。不同脉冲的瞬时峰值可能不同，不能由此确认 EDC 身份、保持时间或读取清零。

#### 重复脉冲与缓存对照

已有重复脉冲记录时，打开一组查看明细，或按采集顺序向 `--power-edc` 输入同次实验的 1–8 对文件。普通分窗采集不产生脉冲、缓存对照或实验记录，程序不会从曲线补造这些数据。

```powershell
.\TayaGioc.exe --experiment probe0.json edc0.json
dotnet .\TayaGioc.dll --power-timeline probe0.json edc0.json tracks.json
dotnet .\TayaGioc.dll --power-edc probe0.json edc0.json probe1.json edc1.json analysis.json
```

每组 18 个时点，间隔 1600 ms。前两个是参照请求，随后为四段低位、起点、中点、终点。S 在中点空等，C 只看已有副本，R 和 D 各请求新副本，用于检验重复性。S 和 C 不生成新 PM 帧。两线程脉冲均为 500 ms，计划停止到终点的间隔为 300、800、1900 或 2400 ms，每档两组。

EDC 文件须为 UTF-8 JSON，最多 512 KiB。版本 1，根字段为 `schemaVersion`、`experimentId`、`workload`、`workers`、`group`、`probeSha256`、`tickFrequency`、`originTick`、`spacingMs`、`lagMs`、`pulses` 和 `slots`。程序按摘要绑定带扩展原码的 v2 报告。每段保留两线程起止时标、迭代数、校验值和脉冲两端的 CCX 计数。每槽保留四次计数、实际回调与更新时标，分别记录操作前后的 334 个 32 位原码。空等没有副本，缓存仅读取一次，缺少的副本与更新时标使用 null。完整格式与排程见[校验器](src/TayaGioc.Core/EdcFile.cs)和[合成样例](tests/TayaGioc.Tests/EdcFileTests.cs)。

- `Boundaries` 以 d[26] 对照相邻实读的 CCX 均功率。另对 S、C 比较以中点分界的结果。需在 120 个实读区间内绝对数差中位不超过 0.5，且 S、C 各至少六组更接近真实分界。
- `Candidates` 按同一尺度核对 d[3]、d[26]、d[277]、d[220]、d[278]。区间误差中位不超过 0.5 且至少 108/120 不超过 1，才满足区间条件。R、D 的有载减无载差值另与 CCX 对照，要求幅度误差中位不超过 1 且至少 12/16 同向。指标不证明测点、时间窗或单位相同。
- `Peak` 用 R、D 中点与终点的最大值、时长加权均值、终点值预测 S、C 终点。误差先在组内平均，再按组等权。两半 CCX 差均不超过 2 W 的子集另列。八组齐全时检查副本质量、真实边界、重复性、缓存差异、早晚交互、全量与匹配集误差和参考项。另检验停止至终点四档间隔的衰减方向。单组不作总体判断。通过也不能证明硬件读清或保持时长。

#### 单次平台验收与外部转储

**对照外部读回**　使用同一次[平台验收](#开发与验证)中保存的 `verification.json` 和 `snapshot.json`。先生成空白模板，再按已有的外部记录填写。没有同期读回时请保留空白模板。

```powershell
dotnet .\TayaGioc.dll --power-template verification.json snapshot.json reference.json
dotnet .\TayaGioc.dll --power-reference verification.json snapshot.json reference.json comparison.json
```

| 模板字段 | 填写方式 |
|---|---|
| `sourceKind` | `documentedReadback` 表示有资料可核查的直接读回。`externalInstrument` 只对照供电轨的测量电压、电流和 VRM 温度 |
| `source`、`basis` | 分别写明来源与版本，以及可核查的底层路径、物理量定义与采样依据。各 1–512 个可见字符 |
| `start`、`end` | 单次读回的实际起止时间，带时区，秒后最多 7 位小数。时长须为正且完整落在报告的 `SmuQueryStart` 至 `SmuQueryEnd` 内。不能用邻近帧或跨时段均值补齐 |
| `readings` | 删除未测项，保留 1–18 个不同物理量。沿用模板中的 `quantity` 和 `unit`，填写读数 `value` 与同单位的正绝对误差 `uncertainty`。按 W、A、V、°C 填写，勿用仪表百分比或封装功耗代替 PPT |

保留其余字段，使用 UTF-8 JSON，最多 32 KiB。程序核对原文件 SHA-256、平台信息和原码。新报告必须带有与所选快照匹配的摘要。缺少摘要字段的旧报告仅按配置字段与时段筛查，要求快照采集时间在 SMU 查询前 120 秒内，标为 `legacyTimeAndFields`。模板含主板与 BIOS，分享前请检查。

同一个 `pptCurrent` 读数同时对照 d[3] 与 d[7]。结果给出候选值减读回值的差及是否落在声明误差范围内。文件声明无法证明底层来源独立或固件实际采样时刻。重复解码同一张 PM 表、使用不同工具名称或数值接近，都不能确认映射。

**检查外部 PM 表**　接受 [gnr-smu 的 9600X 样本格式](https://github.com/stuffandnothing/gnr-smu/tree/f14fbc4ecab882a480edaf2eb1aa69959c310429/tests/fixtures/granite_ridge/9600x)。按顺序指定元数据和两份 1828 字节的原始文件，保留文件名。程序只解析前 1336 字节，按时钟推断活动槽位。

```powershell
dotnet .\TayaGioc.dll --power-dump meta.json pm_table_idle.bin pm_table_load.bin dump.json
```

报告将 d[3]、d[7] 与 d[26]、d[277] 及 d[20] 至 d[25] 的合计分别对照，并列出三轨候选电压乘以电流的推算值及镜像字段原码比较。合计缺项时不计算对应差值。此检查只描述同表数值关系，不会把外部样本当成本机测量。

复核上述两份公开样本时，d[3] 随工况变化，d[7] 两次均为零，d[26] 最接近合计。当前优先核验 d[3]，不将 d[7] 用作通用实时 PPT。多个字段会随负载一起变化，判断字段含义仍需同机独立读回。

## 核对内存配置

支持的 AM5 DDR5 平台通过 AMD_ACPI 查询固件当前值。读数经过字段、回显和范围校验。数据速率按 MCLK × 2 换算。EXPO 的 CL 需与 tAA 和档案时钟换算出的最小整数周期一致。识别到档案不能证明它已启用。

- 有固件时序时可「导出时序」，仅保存有效的 MCLK、FCLK 和时序周期。下次检测可导入基线为 A，再把固件读数设为 B。重新导入 A 会清空 B。两份记录分别按各自的 MCLK 换算纳秒值，缺少 MCLK 时不换算。
- 时序文件接受 UTF-8 的 `.txt` 和 `.tsv`，每份最多 32 KiB。每行一项，如 `MCLK=2400` 或 `tCL=40`。时钟用 MHz，时序用整数周期。支持的字段见内存页。
- 清单中有 DDR5 模组时可「导入 SPD」。支持 DDR5 SPD 1.x 原始二进制文件，512 字节只解析基础区，1024 字节可另查 EXPO 和 XMP 扩展，各区分别校验 CRC。外部文件不绑定本机插槽。

## 读数与隐私

- **CPU**　Ryzen 遥测依赖已有的 PawnIO 驱动与 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6)。Windows 负载可独立工作，首次采样和多处理器组环境的 CPU 总负载留空。Windows 核心索引、传感器编号和 BIOS 编号不可按行对应。请错开直接读取同一硬件接口的工具。
- **显卡**　使用系统驱动提供的 [NVML](https://docs.nvidia.com/deploy/nvml-api/) 和 [NVAPI](https://github.com/NVIDIA/nvapi)。设备唯一匹配时才补充 NVAPI 数据。风扇目标不能代替转速计读数。
- **存储**　约每 15 秒查询，Windows 磨损指示与 NVMe 寿命已用来源不同，不能互换。

传感器缺测显示横线，CSV 留空，统计只计算有效样本。无 WHEA 记录不能证明稳定。程序不上传数据，不安装驱动。快照、CSV、负载结果、时序与验证截图可能包含设备型号、采样时间或运行状态，分享前请检查。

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

如需留存同期配置，在验证命令末尾加 `--save-snapshot`。此选项将本次采集的配置另存为 `snapshot.json`，不覆盖已有文件。验证目录中的 `workload-*.json` 与 `series.json` 使用模拟工作量，只用于核对回放流程。

在发布目录用下列命令单独验证。请使用独立的新目录，截图可能包含文件名和实测值。前四条命令不启动本机监测。`--emi` 是实机读取，仅枚举 Windows EMI 并取两轮计数，不请求 PM。各模式均不能与 `--minute`、`--save-snapshot` 或 `--platform` 合用。

```powershell
dotnet .\TayaGioc.dll --verify sample --sample
dotnet .\TayaGioc.dll --verify timeline --experiment probe.json
dotnet .\TayaGioc.dll --verify phase --experiment probe0.json phase0.json
dotnet .\TayaGioc.dll --verify edc --experiment probe0.json edc0.json
dotnet .\TayaGioc.dll --verify meter --emi
```

单核工作区另用 `dotnet .\TayaGioc.dll --verify 新目录 --core-trial [trial.json]` 离屏验证。省略路径时使用模拟数据。目录应为空。提供原码时另外生成完整的 `review.json`，可与离线命令的导出结果核对。

仅在要验证上述 9600X 额外查询时，在实机验证命令末尾加 `--platform`。该选项检查六个核心的槽位、CPPC 能力和两个 DDR5 通道，并生成查询前后的界面截图。CAP2 逐线程核对值或缺测原因。普通 `verify` 不发起平台查询。

平台查询在连续记录结束后执行一次。收到响应后先将本次平台数据写入新文件 `platform.json`，保留原码供复核。后续检查失败时该文件仍可能存在，请以退出码和最终报告为准。目标文件已存在会取消平台查询。

9600X B0 的 `verification.json` 在 `monitoring.Platform` 下记录 SMU 查询起止时间。`Layout.PowerCandidates.Cells` 保留从零起的浮点索引、32 位原码、候选含义、参考项目、数值和缺测原因。以 PPT 当前值为例，[SMUDebugTool](https://github.com/irusanov/SMUDebugTool/blob/74a5f2776ae5b3a354055fc142005f618746f403/Utils/PowerLimitMap.cs#L161-L164) 的映射表将 d[7] 列为当前量，[Argus](https://github.com/Ray-lea/Argus/blob/9243c04f93f3009840730792bbc149d78f7d9ff7/crates/argus-service/src/sensors/cpu/known_smu.rs#L41-L65) 取 d[3]，两者分别保留。[ZenStates-Core](https://github.com/irusanov/ZenStates-Core/blob/66af5ae4871a478e492cef1f65db83c0ce2c41f6/Hardware/PowerTable.cs#L823-L840) 将 d[58] 解释为 MISC 请求电压，Argus 将它归入内存 I/O 电压。验收通过只说明候选字段结构完整，缺测可以追溯。报告中的常规 CPU 帧另行采样，不能用作同期读回。

[Core](src/TayaGioc.Core) 负责模型与校验，[Windows](src/TayaGioc.Windows) 负责设备读取，[Desktop](src/TayaGioc.Desktop) 管理 WPF 与采集会话，[Tests](tests/TayaGioc.Tests) 提供离线测试。依赖版本见[锁文件](src/TayaGioc.Desktop/packages.lock.json)和[第三方说明](src/TayaGioc.Desktop/ThirdPartyNotices.txt)。
