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
                [bank + 0x14] = 0x0014051E, [bank + 0x64] = 0x01680258, [bank + 0x6C] = 0x01680258
            };
        }

        for (uint state = 0; state < 4; state++)
        {
            var words = Registers(state);
            var channel = DdrChannel.Read(1, offset => words[offset]);
            check(channel is { Controller: 1, ChipSelectMask: 10, MclkMHz: 2800 } && channel.State == state &&
                channel.Timings.Count == 13 && channel.Timings["tCL"] == 32 && channel.Timings["tRCD"] == 36 &&
                channel.Timings["tRP"] == 34 && channel.Timings["tRAS"] == 72 && channel.Timings["tRC"] == 106 &&
                channel.Timings["tRRDS"] == 6 && channel.Timings["tRRDL"] == 10 && channel.Timings["tRTP"] == 16 &&
                channel.Timings["tFAW"] == 24 && channel.Timings["tWTRS"] == 5 && channel.Timings["tWTRL"] == 20 &&
                channel.Timings["tRFC"] == 600 && channel.Timings["tRFC2"] == 360,
                $"DDR5 controller-relative timing bank P{state} and enabled chip selects");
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
        check(partial != null && partial.Timings.Count == 10 && !partial.Timings.ContainsKey("tRTP") &&
            partial.Timings["tFAW"] == 24, "Invalid secondary word leaves other timings intact");
        var mixed = Replace(0x26C, 0x01680280);
        check(mixed != null && !mixed.Timings.ContainsKey("tRFC") && mixed.Timings["tRFC2"] == 360,
            "Per-chip-select refresh agreement is checked independently for each field");
        var missing = Replace(0x264, null);
        check(missing != null && !missing.Timings.ContainsKey("tRFC") && !missing.Timings.ContainsKey("tRFC2"),
            "A missing active chip select cannot be filled from another rank");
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
