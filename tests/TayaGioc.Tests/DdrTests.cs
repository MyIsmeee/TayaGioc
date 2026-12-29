using System.Buffers.Binary;
using TayaGioc.Core;

static class DdrTests
{
    public static void Run(Action<bool, string> check)
    {
        // Synthetic image with fixed, independently calculated CRCs. No module dump.
        var data = new byte[1024];
        void Words(int offset, params ushort[] values)
        {
            foreach (ushort value in values)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
                offset += 2;
            }
        }
        void Reject(byte[] invalid, string message)
        {
            try { Ddr5Spd.Parse(invalid); }
            catch (InvalidDataException) { check(true, message); return; }
            check(false, message);
        }

        data[0] = 0x30; data[1] = 0x11; data[2] = 0x12; data[3] = 2;
        Words(20, 416, 1010);
        data[24] = 1; data[25] = 4;
        Words(30, 16640, 16000, 16000, 32000, 48000, 30000, 295, 160, 130);
        data[192] = 0x11; data[198] = 0x80; data[199] = 0x2C; data[200] = 0x82;
        Words(510, 0x369A);
        data[552] = 0x80; data[553] = 0xCE;
        data[640] = 0x0C; data[641] = 0x4A; data[642] = 0x30; data[643] = 5;
        Words(702, 0x4F4E);
        Words(709, 350);
        Words(717, 12500, 13200, 13500);
        Words(766, 0x47C9);
        "EXPO"u8.CopyTo(data.AsSpan(832));
        data[836] = 0x10; data[837] = 1;
        Words(846, 333, 12500, 13200, 13500, 27000, 40500);
        Words(958, 0x9AD4);
        var spd = Ddr5Spd.Parse(data);
        check(spd.Profiles is [{ Name: "JEDEC", ClockPeriodPs: 416, AaNs: 16.64m, Rfc1Ns: 295, RfcSbNs: 130 },
            { Name: "EXPO 1", ClockPeriodPs: 333, RcNs: 40.5m }, { Name: "XMP 1", ClockPeriodPs: 350,
                RpNs: 13.5m, WrNs: null }] && spd.Note == "", "SPD timing units, overlap and missing minima");
        check(spd.Revision == "1.1" && spd.Cas is [20, 40] && spd.PmicId == "80-2C" && spd.DramId == "80-CE",
            "SPD CAS bitmap and JEP106 ID byte order");
        var prefix = Ddr5Spd.Parse(data.AsSpan(0, 512));
        check(prefix.Profiles.Count == 1 && prefix.DramId is null && prefix.Note.Length > 0, "Partial SPD");
        var expo = data.AsSpan(832, 128);
        check(DdrExpo.Read(expo, 0, 3000, 38)?.Profile.AaNs == 12.5m, "RMP agrees with EXPO");
        check(DdrExpo.Read(expo, 0, 3000, 37) is null, "Do not round 37.5 cycles down below tAA");
        check(DdrExpo.Read(expo, 1, 3000, 38) is null && DdrExpo.Read(expo, 0, 2600, 38) is null &&
            DdrExpo.Read(expo, 0, 3000, 44) is null, "Reject disabled or contradictory EXPO metadata");
        // At 3000 MHz, 38 cycles span 12666.66… ps, not 38 × 333 ps.
        Words(848, 12666);
        Words(958, 0xC1DF);
        check(DdrExpo.Read(expo, 0, 3000, 38) is not null, "Use MHz rather than rounded tCK for CAS");
        Words(848, 12667);
        Words(958, 0xA248);
        check(Ddr5Spd.ReadExpo(expo, 0)?.AaNs == 12.667m && DdrExpo.Read(expo, 0, 3000, 38) is null,
            "Do not apply the clock period tolerance to tAA");
        Words(846, 400, 16000);
        Words(958, 0xAD26);
        check(DdrExpo.Read(expo, 0, 2500, 40) is not null && DdrExpo.Read(expo, 0, 2500, 41) is null,
            "Exact CAS boundary must not add an extra cycle");
        Reject(data[..511], "Truncated SPD");
        Reject(data[..1023], "Incomplete extended SPD");
        data[553] ^= 1;
        check(Ddr5Spd.Parse(data).DramId is null, "Invalid manufacturer ID parity");
        data[709] ^= 1;
        check(Ddr5Spd.Parse(data).Profiles.Count == 2, "XMP CRC failure leaves JEDEC and EXPO");
        data[850] ^= 1;
        check(DdrExpo.Read(expo, 0, 2500, 40) is null, "Corrupt RMP block");
        var damaged = Ddr5Spd.Parse(data);
        check(damaged.Profiles.Count == 1 && damaged.Note.Contains("EXPO") && damaged.Note.Contains("XMP"),
            "Invalid extensions do not invalidate base data");
        data[40] ^= 1;
        Reject(data, "Corrupt base SPD");
        data[2] = 0x0C;
        Reject(data, "Wrong device type");

        const int mem = 0x20001, cl = 0x20002;
        check(DdrFirmware.Discrete(mem, mem, 2600, 2, [2400, 2600]) == 2600,
            "Firmware current clock must occur in its declared range");
        check(DdrFirmware.Discrete(mem, mem, 2600, 1, [2400, 2600]) is null &&
            DdrFirmware.Discrete(mem, mem + 1, 2600, 1, [2600]) is null &&
            DdrFirmware.Discrete(mem, mem, 0, 1, [0]) is null &&
            DdrFirmware.Discrete(mem, mem, 2400, 2, [2400]) is null, "Reject invalid discrete replies");
        check(DdrFirmware.Linear(cl, cl, 36, 22, 62, 2, false) == 36 &&
            DdrFirmware.Linear(cl, cl, 37, 22, 62, 2, false) is null &&
            DdrFirmware.Linear(cl, cl, 36, 22, 62, 0, false) is null &&
            DdrFirmware.Linear(cl, cl, 68, 22, 62, 2, false) is null &&
            DdrFirmware.Linear(cl, cl + 1, 36, 22, 62, 2, false) is null, "Firmware step, ID and bounds");
        check(DdrFirmware.Linear(1, 1, 0, 0, 7, 1, true) == 0 &&
            DdrFirmware.Linear(cl, cl, 0, 0, 62, 2, false) is null, "Raw zero code is not a zero timing");
        check(DdrFirmware.Missing("unavailable").DataRateMTs is null, "Missing MCLK never derived from SMBIOS");

        byte[] strings = "D1\0Channel A\0Test part \0\0"u8.ToArray();
        var raw = new byte[8 + 100 + strings.Length];
        raw[1] = 3; raw[2] = 7;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(4), raw.Length - 8);
        var module = raw.AsSpan(8);
        module[0] = 17; module[1] = 100; module[12] = 1;
        module[16] = 1; module[17] = 2; module[18] = 34; module[26] = 3;
        module[92] = 0x80; module[93] = 0x2C; module[94] = 0x17;
        strings.CopyTo(module[100..]);
        check(DdrPmic.ReadTable(raw) is [{ Bank: "Channel A", Locator: "D1", PartNumber: "Test part",
            Id: "80-2C", Revision: "0x17" }], "SMBIOS Type 17 PMIC reporting and string-set indexes");
        module[94] = 0; module[95] = 0xFF;
        check(DdrPmic.ReadTable(raw) is [{ Revision: null }], "Unknown PMIC revision");
        module[12] = 0;
        check(DdrPmic.ReadTable(raw).Count == 0, "Ignore empty DIMM slot");
        module[12] = 1;
        raw[^1] = 1;
        check(DdrPmic.ReadTable(raw).Count == 0, "Reject unterminated SMBIOS string set");
    }
}
