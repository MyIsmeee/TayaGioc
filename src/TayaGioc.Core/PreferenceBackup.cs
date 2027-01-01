using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

// Evidence for manual review only. No imported document can declare a successful
// write, supply a registry path, or assert ownership of another session.
public sealed record PreferenceBackup(int SchemaVersion, string Kind, PreferenceSnapshot Original, PreferenceEdit[] Targets)
{
    public const string Format = "tayagioc.windows-preview";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CatalogSelection[]? Selections { get; init; }
    public const int MaxBytes = 128 * 1024;
    [JsonIgnore]
    public string? DependencyConflict => CatalogPlan.CheckPower(
        Selections?.FirstOrDefault(s => s.Id == "D153" && s.Scope == "System")?.Target,
        Selections?.FirstOrDefault(s => s.Id == "D154" && s.Scope == "System")?.Target);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 10,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private static bool Plain(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 256 &&
        !text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format || c == '\uFFFD');

    private static bool ValidField(StoredField field, PreferenceRule rule) => field.State switch
    {
        StoredState.Absent or StoredState.Unavailable => field.Data == null,
        StoredState.Empty => field.Data == "" && rule.Group != PreferenceGroup.Explorer,
        StoredState.Dword or StoredState.Text => (field.State == StoredState.Dword) == (rule.Group == PreferenceGroup.Explorer)
            && field.Data is { Length: > 0 and <= 10 } && field.Data.All(char.IsAsciiDigit) &&
            uint.TryParse(field.Data, NumberStyles.None, CultureInfo.InvariantCulture, out _),
        _ => false
    };

    public void Validate()
    {
        var s = Original;
        if (SchemaVersion is not (1 or 2) || (SchemaVersion == 1) != (Selections == null) || Selections is { Length: 0 } ||
            Kind != Format || s == null || s.Build <= 0 || s.Session < 0 ||
            !Enum.IsDefined(s.Context) || s.Captured == default || s.Schemes is not { Length: <= 128 } ||
            s.Schemes.Any(p => p == null || p.Id == Guid.Empty || !Plain(p.Name)) ||
            s.Schemes.DistinctBy(p => p.Id).Count() != s.Schemes.Length ||
            s.Readings == null || s.Readings.Length != WindowsPreferences.Rules.Count || Targets == null ||
            Targets.Length > s.Readings.Length)
            throw new InvalidDataException("备份类型、环境或条目数量不符。");

        var ids = new HashSet<string>();
        if (Selections != null)
        {
            HashSet<(string, string)> keys = [];
            foreach (var target in Selections)
            {
                if (target == null || !keys.Add((target.Id, target.Scope))) throw new InvalidDataException("扩展规则重复或为空。");
                target.Validate(s.Build);
            }
        }
        foreach (var item in s.Readings)
        {
            if (item == null || !ids.Add(item.Id) ||
                WindowsPreferences.Rules.FirstOrDefault(r => r.Id == item.Id) is not { } rule ||
                (item.Current == null ? !Plain(item.Reason) : item.Reason != null || !rule.Accepts(item.Current, s.Schemes)) ||
                item.Stored == null || item.Stored.Length != rule.Fields.Length ||
                item.Stored.Where((f, i) => f == null || f.Name != rule.Fields[i] || !ValidField(f, rule)).Any())
                throw new InvalidDataException("原值、缺测原因或用户配置字段无效。");
        }
        foreach (var edit in Targets)
        {
            if (edit == null || !ids.Remove(edit.Id) || edit.Target == null ||
                !WindowsPreferences.Rule(edit.Id).Accepts(edit.Target, s.Schemes) ||
                s.Get(edit.Id).Current is not { } current || current == edit.Target)
                throw new InvalidDataException("备份中的目标重复、超出范围或缺少有效原值。");
        }
    }

