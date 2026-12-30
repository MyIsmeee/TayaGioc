using System.Text.Json;

namespace TayaGioc.Core;

/// <summary>Additional words captured from the same prefix. No unit or physical role is presumed.</summary>
public sealed record PowerExtra(int Index, uint D220, uint D278)
{
    internal static IReadOnlyList<PowerExtra> Read(JsonElement root, int version)
    {
        if (!root.TryGetProperty("ExtraWords", out var rows) || rows.ValueKind == JsonValueKind.Null) return [];
        if (version != 2 || rows.GetArrayLength() != PowerProbeSeries.Limit)
            throw new InvalidDataException("额外候选原码需要对应的 16 帧 v2 报告。");
        List<PowerExtra> result = [];
        foreach (var r in rows.EnumerateArray())
        {
            if (r.EnumerateObject().Count() != 3 || r.GetProperty("Index").GetInt32() != result.Count)
                throw new InvalidDataException("额外候选字段或帧顺序不符。");
            result.Add(new(result.Count, r.GetProperty("D220").GetUInt32(), r.GetProperty("D278").GetUInt32()));
        }
        return result.AsReadOnly();
    }

    public SmuPowerEvidence.Word Decode(int index)
    {
        uint bits = index switch { 220 => D220, 278 => D278, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
        float value = BitConverter.UInt32BitsToSingle(bits);
        string? reason = !float.IsFinite(value) ? "非有限值" : float.IsSubnormal(value) ? "非正规浮点数" :
            value is < 0 or > 2000 ? "超出数值核查范围" : null;
        return new(index, bits, reason == null ? value : null, reason);
    }
}
