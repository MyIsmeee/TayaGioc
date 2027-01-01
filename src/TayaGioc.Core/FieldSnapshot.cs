using System.Globalization;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

public enum FieldKind { MissingKey, MissingValue, Dword, Qword, String, Binary, Flag, Scheme, Unavailable }
public enum FieldIssue { AccessDenied, UnsupportedType, InvalidData, TooLarge, NotFound, QueryFailed, NotCollected }
public enum FieldDifference { Same, Changed, Unknown, OtherContext }

public sealed record FieldReading(string Id, FieldKind Kind, string? Data = null, FieldIssue? Issue = null)
{
    public static FieldReading Registry(string id, int openError, int valueError, uint type, ReadOnlySpan<byte> bytes)
    {
        FieldReading Missing(FieldIssue issue) => new(id, FieldKind.Unavailable, Issue: issue);
        int error = openError != 0 ? openError : valueError;
        if (error == 2) return new(id, openError == 2 ? FieldKind.MissingKey : FieldKind.MissingValue);
        if (error == 5) return Missing(FieldIssue.AccessDenied);
        if (error == 234 || bytes.Length > FieldSnapshot.MaxFieldBytes) return Missing(FieldIssue.TooLarge);
        if (error != 0) return Missing(FieldIssue.QueryFailed);
        switch (type)
        {
            case 4 when bytes.Length == 4:
                return new(id, FieldKind.Dword, BinaryPrimitives.ReadUInt32LittleEndian(bytes).ToString(CultureInfo.InvariantCulture));
            case 11 when bytes.Length == 8:
                return new(id, FieldKind.Qword, BinaryPrimitives.ReadUInt64LittleEndian(bytes).ToString(CultureInfo.InvariantCulture));
            case 3: return new(id, FieldKind.Binary, Convert.ToHexString(bytes));
            case 1 when bytes.Length >= 2 && bytes.Length % 2 == 0 && bytes[^2] == 0 && bytes[^1] == 0:
                var text = Encoding.Unicode.GetString(bytes[..^2]);
                if (text.Contains('\0') || text.Contains('\uFFFD')) return Missing(FieldIssue.InvalidData);
                return new(id, FieldKind.String, text);
            case 1 or 4 or 11: return Missing(FieldIssue.InvalidData);
            default: return Missing(FieldIssue.UnsupportedType);
        }
    }

    internal bool Valid(FieldLocator field)
    {
        // Only a comparison may synthesize a field absent from an older manifest.
        if (Kind == FieldKind.Unavailable)
            return Data == null && Issue is { } issue && issue != FieldIssue.NotCollected && Enum.IsDefined(issue);
        if (Issue != null) return false;
        if (field.Source == FieldSource.ActiveScheme)
            return Kind == FieldKind.Scheme && Guid.TryParseExact(Data, "D", out Guid id) &&
                id != Guid.Empty && Data == id.ToString("D");
        if (field.Source is FieldSource.SessionFlag or FieldSource.TaskEnabled)
            return Kind == FieldKind.Flag && Data is "0" or "1";
        if (Kind is FieldKind.MissingKey or FieldKind.MissingValue) return Data == null;
        if (Data == null || Data.Length > FieldSnapshot.MaxFieldBytes * 2) return false;
        return Kind switch
        {
            FieldKind.Dword => uint.TryParse(Data, NumberStyles.None, CultureInfo.InvariantCulture, out uint n) &&
                n.ToString(CultureInfo.InvariantCulture) == Data,
            FieldKind.Qword => ulong.TryParse(Data, NumberStyles.None, CultureInfo.InvariantCulture, out ulong n) &&
                n.ToString(CultureInfo.InvariantCulture) == Data,
            FieldKind.String => Data.Length < FieldSnapshot.MaxFieldBytes / 2 && !Data.Contains('\0') &&
                !Data.EnumerateRunes().Any(r => r == System.Text.Rune.ReplacementChar),
            FieldKind.Binary => Data.Length % 2 == 0 && Data.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F'),
            _ => false
        };
    }
}

public sealed record FieldChange(string Id, string RuleScope, string Field, FieldDifference Difference, bool Policy, bool Merged,
    FieldReading Original, FieldReading Current)
{
    [JsonIgnore]
    public bool RequiresReview => Difference != FieldDifference.Same || Merged ||
        (Policy && Current.Kind is not (FieldKind.MissingKey or FieldKind.MissingValue));
}

