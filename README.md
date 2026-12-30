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
| 处理器 | 核对 Windows 核心拓扑、APIC、缓存、指令集、CCD 温度与逐核读数。支持的 9600X 还可查询 CPPC 能力和 SMU 核心槽位 |
| 内存 | 查看模组、插槽、Rank、位宽、配置电压及 PMIC 标识，对照固件时序、DDR5 控制器通道、EXPO 或外部记录 |
| 显卡 | 查看 NVML 设备 0 的规格、驱动、PCIe、显存、功率上限、时钟事件与风扇通道 |
| 传感器 | 按设备筛选、搜索和收藏指标。单击行查看趋势和来源，双击打开独立曲线。回放时可对照采样区间、关联负载与快照、汇总重复测量 |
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
```

实验适用于支持 RAPL 的单 CCD 9600X B0 与 PM 表 `0x00620105`。独立进程复用已有 PawnIO，约需 20 秒。最多请求 16 次 PM 表更新，每次在共享 PCI 锁内比较更新前后的 1336 字节缓存，从上一次请求结束到下一次开始至少间隔 1 秒。两种模式都只读一次能量单位，不启动负载，不查询 CPPC 或内存控制器，不修改调校参数。

| 命令 | 每帧 L3 CCX 计数器读取 | 可复算的区间 |
|---|---|---|
| `--power-probe`（报告 v1） | 请求前后各一次，合计最多 32 次 | 包含请求的整段，约 400 ms |
| `--power-probe-split`（报告 v2） | 每帧另在紧邻请求的前后各读一次，合计最多 64 次 | 保留整段，另算请求前、后各约 200 ms 的均功率。两段之间的间隙不计入分窗 |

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

- `Frames` 分列单调时钟与 UTC 请求时长、计数器区间和三个候选。请求时段包含等待 PCI 锁和检查副本。整段已包含分窗，不能重复累加，帧间空档不积分。v1 的分窗留空。
- `CcxPearsonR` 只用三个候选均为正的共同帧，逐列计算。少于三帧、该候选或对应 CCX 序列恒定时该项留空。相关系数只能描述同批数据的变化，不能反推固件平均时长。
- `Relations` 列出候选间距、功率差与电压乘电流差的残差、三轨两种电压乘电流的偏差和 d[64] 中正的 0.5 整数倍个数。`SumControl` 同时核对 d[26] 与 d[20..25] 之和、d[20..23] 之和加常数 2。若末两项均接近 1，两种算法可能同样吻合，不能把六项都解释为瓦数。

分帧模板绑定原报告的 SHA-256 和平台字段。每份文件填写一个来源，保留模板字段与版本，删除未测行，跨帧可复制行。使用 UTF-8 JSON，最多 256 KiB。没有独立记录时请保留空白模板。

| 字段 | 填写方式 |
|---|---|
| `sourceKind`、`source`、`basis` | `documentedReadback` 表示有依据的直接读回，`externalInstrument` 只接受插座功率和供电轨实测电压、电流、功率及温度。写明来源与版本、物理测点、采集路径、时间基准与误差依据 |
| `frameIndex`、`quantity`、`unit` | 帧号从 0 起，每帧每个量限一次。沿用模板量名和单位。`pptCurrent`、`socketPower` 均要求瓦数，不能填占用百分比、EPS 输入功率或整机功率 |
| `start`、`end`、`timingUncertaintyMs` | 实际测量起止时间，带时区，秒后最多 7 位小数。每端时钟误差上界以毫秒填非负数，不能把主机请求时间抄作外部采样时间 |
| `windowKind`、`value`、`uncertainty` | `direct` 为直接读回，`mean` 为区间均值，`peak` 为区间峰值。填写观测值和同单位的正绝对误差 |

读回须与指定主机请求有正时长重叠，计入时钟误差后不能跨到另一请求。两端各预留时钟误差及 UTC 与单调计时所得请求时长之差的绝对值。只有完整落入请求、时钟范围合理的 `direct` 才计算差值和误差范围判断，其余保留时段与排除原因。缺测候选不参与判断。

每条 PPT 当前量或插座功率记录都对照三个候选。同样，TDC 当前量和 VDD 电流分别对照 d[9]、d[50]，各轨请求与测量电压分别对照该轨的两个电压候选。EDC 当前量对照 d[64]，轨道功率依次对照 d[51]、d[56]、d[61]。数值落入误差范围无法证明来源独立或固件窗口一致。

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

仅验证离线样本时，在发布后运行 `dotnet artifacts\win-x64\TayaGioc.dll --verify artifacts\sample --sample`。此模式检查样本界面、合成 CPPC 结果、功耗与供电候选的深浅主题及模拟 CPU 响应的 JSON 往返，随后退出，不启动本机采集。不能与 `--minute`、`--save-snapshot` 或 `--platform` 合用。

仅在要验证上述 9600X 额外查询时，在实机验证命令末尾加 `--platform`。该选项检查六个核心的槽位、CPPC 能力和两个 DDR5 通道，并生成查询前后的界面截图。CAP2 逐线程核对值或缺测原因。普通 `verify` 不发起平台查询。

平台查询在连续记录结束后执行一次。收到响应后先将本次平台数据写入新文件 `platform.json`，保留原码供复核。后续检查失败时该文件仍可能存在，请以退出码和最终报告为准。目标文件已存在会取消平台查询。

9600X B0 的 `verification.json` 在 `monitoring.Platform` 下记录 SMU 查询起止时间。`Layout.PowerCandidates.Cells` 保留从零起的浮点索引、32 位原码、候选含义、参考项目、数值和缺测原因。以 PPT 当前值为例，[SMUDebugTool](https://github.com/irusanov/SMUDebugTool/blob/74a5f2776ae5b3a354055fc142005f618746f403/Utils/PowerLimitMap.cs#L161-L164) 的映射表将 d[7] 列为当前量，[Argus](https://github.com/Ray-lea/Argus/blob/9243c04f93f3009840730792bbc149d78f7d9ff7/crates/argus-service/src/sensors/cpu/known_smu.rs#L41-L65) 取 d[3]，两者分别保留。[ZenStates-Core](https://github.com/irusanov/ZenStates-Core/blob/66af5ae4871a478e492cef1f65db83c0ce2c41f6/Hardware/PowerTable.cs#L823-L840) 将 d[58] 解释为 MISC 请求电压，Argus 将它归入内存 I/O 电压。验收通过只说明候选字段结构完整，缺测可以追溯。报告中的常规 CPU 帧另行采样，不能用作同期读回。

[Core](src/TayaGioc.Core) 负责模型与校验，[Windows](src/TayaGioc.Windows) 负责设备读取，[Desktop](src/TayaGioc.Desktop) 管理 WPF 与采集会话，[Tests](tests/TayaGioc.Tests) 提供离线测试。依赖版本见[锁文件](src/TayaGioc.Desktop/packages.lock.json)和[第三方说明](src/TayaGioc.Desktop/ThirdPartyNotices.txt)。
