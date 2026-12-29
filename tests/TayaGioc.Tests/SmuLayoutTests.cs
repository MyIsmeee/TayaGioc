using System.Runtime.InteropServices;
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
        check(layout.PowerCandidates == null, "A single unpaired prefix supplies only the layout");
        CheckCopies(check, single, mask, table);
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

    private static void CheckCopies(Action<bool, string> check, uint ccd, uint mask, ReadOnlySpan<float> table)
    {
        const uint version = SmuLayout.TableVersion;
        long[] prior = MemoryMarshal.Cast<float, long>(table).ToArray();
        var old = MemoryMarshal.Cast<long, float>(prior.AsSpan());
        old[3] = 42;
        old[50] = 17;
        long[] current = [.. prior];
        var words = MemoryMarshal.Cast<long, float>(current.AsSpan());
        words[79] = 3200;
        words[3] = BitConverter.UInt32BitsToSingle(0x7FC1_2345);
        words[7] = 38.5f;
        words[50] = 0;
        words[53] = 1.1f;
        var fresh = SmuLayout.DecodeCopy(version, ccd, mask, prior, current);
        check(fresh is { MemoryMHz: 3200, PowerCandidates: { } power } && power.IsComplete() &&
            power.Cells.Single(c => c.Index == 3) is { RawBits: 0x7FC1_2345, Value: null, Reason: not null } &&
            power.Cells.Single(c => c.Index == 7).Value == 38.5f,
            "Use the current layout and raw candidates together without falling back to the prior copy");
        check(fresh?.PowerCandidates is { } rails &&
            rails.Cells.Single(c => c.Index == 50) is { RawBits: 0, Value: null, Reason: not null } &&
            rails.Cells.Single(c => c.Index == 55).Value == 0,
            "An empty current rail stays missing without suppressing a neighboring zero current");

        check(SmuLayout.DecodeCopy(version, ccd, mask, prior[..^1], current) == null &&
            SmuLayout.DecodeCopy(version, ccd, mask, [.. prior, 0], current) == null &&
            SmuLayout.DecodeCopy(version, ccd, mask, prior, current[..^1]) == null &&
            SmuLayout.DecodeCopy(version, ccd, mask, prior, [.. current, 0]) == null,
            "Both raw PM copies must have exactly the expected length");
        check(SmuLayout.DecodeCopy(version + 1, ccd, mask, prior, current) == null &&
            SmuLayout.DecodeCopy(version, ccd * 3, mask, prior, current) == null &&
            SmuLayout.DecodeCopy(version, ccd, mask ^ 3, prior, current) == null,
            "Reject power candidates with an unknown table, CCD or invalid core mask");
        current.CopyTo(prior, 0);
        check(SmuLayout.DecodeCopy(version, ccd, mask, prior, current) == null,
            "Reject a byte-identical PM copy even with a NaN");
        words[3] = BitConverter.UInt32BitsToSingle(0x7FC1_2346);
        check(SmuLayout.DecodeCopy(version, ccd, mask, prior, current)?.PowerCandidates != null,
            "Compare raw PM words even when only NaN payloads differ");
        words[325] = 0;
        check(SmuLayout.DecodeCopy(version, ccd, mask, prior, current) == null,
            "A valid previous clock layout cannot rescue an invalid current copy");
    }
}
