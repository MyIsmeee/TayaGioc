using System.Buffers.Binary;
using System.Text;

namespace TayaGioc.Core;

/// <summary>Windows SDK emi.h. Only picowatt-hour channels are accepted.</summary>
public sealed record EmiMeter(int Version, string Oem, string Model, int Revision, string[] Names)
{
    public const int MaxMetadataBytes = 65536;
    public const int MaxChannels = 256;
    public const int BytesPerChannel = 16;
    private static readonly UnicodeEncoding Utf16 = new(false, false, true);

    public static EmiMeter Parse(int version, ReadOnlySpan<byte> metadata)
    {
        if (version is not (1 or 2)) throw new InvalidDataException($"不支持 EMI 版本 {version}");
        if (metadata.Length < (version == 1 ? 72 : 68) || metadata.Length > MaxMetadataBytes)
            throw new InvalidDataException("EMI 元数据长度异常");

        int offset = version == 1 ? 4 : 0;
        string oem = Text(metadata.Slice(offset, 32)), model = Text(metadata.Slice(offset + 32, 32));
        int revision = BinaryPrimitives.ReadUInt16LittleEndian(metadata[(offset + 64)..]);
        int count = version == 1 ? 1 : BinaryPrimitives.ReadUInt16LittleEndian(metadata[66..]);
        if (count is < 1 or > MaxChannels) throw new InvalidDataException("EMI 通道数量超出读取范围");

        var names = new string[count];
        // EMI_CHANNEL_V2_NEXT_CHANNEL advances by 6 + ChannelNameSize, without alignment.
        int cursor = 68;
        for (int i = 0; i < count; i++)
        {
            if (version == 2 && metadata.Length - cursor < 6)
                throw new InvalidDataException("EMI 通道描述不完整");
            int unit = BinaryPrimitives.ReadInt32LittleEndian(metadata[(version == 1 ? 0 : cursor)..]);
            if (unit != 0) throw new InvalidDataException($"EMI 通道 {i} 的单位 {unit} 并非 pWh");
            int length = BinaryPrimitives.ReadUInt16LittleEndian(metadata[(version == 1 ? 70 : cursor + 4)..]);
            int start = version == 1 ? 72 : cursor + 6;
            if (length < 4 || length % 2 != 0 || length > metadata.Length - start)
                throw new InvalidDataException("EMI 通道名称长度异常");
            names[i] = Text(metadata.Slice(start, length));
            if (string.IsNullOrWhiteSpace(names[i])) throw new InvalidDataException("EMI 通道名称为空");
            cursor = start + length;
        }
        return new(version, oem, model, revision, names);
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        try
        {
            string value = Utf16.GetString(bytes);
            int end = value.IndexOf('\0');
            if (end < 0 || value.AsSpan(end).ContainsAnyExcept('\0') || value.Any(c => c != '\0' && char.IsControl(c)))
                throw new InvalidDataException("EMI 名称格式异常");
            return value[..end];
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("EMI 名称编码无效", ex);
        }
    }

    public EmiReading[] Decode(int device, long startQpc, long endQpc, ReadOnlySpan<byte> data, string? reason = null)
    {
        if (reason == null && data.Length != Names.Length * BytesPerChannel)
            throw new InvalidDataException("EMI 测量长度与通道数量不符");
        var rows = new EmiReading[Names.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            int offset = i * BytesPerChannel;
            rows[i] = new(device, i, Version, Oem, Model, Revision, Names[i], startQpc, endQpc,
                reason == null ? BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]) : null,
                reason == null ? BinaryPrimitives.ReadUInt64LittleEndian(data[(offset + 8)..]) : null, reason);
        }
        return rows;
    }
}
