using System.Text.Json;
using TayaGioc.Core;

internal static class ConfigurationTests
{
    public static void Run(Action<bool, string> check)
    {
        const string name = "AMD Ryzen 5 9600X";
        var map = Enumerable.Range(0, 6).Select(i => new CpuCoreMap(0, i * 2,
            [2 * i, 2 * i + 1], [(uint)(2 * i), (uint)(2 * i + 1)], i, 0)).ToArray();
        var cpu = new CpuDetails(new("AuthenticAMD", 0x1a, 0x44, 0), [], [], map);
        var layout = new SmuLayout(0x81, [1, 2, 3, 4, 5, 6], null);
        bool Allowed(CpuDetails details, SmuLayout slots, uint fw = SmuConfiguration.Firmware,
            uint version = SmuLayout.TableVersion, string sku = name) =>
            SmuConfiguration.Supports(sku, details, fw, version, slots);
        check(Allowed(cpu, layout), "Known 9600X only");
        check(!Allowed(cpu, layout, fw: 1) && !Allowed(cpu, layout, version: 0) &&
            !Allowed(cpu, layout, sku: "Ryzen 9"), "Reject other SMU versions or CPU");
        check(!Allowed(cpu with { Signature = cpu.Signature! with { Stepping = 1 } }, layout) &&
            !Allowed(cpu with { Map = [map[1], .. map[1..]] }, layout) &&
            !Allowed(cpu, layout with { DisabledMask = 0x80 }), "Stop before querying invalid topology");
        static SmuReply Ok(long value) => SmuReply.From(0, 6, value);
        static SlotMargin Margin(long value) => new(1, Ok(value));
        check(Margin(0).Steps == 0 && Margin(-27).Steps == -27 && Margin(0xffffffe5).Steps == -27 &&
            Margin(12).Steps == 12, "Signed response word and zero");
        foreach (var bad in new[] { SmuReply.From(-1, 6, 0), SmuReply.From(0, 0, 0), SmuReply.From(0, 5, -2),
            Ok(1L << 32), Ok(1 << 20), Ok(int.MinValue), Ok(-101) })
            check(new SlotMargin(1, bad) is { Steps: null, Reason: not null }, "Reject failed, short, echoed or outlier CO");
        var config = new SmuConfiguration(layout.ActiveSlots.Reverse().Select(i => new SlotMargin(i, Ok(-i))).ToArray(),
            Ok(90000), Ok(70000), Ok(110000), Ok(BitConverter.SingleToUInt32Bits(1.5f)), Ok(5500));
        check(config.Matches(layout) && config.Margins.Single(m => m.Slot == 1).Steps == -1,
            "Match by enabled physical slot");
        check(!(config with { Margins = [Margin(0), .. config.Margins[1..]] }).Matches(layout), "Duplicate slot");
        check(SmuConfiguration.FusedLimit(config.FusedPpt) == 90 && config.ScalarValue == 1.5 &&
            config.BoostMHz == 5500, "SMU units");
        check(SmuConfiguration.FusedLimit(Ok(0)) == null &&
            (config with { Scalar = Ok(0x7fc00000), Boost = Ok(0) }) is { ScalarValue: null, BoostMHz: null },
            "No fallback defaults");
        var wire = JsonSerializer.Deserialize<SmuConfiguration>(JsonSerializer.Serialize(config))!;
        check(wire.Matches(layout) && wire.Margins.SequenceEqual(config.Margins) && wire.ScalarValue == 1.5,
            "Recompute from replies after worker round trip");
    }
}
