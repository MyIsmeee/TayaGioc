using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

internal static class PowerCommands
{
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.CjkUnifiedIdeographs,
            UnicodeRanges.CjkSymbolsandPunctuation, UnicodeRanges.HalfwidthandFullwidthForms, UnicodeRanges.Latin1Supplement)
    };

    public static async Task<int> RunAsync(string[] args)
    {
        string command = args[0].ToLowerInvariant();
        int count = command switch
        {
            "--power-dump" or "--power-reference" => 5,
            "--power-template" => 4,
            _ => 0
        };
        if (args.Length != count || args.Skip(1).Any(s => s.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("用法：--power-dump meta.json pm_table_idle.bin pm_table_load.bin 新报告.json\n" +
                "      --power-template verification.json snapshot.json 新模板.json\n" +
                "      --power-reference verification.json snapshot.json 读回.json 新报告.json");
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

    private static object Dump(SmuDump dump) => new
    {
        ReportType = "TayaGioc.SmuDump", SchemaVersion = 1,
        TableVersion = SmuLayout.TableVersion,
        Comparison = PowerComparison.Analyze([dump.Idle, dump.Load]),
        Dump = dump
    };
}
