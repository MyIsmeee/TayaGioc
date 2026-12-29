using System.Buffers.Binary;
using System.Numerics;

namespace TayaGioc.Core;

/// <summary>SPD timing minima, not controller cycle counts or live clock readings.</summary>
public sealed record Ddr5Profile(string Name, int ClockPeriodPs, decimal? AaNs, decimal? RcdNs,
    decimal? RpNs, decimal? RasNs, decimal? RcNs, decimal? WrNs, int? Rfc1Ns, int? Rfc2Ns, int? RfcSbNs);

/// <summary>
/// JESD400-5 DDR5 SPD base block. Keep only decoded fields, never the raw buffer,
/// module serial number or manufacturing date. A 512-byte prefix has no profile area.
/// </summary>
public sealed record Ddr5Spd(string Revision, string? PmicId, string? DramId, IReadOnlyList<int> Cas,
    IReadOnlyList<Ddr5Profile> Profiles, string Note)
{
    public static Ddr5Spd Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length is not (512 or 1024))
            throw new InvalidDataException("需要 512 或 1024 字节的 DDR5 SPD 原始数据。");
        if (data[2] != 0x12 || data[1] >> 4 != 1 || (data[0] & 0x70) != 0x30)
            throw new InvalidDataException("未识别为支持的 DDR5 SPD 1.x 数据。");
        if (!ValidCrc(data[..512]))
            throw new InvalidDataException("DDR5 SPD 基础区 CRC 校验失败。");

        var cas = new List<int>();
        for (int bit = 0; bit < 40; bit++)
            if ((data[24 + bit / 8] & (1 << (bit % 8))) != 0) cas.Add(20 + bit * 2);
        var jedec = ReadProfile("JEDEC", data, 20, 30);
        if (jedec is null || cas.Count == 0 || Value(data, 22) is not int max || max < jedec.ClockPeriodPs)
            throw new InvalidDataException("SPD 时钟范围或 CAS 列表无效。");

        var profiles = new List<Ddr5Profile> { jedec };
        var notes = new List<string>();
        string? pmic = data[192] >> 4 == 1 && (data[200] & 0x80) != 0 ? JedecId(data[198], data[199]) : null;
        string? dram = null;
        if (data.Length == 1024)
        {
            // Bytes 512–639 are not covered by the base CRC. Flag both bytes' parity,
            // and report the raw JEP106 code without guessing the die or manufacturer.
            dram = JedecId(data[552], data[553]);
            ReadExtensions(data, profiles, notes);
        }
        else notes.Add("仅有基础区，未读取厂商扩展或颗粒厂商 ID。");
        return new($"1.{data[1] & 15}", pmic, dram, cas, profiles, string.Join(" ", notes));
    }

    private static void ReadExtensions(ReadOnlySpan<byte> data, List<Ddr5Profile> profiles, List<string> notes)
    {
        // The EXPO block overlaps the third vendor XMP slot. Never interpret it twice.
        var expo = data.Slice(832, 128);
        bool hasExpo = expo.StartsWith("EXPO"u8);
        if (hasExpo)
        {
            if (!ValidCrc(expo)) notes.Add("EXPO 区 CRC 校验失败。");
            else if (expo[4] >> 4 != 1) notes.Add("不支持该 EXPO 版本。");
            else
                for (int i = 0; i < 2; i++)
                {
                    if ((expo[5] & (1 << i)) == 0) continue;
                    string name = $"EXPO {i + 1}";
                    if (ReadExpo(expo, i) is { } spec) profiles.Add(spec);
                    else if (expo.Slice(10 + 40 * i, 6).ContainsAnyExcept((byte)0)) notes.Add($"{name} 时钟无效。");
                }
        }

        var xmp = data.Slice(640, 64);
        if (xmp[0] == 0x0C && xmp[1] == 0x4A)
        {
            if (!ValidCrc(xmp)) notes.Add("XMP 头部 CRC 校验失败。");
            else if (xmp[2] >> 4 != 3) notes.Add("不支持该 XMP 版本。");
            else
                for (int i = 0; i < (hasExpo ? 2 : 3); i++)
                {
                    if ((xmp[3] & (1 << i)) == 0) continue;
                    string name = $"XMP {i + 1}";
                    var entry = data.Slice(704 + 64 * i, 64);
                    if (!ValidCrc(entry)) notes.Add($"{name} CRC 校验失败。");
                    else if (ReadProfile(name, entry, 5, 13) is { } spec) profiles.Add(spec);
                    else notes.Add($"{name} 时钟无效。");
                }
        }
        if (profiles.Count == 1 && notes.Count == 0) notes.Add("未识别到有效的 EXPO 或厂商 XMP 档案。");
    }

    // AMD_ACPI GetRmpData returns the same 128-byte block without the rest of the SPD.
    public static Ddr5Profile? ReadExpo(ReadOnlySpan<byte> block, int index)
    {
        if (block.Length != 128 || index is < 0 or > 1 || !block.StartsWith("EXPO"u8) ||
            block[4] >> 4 != 1 || (block[5] & (1 << index)) == 0 || !ValidCrc(block)) return null;
        return ReadProfile($"EXPO {index + 1}", block.Slice(10 + 40 * index, 40), 4, 6);
    }

    private static Ddr5Profile? ReadProfile(string name, ReadOnlySpan<byte> block, int period, int timings)
    {
        if (Value(block, period) is not int clock) return null;
        var t = block[timings..];
        // Timing minima from tAA through tWR are in ps, refresh minima are in ns.
        return new(name, clock, Value(t, 0) / 1000m, Value(t, 2) / 1000m, Value(t, 4) / 1000m,
            Value(t, 6) / 1000m, Value(t, 8) / 1000m, Value(t, 10) / 1000m,
            Value(t, 12), Value(t, 14), Value(t, 16));
    }

    private static int? Value(ReadOnlySpan<byte> block, int offset)
    {
        int value = BinaryPrimitives.ReadUInt16LittleEndian(block[offset..]);
        return value is 0 or ushort.MaxValue ? null : value;
    }

    internal static string? JedecId(byte bank, byte code) =>
        (code & 0x7F) is not (0 or 127) && BitOperations.PopCount((uint)bank) % 2 == 1 &&
        BitOperations.PopCount((uint)code) % 2 == 1 ? $"{bank:X2}-{code:X2}" : null;

    // CRC-16/XMODEM (poly 0x1021, init 0), stored little-endian after each covered block.
    private static bool ValidCrc(ReadOnlySpan<byte> block)
    {
        ushort crc = 0;
        foreach (byte b in block[..^2])
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = unchecked((ushort)((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021)));
        }
        return crc == BinaryPrimitives.ReadUInt16LittleEndian(block[^2..]);
    }
}
