using System.Text.Json.Serialization;

namespace TayaGioc.Core;

// Only the first response word has a defined meaning for these getters.
// A zero-filled failure buffer must never become a reported zero offset.
public sealed record SmuReply([property: JsonRequired] int Status, [property: JsonRequired] uint Count,
    [property: JsonRequired] uint? Raw)
{
    public static SmuReply From(int status, uint count, long first) =>
        new(status, count, status == 0 && count == 6 && first is >= int.MinValue and <= uint.MaxValue
            ? unchecked((uint)first) : null);

    [JsonIgnore]
    public string? Error => Status != 0 ? $"SMU 请求失败 0x{Status:X8}" :
        Count != 6 ? $"响应长度异常（{Count} / 6）" : Raw == null ? "返回字超出 32 位" : null;
}

public sealed record SlotMargin(int Slot, SmuReply Reply)
{
    public int? Steps => Reply.Error == null && Reply.Raw is uint raw && unchecked((int)raw) is >= -100 and <= 100
        ? unchecked((int)raw) : null;
    public string? Reason => Steps.HasValue ? null : Reply.Error ?? "偏移超出解码范围";
}

public sealed record SmuConfiguration(SlotMargin[] Margins, SmuReply FusedPpt, SmuReply FusedTdc,
    SmuReply FusedEdc, SmuReply Scalar, SmuReply Boost)
{
    public const uint Firmware = 0x00625700;

    public static bool Supports(string processor, CpuDetails details, uint? firmware, uint? table, SmuLayout? layout) =>
        details.Signature?.Stepping == 0 && firmware == Firmware && table == SmuLayout.TableVersion &&
        layout?.SlotOrder(details, processor).Count == 6;

    public bool Matches(SmuLayout layout) =>
        Margins is { Length: 6 } && Margins.All(m => m?.Reply != null) &&
        Margins.Select(m => m.Slot).Order().SequenceEqual(layout.ActiveSlots) &&
        FusedPpt != null && FusedTdc != null && FusedEdc != null && Scalar != null && Boost != null;

    public static double? FusedLimit(SmuReply reply) =>
        reply.Error == null && reply.Raw is >= 1000 and <= 2_000_000 ? reply.Raw / 1000d : null;

    public float? ScalarValue => Scalar.Error == null && Scalar.Raw is uint bits &&
        BitConverter.UInt32BitsToSingle(bits) is >= 1 and <= 10 ? BitConverter.UInt32BitsToSingle(bits) : null;

    public uint? BoostMHz => Boost.Error == null && Boost.Raw is >= 400 and <= 10000 ? Boost.Raw : null;
}
