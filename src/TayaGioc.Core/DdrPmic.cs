using System.Buffers.Binary;
using System.Text;

namespace TayaGioc.Core;

/// <summary>SMBIOS 3.7+ Type 17 (DSP0134 §7.18.15–16), not live PMIC telemetry.</summary>
public sealed record DdrPmic(string Bank, string Locator, string PartNumber, string? Id, string? Revision)
{
    public static IReadOnlyList<DdrPmic> ReadTable(ReadOnlySpan<byte> raw)
    {
        // RawSMBIOSData header from GetSystemFirmwareTable('RSMB', 0).
        if (raw.Length < 8 || raw[1] < 3 || (raw[1] == 3 && raw[2] < 7) ||
            BinaryPrimitives.ReadUInt32LittleEndian(raw[4..]) != raw.Length - 8) return [];
        var table = raw[8..];
        var devices = new List<DdrPmic>();
        while (!table.IsEmpty)
        {
            if (table.Length < 4 || table[1] < 4 || table[1] > table.Length) return [];
            if (table[0] == 127) break;
            int length = table[1];
            int end = table[length..].IndexOf("\0\0"u8);
            if (end < 0) return [];
            if (table[0] == 17 && length >= 0x60 && table[0x12] == 34 &&
                BinaryPrimitives.ReadUInt16LittleEndian(table[0x0C..]) is not (0 or ushort.MaxValue))
            {
                var strings = table.Slice(length, end + 1);
                // Only decode the three matching fields. Ignore the serial and asset tag.
                string bank = ReadString(strings, table[0x11]);
                string locator = ReadString(strings, table[0x10]);
                string part = ReadString(strings, table[0x1A]);
                string? id = Ddr5Spd.JedecId(table[0x5C], table[0x5D]);
                int rev = BinaryPrimitives.ReadUInt16LittleEndian(table[0x5E..]);
                if (locator != "" && part != "")
                    devices.Add(new(bank, locator, part, id, id is null || rev >= 0xFF00 ? null : $"0x{rev:X2}"));
            }
            table = table[(length + end + 2)..];
        }
        return devices;
    }

    private static string ReadString(ReadOnlySpan<byte> area, byte index)
    {
        for (int n = 1; n <= index && !area.IsEmpty; n++)
        {
            int length = area.IndexOf((byte)0);
            if (length < 0) break;
            if (n == index) return length > 255 ? "" : Encoding.UTF8.GetString(area[..length]).Trim();
            area = area[(length + 1)..];
        }
        return "";
    }
}
