using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

internal static class PowerCommands
{
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.CjkUnifiedIdeographs,
            UnicodeRanges.CjkSymbolsandPunctuation, UnicodeRanges.HalfwidthandFullwidthForms, UnicodeRanges.Latin1Supplement)
    };

    internal static string AnalysisJson(PowerProbeFile probe, object? analysis) =>
        JsonSerializer.Serialize(analysis ?? PowerWindowAnalysis.Analyze(probe), Format);

    public static async Task<int> RunAsync(string[] args)
    {
        string command = args[0].ToLowerInvariant();
        if (args is ["--power-idle-probe", var idle] && !string.IsNullOrWhiteSpace(idle) &&
            !idle.StartsWith("-", StringComparison.Ordinal))
            return await Task.Factory.StartNew(() => Survey(idle), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (args is ["--power-counter-probe" or "--power-slot-probe", var output] &&
            !string.IsNullOrWhiteSpace(output) && !output.StartsWith("-", StringComparison.Ordinal))
            return await Task.Factory.StartNew(() => CoreProbeReader.Run(output, command == "--power-slot-probe"),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (args is ["--power-probe" or "--power-probe-split" or "--power-probe-emi", var path] && !string.IsNullOrWhiteSpace(path) &&
            !path.StartsWith("-", StringComparison.Ordinal))
            return await Task.Run(() => Probe(path, command != "--power-probe", command == "--power-probe-emi"));
        int count = command switch
        {
            "--power-dump" or "--power-reference" => 5,
            "--power-template" or "--power-probe-reference" => 4,
            "--power-analysis" or "--power-probe-template" or "--power-core-map" or "--power-core-baseline" => 3,
            "--power-counters" or "--power-slots" or "--power-core-slots" => 3,
            "--power-core-quality" or "--power-idle" => 3,
            "--power-timeline" when args.Length is 3 or 4 => args.Length,
            "--power-phases" or "--power-edc" when args.Length is >= 4 and <= 18 && args.Length % 2 == 0 => args.Length,
            "--power-response" or "--power-controls" when args.Length >= 4 && args.Length <= 2 + 2 * PowerResponse.MaxRuns &&
                args.Length % 2 == 0 => args.Length,
            _ => 0
        };
        if (args.Length != count || args.Skip(1).Any(s => s.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("用法：--power-dump meta.json pm_table_idle.bin pm_table_load.bin 新报告.json\n" +
                "      --power-template verification.json snapshot.json 新模板.json\n" +
                "      --power-reference verification.json snapshot.json 读回.json 新报告.json\n" +
                "      --power-analysis probe.json 新报告.json\n" +
                "      --power-core-map 单核原码.json 新报告.json\n" +
                "      --power-core-baseline 单核原码.json 新报告.json\n" +
                "      --power-counters 双侧计数原码.json 新报告.json\n" +
                "      --power-slots 槽位原码.json 新报告.json\n" +
                "      --power-core-slots 单核原码.json 新报告.json\n" +
                "      --power-core-quality 单核原码.json 新报告.json\n" +
                "      --power-idle 空闲原码.json 新报告.json\n" +
                "实机读取：--power-idle-probe 新原码.json（含进程名）\n" +
                "实机读取：--power-counter-probe 或 --power-slot-probe 后接新原码.json\n" +
                "      --power-timeline probe.json [phase.json 或 edc.json] 新报告.json\n" +
                "      --power-edc probe.json edc.json [更多成对文件] 新报告.json\n" +
                "      --power-response probe.json steps.json [更多成对文件] 新报告.json\n" +
                "      --power-controls probe.json controls.json [更多成对文件] 新报告.json\n" +
                "      --power-phases probe.json phase.json [更多成对文件] 新报告.json\n" +
                "      --power-probe-template probe.json 新模板.json\n" +
                "      --power-probe-reference probe.json 读回.json 新报告.json\n" +
                "实机读取：--power-probe、--power-probe-split 或 --power-probe-emi 后接新报告.json");
            return 2;
        }
        try
        {
            // Only these explicitly named files are read. No window or CPU session is created.
            await MetricLog.ExportTextAsync(args[^1], () =>
            {
                object result = command switch
                {
                    "--power-dump" => Dump(SmuDump.Open(args[1], args[2], args[3])),
                    "--power-template" => PowerReference.Template(args[1], args[2]),
                    "--power-reference" => PowerReference.Compare(args[1], args[2], args[3]),
                    "--power-analysis" => PowerWindowAnalysis.Analyze(PowerProbeFile.Open(args[1])),
                    "--power-core-map" => CoreReport(CoreTrialFile.Open(args[1])),
                    "--power-core-baseline" => Baseline(CoreTrialFile.Open(args[1])),
                    "--power-counters" => CoreCounters.Open(args[1]),
                    "--power-slots" => CoreSlots.Open(args[1]),
                    "--power-core-slots" => TrialSlots(CoreTrialFile.Open(args[1])),
                    "--power-core-quality" => CoreWorkspace.Open(args[1]).Analysis(),
                    "--power-idle" => IdleSurvey.Open(args[1]),
                    "--power-timeline" => PowerTimeline.Open(args[1], args.Length == 4 ? args[2] : null),
                    "--power-response" => PowerResponse.Analyze(args[1..^1]),
                    "--power-controls" => PowerControls.Analyze(args[1..^1]),
                    "--power-phases" => PowerPhases.Analyze(args[1..^1]),
                    "--power-edc" => EdcAnalysis.Analyze(args[1..^1]),
                    "--power-probe-template" => PowerProbeReference.Template(PowerProbeFile.Open(args[1])),
                    "--power-probe-reference" => PowerProbeReference.Compare(PowerProbeFile.Open(args[1]), args[2]),
                    _ => throw new InvalidOperationException()
                };
                return JsonSerializer.Serialize(result, Format);
            });
            Console.WriteLine("离线文件已导出。外部声明和同表差值不能单独确认字段含义。");
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"未导出供电核对文件 · {ex.Message}");
            return 1;
        }
    }

    internal static string CoreJson(CoreWorkspace workspace) => JsonSerializer.Serialize(workspace.Analysis(), Format);

    private static CoreSlotReport TrialSlots(CoreTrialFile file) =>
        CoreSlots.Analyze(file.Trial) with { Sha256 = file.Sha256 };

    private static object CoreReport(CoreTrialFile file) => new
    {
        SourceSha256 = file.Sha256, Mapping = CoreMapping.Analyze(file.Trial)
    };

    private static object Baseline(CoreTrialFile file) => new
    {
        SourceSha256 = file.Sha256, Baseline = SingleCoreBaseline.Analyze(file.Trial)
    };

    private static int Survey(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            Console.WriteLine("开始约两分钟的空闲采样，文件含进程名。");
            JsonSerializer.Serialize(file, IdleReader.Capture());
            file.Flush(true);
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("未完成空闲采样 · " + ex.Message);
            return 1;
        }
    }

    private static int Probe(string path, bool split, bool includeEmi)
    {
        try
        {
            // Reserve a fresh destination before opening a module or requesting a PM copy.
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            object report;
            bool complete;
            try { (report, complete) = PowerProbeReader.Capture(split, includeEmi); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                complete = false;
                report = new { ReportType = "TayaGioc.PowerProbe", SchemaVersion = split ? 2 : 1, Complete = false,
                    StopReason = ex.Message };
            }
            JsonSerializer.Serialize(output, report, Format);
            output.Flush(true);
            if (!complete)
            {
                Console.Error.WriteLine("对照实验未完整取得 16 组配对，已保存结果和缺测原因。");
                return 1;
            }
            Console.WriteLine("已记录 16 组 PM 表与 L3 CCX 区间能量，不能据此确认 PPT。");
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine("未能保存实机对照报告 · " + ex.Message);
            return 1;
        }
    }

    private static object Dump(SmuDump dump) => new
    {
        ReportType = "TayaGioc.SmuDump", SchemaVersion = 1,
        TableVersion = SmuLayout.TableVersion,
        Comparison = PowerComparison.Analyze([dump.Idle, dump.Load]),
        Relations = PowerRelations.Analyze([dump.Idle, dump.Load]),
        Dump = dump
    };
}
