using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

/// <summary>Only display choices and known metric keys. No snapshots, paths or device identifiers.</summary>
public sealed record DisplayPreferences
{
    public int Version { get; init; } = 1;
    public string Theme { get; init; } = "dark";
    public int AnimationFps { get; init; } = 30;
    public bool Compact { get; init; }
    public bool HideDevices { get; init; }
    public bool DetailsOpen { get; init; }
    public double DetailsWidth { get; init; } = 302;
    public int IntervalSeconds { get; init; } = 1;
    public int WindowSeconds { get; init; } = 60;
    public string[] Favorites { get; init; } = [];

    private const int Limit = 64 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        MaxDepth = 5,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static DisplayPreferences Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > Limit) throw new InvalidDataException("显示首选项过大。");
        var prefs = JsonSerializer.Deserialize<DisplayPreferences>(utf8, Options);
        if (prefs == null || prefs.Version != 1) throw new InvalidDataException("无法识别显示首选项。");
        return prefs.Normalize();
    }

    private DisplayPreferences Normalize() => this with
    {
        Theme = Theme is "light" or "system" ? Theme : "dark",
        AnimationFps = AnimationFps is 0 or 60 ? AnimationFps : 30,
        DetailsWidth = double.IsFinite(DetailsWidth) ? Math.Clamp(DetailsWidth, 250, 430) : 302,
        IntervalSeconds = IntervalSeconds is >= 1 and <= 3 ? IntervalSeconds : 1,
        WindowSeconds = WindowSeconds is >= 10 and <= MetricHistory.MaxWindowSeconds ? WindowSeconds : 60,
        Favorites = Favorites.Where(k => k is { Length: > 0 and <= 64 }
                && k.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            .Distinct(StringComparer.Ordinal).Take(768).Order(StringComparer.Ordinal).ToArray()
    };

    public static DisplayPreferences Read(string path)
    {
        if (!File.Exists(path)) return new();
        using var stream = File.OpenRead(path);
        if (stream.Length > Limit) throw new InvalidDataException("显示首选项过大。");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return Parse(bytes);
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Normalize(), Options);
        if (bytes.Length > Limit) throw new InvalidDataException("显示首选项过大。");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
