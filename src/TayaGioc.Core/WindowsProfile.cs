using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

// A profile carries intentions only. The editor always supplies its own readings,
// evidence and local scheme list, even when opening a file from another build.
public sealed partial class WindowsProfile
{
    private const string Format = "tayagioc.windows-profile";
    public const int MaxBytes = 128 * 1024;
    public const int NameLimit = 64;
    private sealed record Document(int SchemaVersion, string Kind, string Name, int Build, Goal[] Targets);
    private sealed record Goal(string Id, string Scope, PreferenceValue? Value = null, string? Choice = null)
    {
        public void Stage(PreferenceDraft draft)
        {
            if (Value != null) draft.Set(Id, Value);
            else draft.Catalog.Select(Id, Scope, Choice);
        }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 8,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly Dictionary<(string Id, string Scope), Goal> _goals = [];
    public string Name { get; }
    public int Build { get; }
    public int Count => _goals.Count;

    public static void ValidateName(string name)
    {
        if (name is not { Length: > 0 and <= NameLimit } || name != name.Trim() ||
            name.EnumerateRunes().Any(r => r == Rune.ReplacementChar || Rune.GetUnicodeCategory(r) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new InvalidDataException($"方案名称须为 1 至 {NameLimit} 个字符，首尾不能有空格，不能包含控制字符。");
    }

    private WindowsProfile(Document document)
    {
        if (document.SchemaVersion != 1 || document.Kind != Format ||
            document.Build is < 10240 or int.MaxValue || document.Targets == null)
            throw new InvalidDataException("请选择有效的 Windows 优化方案。原值备份请用「打开备份」。");
        ValidateName(document.Name);
        Name = document.Name;
        Build = document.Build;
        foreach (var goal in document.Targets)
        {
            if (goal == null || string.IsNullOrEmpty(goal.Id) || string.IsNullOrEmpty(goal.Scope) ||
                !_goals.TryAdd((goal.Id, goal.Scope), goal))
                throw new InvalidDataException("方案条目为空或同一设置的目标范围重复。");
            if (goal.Value is { } value)
            {
                // The GUID is portable. Existence is checked separately against
                // the receiving snapshot, never inferred from a friendly name.
                if (goal.Choice != null || WindowsPreferences.Rules.FirstOrDefault(r => r.Id == goal.Id) is not { } rule ||
                    goal.Scope != ScopeOf(rule) || !rule.Accepts(value, value.Scheme is Guid id ? [new(id, "")] : []))
                    throw new InvalidDataException("会话偏好或电源计划目标无效。");
            }
            else if (goal.Choice == null || !WindowsCatalog.Rules.TryGetValue(goal.Id, out var rule) ||
                !rule.AppliesToBuild(Build) || !rule.Options(goal.Scope, Build).Contains(goal.Choice))
                throw new InvalidDataException("方案包含不适用于记录版本的设置、范围或选项。");
        }
        if (CatalogPlan.CheckPower(_goals.GetValueOrDefault(("D153", "System"))?.Choice,
            _goals.GetValueOrDefault(("D154", "System"))?.Choice) is { } conflict)
            throw new InvalidDataException(conflict);
    }

    private static string ScopeOf(PreferenceRule rule) => rule.Group == PreferenceGroup.Power ? "System" : "Current";

    private static IEnumerable<Goal> Goals(PreferenceDraft draft)
    {
        foreach (var rule in WindowsPreferences.Rules)
            if (draft.Target(rule.Id) is { } value) yield return new(rule.Id, ScopeOf(rule), value);
        foreach (var item in draft.Catalog.Items) yield return new(item.Id, item.Scope, Choice: item.Target);
    }

    public static WindowsProfile Capture(string name, PreferenceDraft draft)
    {
        if (draft.HasConflict) throw new InvalidDataException(draft.DependencyConflict ?? "请先核对变化的原值或电源计划。");
        return new(new Document(1, Format, name, draft.Snapshot.Build, Goals(draft).ToArray()));
    }

    public bool Matches(PreferenceDraft draft) => Count == draft.Count && _goals.Values.All(g =>
        g.Value != null ? draft.Target(g.Id) == g.Value : draft.Catalog.Target(g.Id, g.Scope) == g.Choice);

    public byte[] Encode()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, Format, Name, Build, [.. _goals.Values]), Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("方案超过 128 KiB。");
        return bytes;
    }

    public static WindowsProfile Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("方案超过 128 KiB。");
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[3..];
        try
        {
            return new(JsonSerializer.Deserialize<Document>(bytes, Options) ?? throw new InvalidDataException("方案为空。"));
        }
        catch (JsonException ex) { throw new InvalidDataException("方案格式无效，请选择 Windows 优化方案。", ex); }
    }

    public static WindowsProfile Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        long length = file.Length;
        if (length > MaxBytes) throw new InvalidDataException("方案超过 128 KiB。");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return Decode(bytes);
    }

    public void Write(string path, bool overwrite, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var full = Path.GetFullPath(path);
        if (!full.EndsWith(".winprofile.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请将方案保存为 .winprofile.json 文件。");
        var bytes = Encode();
        var temp = Path.Combine(Path.GetDirectoryName(full)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            token.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite);
        }
        catch { File.Delete(temp); throw; }
    }
}
