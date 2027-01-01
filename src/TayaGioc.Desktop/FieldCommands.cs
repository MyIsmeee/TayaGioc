using System.IO;
using TayaGioc.Core;
using TayaGioc.Windows;

namespace TayaGioc.Desktop;

internal static class FieldCommands
{
    public static async Task<int> RunAsync(string[] args)
    {
        bool capture = args[0] == "--windows-fields";
        if (args.Length != (capture ? 2 : 4) || args.Skip(1).Any(s => s.StartsWith("--", StringComparison.Ordinal)) ||
            !args[^1].EndsWith(capture ? ".winfields.json" : ".windiff.json", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("用法：--windows-fields 新文件.winfields.json 或 --windows-diff 原记录 当前记录 新文件.windiff.json");
            return 2;
        }
        try
        {
            string output = Path.GetFullPath(args[^1]);
            if (File.Exists(output)) throw new IOException("文件已存在，请指定新文件。");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            var (bytes, count) = await Task.Run(() =>
            {
                if (capture)
                {
                    var snapshot = FieldReader.Capture(token);
                    return (snapshot.Encode(), snapshot.Fields.Length);
                }
                var original = FieldSnapshot.Open(args[1]);
                var current = FieldSnapshot.Open(args[2]);
                return (original.DifferenceReport(current), Math.Max(original.Fields.Length, current.Fields.Length));
            }, token).WaitAsync(token);
            await SaveNewAsync(output, bytes, token);
            Console.WriteLine($"已保存 {count} 条字段核对记录。系统设置未更改。");
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine(ex is OperationCanceledException ? "字段核对超时。" : ex.Message);
            return 1;
        }
    }

    internal static async Task SaveNewAsync(string path, byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string output = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(output)!, Path.GetRandomFileName());
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        try
        {
            await using (file) { await file.WriteAsync(bytes, token).ConfigureAwait(false); }
            token.ThrowIfCancellationRequested();
            File.Move(temp, output);
        }
        catch { File.Delete(temp); throw; }
    }
}
