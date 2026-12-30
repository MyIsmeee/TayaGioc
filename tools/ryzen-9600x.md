# Ryzen 5 9600X 供电实验手册

[返回操作手册](../README.md) · [平台读取](../README.md#核对-ryzen-5-9600x-平台)

以下命令在构建输出目录运行。涉及本机硬件的读取与仅分析文件的命令分列。

## 实机供电对照实验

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

## 离线核对供电

在发布目录运行以下命令。只读取指定文件，不启动本机监测，不覆盖已有文件。成功返回 0，文件或校验错误返回 1，命令用法错误返回 2。

### 分帧核对 PPT 与 Socket Power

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

### 核对负载切换后的响应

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

### 核对空白对照与中途读取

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

### 固定相位与早晚峰

用 `--experiment` 查看一组，用 `--power-phases` 按采集顺序汇总 1–8 组。两者都只处理指定文件。标准分窗报告本身没有额外的边界计数、负载时标和空读记录，不能单独用于这项检验。项目不提供启动负载的命令。

```powershell
.\TayaGioc.exe --experiment probe0.json phase0.json
dotnet .\TayaGioc.dll --power-phases probe0.json phase0.json probe1.json phase1.json phases.json
```

每组含一份完整 v2 原始报告和一份 UTF-8 相位记录（最多 64 KiB）。程序检查 SHA-256、平台、组序、时钟、计数和工作量末值。以下字段区分大小写，不允许重复键。精确排程见[读取器](../src/TayaGioc.Core/PowerPhaseFile.cs)，合成文件见[测试样例](../tests/TayaGioc.Tests/PowerPhaseFileTests.cs)。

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

### 重复脉冲与缓存对照

已有重复脉冲记录时，打开一组查看明细，或按采集顺序向 `--power-edc` 输入同次实验的 1–8 对文件。普通分窗采集不产生脉冲、缓存对照或实验记录，程序不会从曲线补造这些数据。

```powershell
.\TayaGioc.exe --experiment probe0.json edc0.json
dotnet .\TayaGioc.dll --power-timeline probe0.json edc0.json tracks.json
dotnet .\TayaGioc.dll --power-edc probe0.json edc0.json probe1.json edc1.json analysis.json
```

每组 18 个时点，间隔 1600 ms。前两个是参照请求，随后为四段低位、起点、中点、终点。S 在中点空等，C 只看已有副本，R 和 D 各请求新副本，用于检验重复性。S 和 C 不生成新 PM 帧。两线程脉冲均为 500 ms，计划停止到终点的间隔为 300、800、1900 或 2400 ms，每档两组。

EDC 文件须为 UTF-8 JSON，最多 512 KiB。版本 1，根字段为 `schemaVersion`、`experimentId`、`workload`、`workers`、`group`、`probeSha256`、`tickFrequency`、`originTick`、`spacingMs`、`lagMs`、`pulses` 和 `slots`。程序按摘要绑定带扩展原码的 v2 报告。每段保留两线程起止时标、迭代数、校验值和脉冲两端的 CCX 计数。每槽保留四次计数、实际回调与更新时标，分别记录操作前后的 334 个 32 位原码。空等没有副本，缓存仅读取一次，缺少的副本与更新时标使用 null。完整格式与排程见[校验器](../src/TayaGioc.Core/EdcFile.cs)和[合成样例](../tests/TayaGioc.Tests/EdcFileTests.cs)。

- `Boundaries` 以 d[26] 对照相邻实读的 CCX 均功率。另对 S、C 比较以中点分界的结果。需在 120 个实读区间内绝对数差中位不超过 0.5，且 S、C 各至少六组更接近真实分界。
- `Candidates` 按同一尺度核对 d[3]、d[26]、d[277]、d[220]、d[278]。区间误差中位不超过 0.5 且至少 108/120 不超过 1，才满足区间条件。R、D 的有载减无载差值另与 CCX 对照，要求幅度误差中位不超过 1 且至少 12/16 同向。指标不证明测点、时间窗或单位相同。
- `Peak` 用 R、D 中点与终点的最大值、时长加权均值、终点值预测 S、C 终点。误差先在组内平均，再按组等权。两半 CCX 差均不超过 2 W 的子集另列。八组齐全时检查副本质量、真实边界、重复性、缓存差异、早晚交互、全量与匹配集误差和参考项。另检验停止至终点四档间隔的衰减方向。单组不作总体判断。通过也不能证明硬件读清或保持时长。

### 单次平台验收与外部转储

**对照外部读回**　使用同一次[平台验收](../README.md#开发与验证)中保存的 `verification.json` 和 `snapshot.json`。先生成空白模板，再按已有的外部记录填写。没有同期读回时请保留空白模板。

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