    // Keep older files readable for comparison even when their proposed
    // settings now require resolving a conflict before a new export.
    private byte[] SerializeForExport()
    {
        Validate();
        if (DependencyConflict is { } reason) throw new InvalidDataException(reason);
        if (Selections?.Any(item => !WindowsCatalog.Rules[item.Id].AppliesToBuild(Original.Build)) == true)
            throw new InvalidDataException("包含不适用于当前系统版本的目标。请先移除再保存。");
        return JsonSerializer.SerializeToUtf8Bytes(this, Options);
    }

    public int MeasureBytes() => SerializeForExport().Length;

    public byte[] Encode()
    {
        var bytes = SerializeForExport();
        if (bytes.Length > MaxBytes)
            throw new InvalidDataException($"备份需要 {bytes.Length} 字节，超过 128 KiB。请减少目标数量后重试。");
        return bytes;
    }

    public static PreferenceBackup Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("备份超过 128 KiB。");
        if (bytes.StartsWith(System.Text.Encoding.UTF8.Preamble)) bytes = bytes[3..];
        try
        {
            var result = JsonSerializer.Deserialize<PreferenceBackup>(bytes, Options) ??
                throw new InvalidDataException("备份为空。");
            // Both labels represent LaunchTo = 2. Normalize this one persisted
            // choice before validating the scope, evidence and target as usual.
            if (result is { SchemaVersion: 2, Selections: { } selections })
                for (int i = 0; i < selections.Length; i++)
                    if (selections[i] is { Id: "D036", Before: { } before } item)
                        selections[i] = item with
                        {
                            Target = item.Target == "快速访问" ? "主页" : item.Target,
                            Before = before.Value == "快速访问" ? before with { Value = "主页" } : before
                        };
            result.Validate();
            return result;
        }
        catch (JsonException ex) { throw new InvalidDataException("备份格式无效，请选择 Windows 原值备份。", ex); }
    }

    public static PreferenceBackup Open(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        long size = file.Length;
        if (size > MaxBytes) throw new InvalidDataException("备份超过 128 KiB。");
        var bytes = new byte[(int)size];
        file.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return Decode(bytes);
    }

    public void SaveNew(string path, CancellationToken token)
    {
        var bytes = Encode();
        token.ThrowIfCancellationRequested();
        var full = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(full)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            token.ThrowIfCancellationRequested();
            File.Move(temp, full);
        }
        catch { File.Delete(temp); throw; }
    }

    public RecoveryRow[] Review(PreferenceSnapshot current)
    {
        Validate();
        bool context = Original.Context == current.Context && Original.Build == current.Build &&
            Original.Session == current.Session;
        // Reverse the proposed order for inspection. A proposal is never an applied journal.
        var ids = Targets.Reverse().Select(t => t.Id).Union(WindowsPreferences.Rules.Select(r => r.Id));
        return ids.Select(id =>
        {
            var before = Original.Get(id);
            var target = Targets.SingleOrDefault(t => t.Id == id)?.Target;
            var now = current.Get(id);
            bool missing = before.Current?.Scheme is Guid original && !current.Schemes.Any(p => p.Id == original)
                || target?.Scheme is Guid next && !current.Schemes.Any(p => p.Id == next);
            var status = !context ? RecoveryStatus.OtherContext :
                missing ? RecoveryStatus.MissingScheme :
                before.Current == null || now.Current == null ||
                before.Stored.Concat(now.Stored).Any(f => f.State == StoredState.Unavailable) ? RecoveryStatus.Unknown :
                id.StartsWith("INPUT-", StringComparison.Ordinal) &&
                (Original.MouseKeys != current.MouseKeys || Original.FilterKeys != current.FilterKeys) ? RecoveryStatus.AccessibilityChanged :
                before.SameAs(now) && now.ProfileDiffers() ? RecoveryStatus.SessionMismatch :
                before.SameAs(now) ? RecoveryStatus.Original :
                before.Current == now.Current ? RecoveryStatus.StorageChanged :
                target == now.Current ? RecoveryStatus.TargetOnly : RecoveryStatus.Different;
            return new RecoveryRow(id, before, target, now, status);
        }).ToArray();
    }
}
