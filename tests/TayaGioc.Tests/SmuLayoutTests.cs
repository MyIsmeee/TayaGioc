using TayaGioc.Core;

static class SmuLayoutTests
{
    public static void Run(Action<bool, string> check)
    {
        const string name = "AMD Ryzen 5 9600X";
        const uint single = 1u << 22, mask = 0x24, version = SmuLayout.TableVersion;
        float[] table = new float[SmuLayout.PrefixBytes / 4];
        int[] enabled = [0, 1, 3, 4, 6, 7];
        foreach (int lane in enabled) table[325 + lane] = 4.2f;
        table[79] = 2800;
        var layout = SmuLayout.Decode(version, single, mask, table)!;
        check(layout is { MemoryMHz: 2800 } && layout.ActiveSlots.SequenceEqual(enabled),
            "Clock lanes and disabled mask agree with six active cores");
        check(SmuLayout.Decode(version + 1, single, mask, table) == null &&
            SmuLayout.Decode(version, single, mask, table.AsSpan(0, 330)) == null &&
            SmuLayout.Decode(version, single, mask, [.. table, 0]) == null, "Require exact version and read size");
        check(SmuLayout.Decode(version, single * 3, mask, table) == null &&
            SmuLayout.Decode(version, single | (1u << 30), mask, table) == null &&
            SmuLayout.Decode(version, single, 0, table) == null, "Unknown CCD or fuse map");
        table[327] = 3;
        check(SmuLayout.Decode(version, single, mask, table) == null, "Inactive lane with a clock");
        table[327] = 0;
        table[325] = float.NaN;
        check(SmuLayout.Decode(version, single, mask, table) == null, "Invalid active clock");
        table[325] = 4;
        table[79] = float.PositiveInfinity;
        check(SmuLayout.Decode(version, single, mask, table) is { MemoryMHz: null }, "Invalid clock stays unknown");
        var signature = CpuSignature.Decode("AuthenticAMD", 0x00b40f40);
        CpuDetails Topology(int[] ids) => new(signature, [], [], ids.Select((id, i) =>
            new CpuCoreMap(0, 2*i, [2*i, 2*i+1], [(uint)(2*i), (uint)(2*i+1)], id, 0)).ToArray());
        var dense = Topology([5, 4, 3, 2, 1, 0]);
        check(layout.SlotOrder(dense, name)[0] == 7 && layout.SlotOrder(dense, name)[6] == 3 &&
            layout.SlotOrder(Topology(enabled), name)[10] == 7, "Dense and matching sparse CPUID IDs");
        check(layout.SlotOrder(Topology([0, 1, 2, 3, 4, 6]), name).Count == 0 &&
            layout.SlotOrder(dense, "Unknown").Count == 0 &&
            layout.SlotOrder(dense with { Map = dense.Map[..5] }, name).Count == 0, "Mismatched IDs and SKU");
        dense.Map[0] = dense.Map[0] with { Apic = dense.Map[1].Apic };
        check(layout.SlotOrder(dense, name).Count == 0, "Reject duplicate logical identities");
    }
}