public sealed record FieldSnapshot(string Kind, int Version, DateTimeOffset Captured, int Build, int Session,
    FieldReading[] Fields)
{
    public const string Format = "tayagioc.windows-fields";
    public const int MaxBytes = 512 * 1024;
    public const int MaxFieldBytes = 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 6,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new FieldEnum<FieldKind>(), new FieldEnum<FieldIssue>(), new FieldEnum<FieldDifference>() }
    };

    // Only individual enum names are valid. Enum parsing also accepts
    // comma-separated combinations whose bitwise result can look legitimate.
    private sealed class FieldEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.GetString() is { } name &&
            Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name ? value : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Enum.GetName(value) ?? throw new JsonException());
    }

    internal Dictionary<string, FieldReading> Validate()
    {
        var inventory = FieldInventory.ForVersion(Version);
        if (Kind != Format || Captured == default || Build <= 0 || Session < 0 ||
            Fields == null || Fields.Length != inventory.Count)
            throw new InvalidDataException("字段记录的格式、环境或数量不符。");
        Dictionary<string, FieldReading> map = [];
        foreach (var row in Fields)
            if (row?.Id == null || !map.TryAdd(row.Id, row))
                throw new InvalidDataException("字段编号为空或重复。");
        Dictionary<(FieldSource, string, string), FieldReading> seen = [];
        foreach (var field in inventory)
        {
            if (!map.TryGetValue(field.Id, out var row) || !row.Valid(field))
                throw new InvalidDataException($"缺少字段或数据不合法。{field.Id}");
            var key = (field.Source, field.Path, field.Name);
            if (!seen.TryAdd(key, row) && (seen[key] with { Id = row.Id }) != row)
                throw new InvalidDataException("共享字段在同一份记录中存在不同读数。");
        }
        return map;
    }

    public byte[] Encode()
    {
        Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("字段记录超过 512 KiB。");
        return bytes;
    }

    public static FieldSnapshot Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("字段记录超过 512 KiB。");
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[3..];
        try
        {
            var snapshot = JsonSerializer.Deserialize<FieldSnapshot>(bytes, Options)
                ?? throw new InvalidDataException("字段记录为空。");
            snapshot.Validate();
            return snapshot;
        }
        catch (JsonException ex) { throw new InvalidDataException("字段记录格式错误。", ex); }
    }

    public static FieldSnapshot Open(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException("字段记录超过 512 KiB。");
        byte[] buffer = new byte[(int)stream.Length];
        stream.ReadExactly(buffer);
        return Decode(buffer);
    }

    // A comparison has no write authority. Even identical fields and context
    // do not establish machine/account identity or successful application.
    public FieldChange[] Compare(FieldSnapshot other)
    {
        var previous = Validate();
        var current = other.Validate();
        // Each version extends its predecessor. Both inputs were validated
        // against their complete manifests, so only version gaps remain.
        static FieldReading Lookup(Dictionary<string, FieldReading> source, string id) =>
            source.TryGetValue(id, out var value) ? value : new(id, FieldKind.Unavailable, Issue: FieldIssue.NotCollected);
        return FieldInventory.ForVersion(Math.Max(Version, other.Version)).Select(field =>
        {
            var a = Lookup(previous, field.Id);
            var b = Lookup(current, field.Id);
            var result = Build != other.Build || Session != other.Session ? FieldDifference.OtherContext :
                a.Kind == FieldKind.Unavailable || b.Kind == FieldKind.Unavailable ? FieldDifference.Unknown :
                a == b ? FieldDifference.Same : FieldDifference.Changed;
            return new FieldChange(field.Id, WindowsCatalog.Key(field.Rule, field.Scope), field.Label,
                result, field.Policy, field.Merged, a, b);
        }).ToArray();
    }

    public byte[] DifferenceReport(FieldSnapshot other)
    {
        var fields = Compare(other);
        var groups = fields.GroupBy(r => r.RuleScope).Select(group => new
        {
            RuleScope = group.Key,
            Changed = group.Count(row => row.Difference == FieldDifference.Changed),
            Unknown = group.Count(row => row.Difference is FieldDifference.Unknown or FieldDifference.OtherContext),
            RequiresReview = group.Any(row => row.RequiresReview)
        });
        int version = Math.Max(Version, other.Version);
        object Header(FieldSnapshot snapshot) => version == 1
            ? new { snapshot.Captured, snapshot.Build, snapshot.Session }
            : new { snapshot.Version, snapshot.Captured, snapshot.Build, snapshot.Session };
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            Kind = "tayagioc.windows-field-diff", Version = version,
            Original = Header(this), Current = Header(other),
            Groups = groups, Fields = fields
        }, Options);
    }
}
