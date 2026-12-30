using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

// Only candidate parameters are persisted. No sensor data, paths or commands.
public sealed record CurvePoint(int Group, int WindowsCore, int[] LogicalProcessors, int? CoSteps)
{
    internal bool Matches(CurveKey key) => Group == key.Group && WindowsCore == key.WindowsCore &&
        LogicalProcessors != null && LogicalProcessors.Order().SequenceEqual(ThreadsOf(key));

    internal static int[] ThreadsOf(CurveKey key) =>
        Enumerable.Range(0, 64).Where(i => (key.Threads & (1UL << i)) != 0).ToArray();
}

public sealed record CurvePlan(int SchemaVersion, string Kind, string Name, string Processor, string Socket,
    CurvePoint[] Targets)
{
    private const int MaxBytes = 64 * 1024;
    private const string Format = "tayagioc.curve-optimizer";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 8,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static bool ValidName(string? name) => name is { Length: > 0 and <= 48 } &&
        name == name.Trim() && !name.Any(c => char.IsControl(c) || c is '\uFFFD' or '\u2028' or '\u2029' ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    public static CurvePlan Capture(CurveDraft draft, string name)
    {
        if (!ValidName(name)) throw new InvalidDataException("方案名称须为 1 至 48 个字符，首尾不能有空格。");
        if (draft.Invalid > 0) throw new InvalidDataException("请先修正无效的候选值。");
        return new(1, Format, name, draft.Processor, draft.Socket, draft.Targets.Select(t =>
            new CurvePoint(t.Key.Group, t.Key.WindowsCore, CurvePoint.ThreadsOf(t.Key), t.Steps)).ToArray());
    }

    // Validate the whole file before touching a single field in the editor.
    public Dictionary<CurveKey, int?> Align(CurveDraft draft)
    {
        if (SchemaVersion != 1 || Kind != Format || !ValidName(Name))
            throw new InvalidDataException("方案版本、类型或名称无效。");
        if (Processor != draft.Processor || Socket != draft.Socket)
            throw new InvalidDataException("方案的处理器型号或插槽与当前来源不符。");
        if (Targets == null || Targets.Length != draft.Targets.Count ||
            Targets.Any(t => t == null || t.CoSteps is < -50 or > 0))
            throw new InvalidDataException("方案的核心数量或候选值无效。");
        Dictionary<CurveKey, int?> result = [];
        foreach (var target in draft.Targets)
        {
            var point = Targets.FirstOrDefault(t => t.Matches(target.Key)) ??
                throw new InvalidDataException("方案与当前核心或线程归属不符。");
            result.Add(target.Key, point.CoSteps);
        }
        return result;
    }

    public byte[] Encode()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("方案超过 64 KiB。");
        return bytes;
    }

    public static CurvePlan Decode(ReadOnlySpan<byte> bytes, CurveDraft draft)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("方案超过 64 KiB。");
        if (bytes.StartsWith(System.Text.Encoding.UTF8.Preamble)) bytes = bytes[3..];
        try
        {
            var plan = JsonSerializer.Deserialize<CurvePlan>(bytes, Options) ??
                throw new InvalidDataException("方案为空。");
            plan.Align(draft);
            return plan;
        }
        catch (JsonException ex) { throw new InvalidDataException("方案文件格式有误。", ex); }
    }

    public static CurvePlan Open(string path, CurveDraft draft, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        long length = file.Length;
        if (length > MaxBytes) throw new InvalidDataException("方案超过 64 KiB。");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return Decode(bytes, draft);
    }

    // Use the destination directory so the final rename stays on one volume.
    public void Save(string path, bool replace, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var bytes = Encode();
        string full = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(full)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite: replace);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
