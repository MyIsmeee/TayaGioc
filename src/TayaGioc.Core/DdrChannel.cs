namespace TayaGioc.Core;

/// <summary>Active DDR5 timing bank for one UMC on the 9600X. The caller checks the CPU
/// and supplies channel-relative reads. Chip selects are not SMBIOS slot numbers.</summary>
public sealed record DdrChannel(int Controller, int State, int ChipSelectMask, int MclkMHz,
    Dictionary<string, int> Timings)
{
    public static DdrChannel? Read(int controller, Func<uint, uint?> read)
    {
        if (controller is < 0 or > 1) return null;
        var samples = new List<(uint Offset, uint? Value)>(25);
        uint? ReadField(uint offset)
        {
            var value = read(offset);
            if (value == uint.MaxValue) return null;
            // The upper status bits can change without a bank switch.
            return offset == 0xD6C ? value & 7u : value;
        }
        uint? Sample(uint offset)
        {
            var value = ReadField(offset);
            samples.Add((offset, value));
            return value;
        }

        if ((Sample(0xDF0) & (1u << 19)) != 0 || (Sample(0x100) & 7u) != 1) return null;
        int mask = 0;
        for (int cs = 0; cs < 4; cs++)
        {
            if (Sample((uint)cs * 4) is not uint address) return null;
            if ((address & 1) != 0) mask |= 1 << cs;
        }
        if (mask == 0 || Sample(0xD6C) is not uint state || state > 3) return null;

        uint bank = 0x200 + state * 0x100;
        if (Sample(bank) is not uint clock || Sample(bank + 4) is not uint first ||
            Sample(bank + 8) is not uint second) return null;
        int mclk = (int)(clock & 0xFFFF);
        int cl = (int)(first & 0xFF), ras = (int)(first >> 8 & 0xFF);
        int readDelay = (int)(first >> 16 & 0xFF), writeDelay = (int)(first >> 24);
        int rp = (int)(second >> 16 & 0xFF), rc = (int)(second & 0xFF);
        // Reject unsupported encodings instead of truncating high bits into plausible timings.
        // These bounds filter readings and do not define safe tuning values.
        if (mclk is < 1000 or > 6000 || cl is < 16 or > 62 || (cl & 1) != 0 ||
            ras is < 8 or > 127 || readDelay is < 8 or > 63 || writeDelay is < 8 or > 63 ||
            rp is < 8 or > 63 || rc < Math.Max(ras, rp) || rc == 255) return null;
        var timings = new Dictionary<string, int> { ["tCL"] = cl };
        if (readDelay == writeDelay) timings["tRCD"] = readDelay;
        timings["tRP"] = rp;
        timings["tRAS"] = ras;
        timings["tRC"] = rc;

        void Optional(string key, uint? cycles, uint max = uint.MaxValue)
        {
            if (cycles is uint value && value > 0 && value <= max) timings[key] = (int)value;
        }
        var row = Sample(bank + 0x0C);
        Optional("tRRDS", row & 0xFFu, 31);
        Optional("tRRDL", (row >> 8) & 0xFFu, 31);
        Optional("tRTP", row >> 24, 31);
        Optional("tFAW", Sample(bank + 0x10) & 0xFFu, 127);
        var turnaround = Sample(bank + 0x14);
        Optional("tWTRS", (turnaround >> 8) & 0xFFu, 31);
        Optional("tWTRL", (turnaround >> 16) & 0xFFu, 127);
        Optional("tWR", Sample(bank + 0x18) & 0xFFu, 254);

        // Bits 31:30 are separate controls. The same-DIMM fields have different
        // widths for reads and writes, so do not treat each byte as a timing.
        var reads = Sample(bank + 0x20);
        Optional("tRDRDSCL", (reads >> 24) & 0x3Fu);
        Optional("tRDRDSC", (reads >> 16) & 0xFu);
        Optional("tRDRDSD", (reads >> 8) & 0xFu);
        Optional("tRDRDDD", reads & 0xFu);
        var writes = Sample(bank + 0x24);
        Optional("tWRWRSCL", (writes >> 24) & 0x3Fu);
        Optional("tWRWRSC", (writes >> 16) & 0xFu);
        Optional("tWRWRSD", (writes >> 8) & 0x3Fu);
        Optional("tWRWRDD", writes & 0xFu);
        var direction = Sample(bank + 0x28);
        Optional("tRDWR", (direction >> 8) & 0x3Fu);
        Optional("tWRRD", direction & 0xFu);

        // Empty chip selects may carry believable defaults. Only report a channel-wide
        // refresh timing when every enabled chip select supplied the same value.
        var allBank = new List<uint?>(4);
        var sameBank = new List<uint?>(4);
        for (int cs = 0; cs < 4; cs++)
        {
            if ((mask & (1 << cs)) == 0) continue;
            allBank.Add(Sample(bank + 0x60 + (uint)cs * 4));
            sameBank.Add(Sample(bank + 0xC0 + (uint)cs * 4));
        }
        void Refresh(string key, List<uint?> words, int shift, uint fieldMask)
        {
            if (words[0] is not uint firstRank) return;
            uint cycles = (firstRank >> shift) & fieldMask;
            if (cycles is >= 64 and <= 4095 && words.All(v => ((v >> shift) & fieldMask) == cycles))
                timings[key] = (int)cycles;
        }
        Refresh("tRFC", allBank, 0, 0xFFFF);
        Refresh("tRFC2", allBank, 16, 0xFFFF);
        Refresh("tRFCsb", sameBank, 0, 0x7FF);

        // Read back in reverse so both passes over the bank are bracketed by the
        // same P-state and topology. Discard a changing or torn snapshot as a unit.
        for (int i = samples.Count - 1; i >= 0; i--)
            if (ReadField(samples[i].Offset) != samples[i].Value) return null;
        return new(controller, (int)state, mask, mclk, timings);
    }
}
