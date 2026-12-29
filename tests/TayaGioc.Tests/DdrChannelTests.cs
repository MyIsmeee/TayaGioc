using TayaGioc.Core;

internal static class DdrChannelTests
{
    public static void Run(Action<bool, string> check)
    {
        // Synthetic channel with two non-adjacent chip selects. No inactive bank is readable.
        static Dictionary<uint, uint> Registers(uint state)
        {
            uint bank = 0x200 + state * 0x100;
            return new()
            {
                [0xDF0] = 0x40000, [0x100] = 9, [0] = 0, [4] = 1, [8] = 0x400, [12] = 0x401,
                [0xD6C] = 0xB0 | state, [bank] = 0x80010AF0, [bank + 4] = 0x24244820,
                [bank + 8] = 0x0022006A, [bank + 0x0C] = 0x10000A06, [bank + 0x10] = 24,
                [bank + 0x14] = 0x0014051E, [bank + 0x18] = 84,
                [bank + 0x20] = 0xC9F3FBFD, [bank + 0x24] = 0x96F4EEFC, [bank + 0x28] = 0xE3FA,
                [bank + 0x64] = 0x01680258, [bank + 0x6C] = 0x01680258,
                [bank + 0xC4] = 0x00400118, [bank + 0xCC] = 0x00380918
            };
        }

        for (uint state = 0; state < 4; state++)
        {
            var words = Registers(state);
            var trace = new List<uint>();
            var channel = DdrChannel.Read(1, offset =>
            {
                trace.Add(offset);
                return words[offset];
            });
            check(trace.Count == 2 * words.Count && trace.Take(words.Count).Distinct().Count() == words.Count &&
                trace.Take(words.Count).SequenceEqual(trace.Skip(words.Count).Reverse()),
                $"Each active P{state} word is read once and checked in reverse");
            check(channel is { Controller: 1, ChipSelectMask: 10, MclkMHz: 2800 } && channel.State == state &&
                channel.Timings.Count == 25 && channel.Timings["tCL"] == 32 && channel.Timings["tRCD"] == 36 &&
                channel.Timings["tRP"] == 34 && channel.Timings["tRAS"] == 72 && channel.Timings["tRC"] == 106 &&
                channel.Timings["tRRDS"] == 6 && channel.Timings["tRRDL"] == 10 && channel.Timings["tRTP"] == 16 &&
                channel.Timings["tFAW"] == 24 && channel.Timings["tWTRS"] == 5 && channel.Timings["tWTRL"] == 20 &&
                channel.Timings["tRFC"] == 600 && channel.Timings["tRFC2"] == 360 &&
                channel.Timings["tRFCsb"] == 280 && channel.Timings["tWR"] == 84,
                $"DDR5 controller-relative timing bank P{state} and enabled chip selects");
            check(channel != null &&
                channel.Timings["tRDRDSCL"] == 9 && channel.Timings["tRDRDSC"] == 3 &&
                channel.Timings["tRDRDSD"] == 11 && channel.Timings["tRDRDDD"] == 13 &&
                channel.Timings["tWRWRSCL"] == 22 && channel.Timings["tWRWRSC"] == 4 &&
                channel.Timings["tWRWRSD"] == 46 && channel.Timings["tWRWRDD"] == 12 &&
                channel.Timings["tRDWR"] == 35 && channel.Timings["tWRRD"] == 10,
                $"P{state} turnaround fields preserve distinct delays without upper control bits");
        }

        var data = Registers(0);
        DdrChannel? Replace(uint key, uint? value) => DdrChannel.Read(0, offset => offset == key ? value : data[offset]);
        check(DdrChannel.Read(-1, _ => throw new InvalidOperationException()) == null &&
            DdrChannel.Read(2, _ => throw new InvalidOperationException()) == null,
            "Unknown controller index must not cause access");
        check(DdrChannel.Read(0, _ => 0) == null && DdrChannel.Read(0, _ => uint.MaxValue) == null &&
            Replace(0xDF0, 1 << 19) == null && Replace(0xDF0, null) == null &&
            Replace(0x100, 5) == null && Replace(0x100, uint.MaxValue) == null &&
            Replace(0xD6C, 4) == null && Replace(0xD6C, null) == null, "DDR5 type, UMC enable and P-state gates");
        check(DdrChannel.Read(0, offset => offset < 16 ? 0 : data[offset]) == null &&
            Replace(8, null) == null && Replace(0, uint.MaxValue) == null, "No active or incomplete chip selects");
        check(Replace(0x200, 0x80010000) == null && Replace(0x200, 6500) == null &&
            Replace(0x204, null) == null && Replace(0x204, 0x24244860) == null &&
            Replace(0x208, 0) == null && Replace(0x208, 0x00220010) == null, "Reject invalid clock and primary timings");

        var split = Replace(0x204, 0x22244820);
        check(split != null && !split.Timings.ContainsKey("tRCD"), "Do not collapse distinct read and write delays");
        var partial = Replace(0x20C, uint.MaxValue);
        check(partial != null && partial.Timings.Count == 22 && !partial.Timings.ContainsKey("tRTP") &&
            partial.Timings["tFAW"] == 24, "Invalid secondary word leaves other timings intact");
        var primary = Replace(0x228, 0x120A);
        var secondary = DdrChannel.Read(1, offset => data[offset]);
        check(primary is { Controller: 0 } && secondary is { Controller: 1 } &&
            primary.Timings["tRDWR"] == 18 && secondary.Timings["tRDWR"] == 35 &&
            primary.Timings["tWRRD"] == secondary.Timings["tWRRD"],
            "A controller-specific turnaround difference survives reading the other controller");
        check(Replace(0x218, 0)?.Timings.ContainsKey("tWR") == false &&
            Replace(0x218, 0xFF)?.Timings.ContainsKey("tWR") == false &&
            Replace(0x220, null)?.Timings.Count == 21 && Replace(0x224, uint.MaxValue)?.Timings.Count == 21,
            "Invalid write recovery or missing turnaround words only drop their own timings");
        var oneDirection = Replace(0x228, 0x400A);
        check(oneDirection != null && !oneDirection.Timings.ContainsKey("tRDWR") &&
            oneDirection.Timings["tWRRD"] == 10, "Zero turnaround delay is absent even with adjacent bits set");
        var mixed = Replace(0x26C, 0x01680280);
        check(mixed != null && !mixed.Timings.ContainsKey("tRFC") && mixed.Timings["tRFC2"] == 360,
            "Per-chip-select refresh agreement is checked independently for each field");
        var missing = Replace(0x264, null);
        check(missing != null && !missing.Timings.ContainsKey("tRFC") && !missing.Timings.ContainsKey("tRFC2") &&
            missing.Timings["tRFCsb"] == 280,
            "A missing active chip select cannot be filled from another rank");
        foreach (uint? word in new uint?[] { null, uint.MaxValue, 0, 0x00380119 })
        {
            var sameBank = Replace(0x2CC, word);
            check(sameBank != null && !sameBank.Timings.ContainsKey("tRFCsb") &&
                sameBank.Timings["tRFC"] == 600 && sameBank.Timings["tRFC2"] == 360,
                $"Missing or different same-bank delay ({word:X}) leaves all-bank refresh intact");
        }
        var single = DdrChannel.Read(0, offset => offset switch
        {
            4 => 0, 0x264 or 0x2C4 => throw new InvalidOperationException(),
            0x2CC => 0x00280418, _ => data[offset]
        });
        check(single is { ChipSelectMask: 8 } && single.Timings["tRFCsb"] == 1048,
            "Only the enabled chip select supplies all eleven same-bank refresh bits");
        int statusReads = 0;
        check(DdrChannel.Read(0, offset => offset == 0xD6C && ++statusReads == 2 ? data[offset] ^ 0xC0u : data[offset])
            is { State: 0 }, "Unrelated UMC status changes with a stable P-state selector");
        foreach (uint changed in data.Keys)
        {
            int hits = 0;
            var torn = DdrChannel.Read(0, offset => offset == changed && ++hits == 2 ? data[offset] ^ 1u : data[offset]);
            check(torn == null, $"Reject an inconsistent second read at UMC offset {changed:X}");
        }
    }
}
